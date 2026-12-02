using System.Net.Http.Json;
using System.Security;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Codex;
using CodexMobile.Infrastructure.Persistence;

namespace CodexMobile.Server.Hosting;

public static class CodexHookCommand
{
    public const string ObserveSwitch = "--codex-hook";
    public const string DefinitionSwitch = "--codex-hook-definition";
    private const string QuestionTool = "request_user_input";
    private const int MaximumHookBytes = 256 * 1024;
    private const int MaximumAdminBytes = 1024;
    private const int HookTimeoutSeconds = 2;
    private static readonly TimeSpan ObservationDeadline = TimeSpan.FromMilliseconds(1500);
    private static readonly JsonDocumentOptions InputJson = new() { AllowDuplicateProperties = false };

    public static async Task<int> ObserveAsync(string[] arguments, Func<Stream> openInput, HttpMessageHandler? transport = null)
    {
        if (arguments.Length != 2) return 0;
        using var deadline = new CancellationTokenSource(ObservationDeadline);
        var ct = deadline.Token;
        try
        {
            // Windows stdin and filesystem calls can block despite cancellation.
            // Keep the CLI deadline independent of the worker and its handles.
            await Task.Run(() => ForwardAsync(arguments, openInput, transport, ct), ct).WaitAsync(ct);
        }
        catch (Exception error) when (IsDiscard(error))
        {
            // A passive hook always leaves Codex's normal flow in control.
        }
        return 0;
    }

    public static int WriteDefinition(string[] arguments, string? executable, TextWriter output)
    {
        if (!OperatingSystem.IsWindows() || arguments.Length != 2) return 1;
        try
        {
            var server = WindowsCommandPath(executable);
            if (server is null || !Path.GetFileName(server).Equals("CodexMobile.Server.exe", StringComparison.OrdinalIgnoreCase)
                || WindowsCommandPath(arguments[0]) is not { } state || WindowsCommandPath(arguments[1]) is not { } project)
                return 1;

            var powerShell = WindowsCommandPath(Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe"));
            // Both session PowerShell and fallback cmd must be able to parse
            // the first token without quoting. The child inherits hook stdin.
            if (powerShell is null || !powerShell.All(character => char.IsAsciiLetterOrDigit(character)
                || character is ':' or '\\' or '_' or '-' or '.')) return 1;
            var command = $"{powerShell} -NoLogo -NoProfile -NonInteractive -Command \"& '{server}' {ObserveSwitch} '{state}' '{project}'\"";
            var handler = new { type = "command", command, timeout = HookTimeoutSeconds };
            var any = new[] { new { hooks = new[] { handler } } };
            var questions = new[] { new { matcher = $"^{QuestionTool}$", hooks = new[] { handler } } };
            var hooks = new Dictionary<string, object>
            {
                ["PermissionRequest"] = any,
                ["PreToolUse"] = questions,
                ["PostToolUse"] = questions,
                ["PreModelRequest"] = any
            };
            output.WriteLine(JsonSerializer.Serialize(new { hooks }, ApiJson.Wire));
            return 0;
        }
        catch (Exception error) when (IsDiscard(error))
        {
            return 1;
        }
    }

    private static async Task ForwardAsync(string[] arguments, Func<Stream> openInput, HttpMessageHandler? transport, CancellationToken ct)
    {
        if (NormalizeDirectory(arguments[1]) is not { } project) return;
        using var stdin = openInput();
        var bytes = await ReadBoundedAsync(stdin, MaximumHookBytes, ct);
        if (bytes.IsEmpty) return;
        using var input = JsonDocument.Parse(bytes, InputJson);
        if (ReadSignal(input.RootElement, project) is not { } signal || ReadDirectory(arguments[0]) is not { } state) return;

        var adminFile = Path.Combine(state, "admin.json");
        // PrivateDocuments' writer also hardens ACLs. This reader must leave
        // permissions and state untouched, including when no server is running.
        if ((File.GetAttributes(adminFile) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return;
        await using var file = new FileStream(adminFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
            4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        var adminBytes = await ReadBoundedAsync(file, MaximumAdminBytes, ct);
        if (adminBytes.IsEmpty) return;
        using var admin = JsonDocument.Parse(adminBytes, InputJson);
        var token = String(admin.RootElement, "token");
        if (token is not { Length: 64 } || !token.All(character => character is >= '0' and <= '9' or >= 'a' and <= 'f')
            || PositiveInt(admin.RootElement, "port") is not { } port || port > 65535) return;

        using var client = new HttpClient(transport ?? new SocketsHttpHandler
        {
            UseProxy = false,
            AllowAutoRedirect = false,
            UseCookies = false,
            ActivityHeadersPropagator = null,
            MaxResponseHeadersLength = 8,
            MaxResponseDrainSize = 0
        }, disposeHandler: transport is null);
        using var request = new HttpRequestMessage(HttpMethod.Post, new UriBuilder("http", "127.0.0.1", port, "/internal/codex-hooks").Uri)
        {
            Content = JsonContent.Create(signal, options: ApiJson.Wire)
        };
        request.Headers.Add("x-pc-admin", token);
        ct.ThrowIfCancellationRequested();
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
    }

    private static DesktopHookSignal? ReadSignal(JsonElement input, string project)
    {
        if (String(input, "hook_event_name") is not { } name
            || String(input, "turn_id") is not { } turn || !IsIdentifier(turn)
            || NormalizeDirectory(String(input, "cwd")) is not { } cwd
            || !string.Equals(project, cwd, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal))
            return null;

        if (name == "PreModelRequest")
        {
            // Sampling has an issuing thread ID distinct from the session ID.
            if (String(input, "kind") != "sampling" || String(input, "thread_id") is not { } thread || !IsIdentifier(thread)
                || String(input, "request_id") is not { } request || !IsIdentifier(request)
                || String(input, "model") is not { } model || !IsIdentifier(model)
                || PositiveInt(input, "attempt_number") is not { } attempt)
                return null;
            return new(name, project, cwd, thread, turn, request, model, attempt);
        }

        // These schemas use the parent session ID for subagents. They have no
        // exact issuing thread ID in that case.
        if (HasValue(input, "agent_id") || HasValue(input, "agent_type")
            || String(input, "session_id") is not { } session || !IsIdentifier(session))
            return null;

        if (name == "PermissionRequest")
            return new(name, project, cwd, session, turn, null, null, null);

        if (name is "PreToolUse" or "PostToolUse" && String(input, "tool_name") == QuestionTool
            && String(input, "tool_use_id") is { } call && IsIdentifier(call))
            return new(name, project, cwd, session, turn, call, null, null);

        return null;
    }

    private static string? ReadDirectory(string value) =>
        NormalizeDirectory(value) is { } directory ? PrivateDirectory.Normalize(directory) : null;

    private static string? NormalizeDirectory(string? value)
    {
        if (value is not { Length: > 0 and <= 1024 } || value.Any(char.IsControl) || !Path.IsPathFullyQualified(value))
            return null;
        // Restrict Windows reads to ordinary drive paths. UNC and device
        // namespaces must never become hook input or credential I/O.
        if (OperatingSystem.IsWindows() && (!IsDrivePath(value) || value.AsSpan(3).Contains(':'))) return null;
        var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        return full.Length <= 1024 && Path.GetPathRoot(full) != full ? full : null;
    }

    private static string? WindowsCommandPath(string? path)
    {
        if (path is null || !IsDrivePath(path) || path.AsSpan(3).IndexOfAny("\"'%!^&|<>()*?:$`;{}#") >= 0)
            return null;
        return NormalizeDirectory(path);
    }

    private static bool IsDrivePath(string path) => path.Length >= 3
        && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/';

    private static bool IsIdentifier(string value) => value.Length is > 0 and <= 128
        && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_' or '.' or ':');

    private static string? String(JsonElement element, string field) => element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static int? PositiveInt(JsonElement element, string field) => element.ValueKind == JsonValueKind.Object
        && element.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.Number
        && value.TryGetInt32(out var number) && number > 0 ? number : null;

    private static bool HasValue(JsonElement element, string field) =>
        element.TryGetProperty(field, out var value) && value.ValueKind != JsonValueKind.Null;

    private static async Task<ReadOnlyMemory<byte>> ReadBoundedAsync(Stream stream, int limit, CancellationToken ct)
    {
        var bytes = new byte[limit + 1];
        var count = 0;
        while (count < bytes.Length)
        {
            ct.ThrowIfCancellationRequested();
            var read = await stream.ReadAsync(bytes.AsMemory(count), ct);
            if (read == 0) return bytes.AsMemory(0, count);
            count += read;
        }
        return ReadOnlyMemory<byte>.Empty;
    }

    private static bool IsDiscard(Exception error) => error is IOException or InvalidDataException or UnauthorizedAccessException
        or SecurityException or ArgumentException or NotSupportedException or JsonException or InvalidOperationException
        or HttpRequestException or OperationCanceledException;
}
