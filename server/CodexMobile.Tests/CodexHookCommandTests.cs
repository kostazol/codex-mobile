using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using CodexMobile.Infrastructure.Persistence;
using CodexMobile.Server.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Xunit;

namespace CodexMobile.Tests;

public sealed class CodexHookCommandTests
{
    private const int Port = 17777;
    private static readonly string Token = new('a', 64);

    [Theory]
    [InlineData("PermissionRequest", "session_123", null, null, null)]
    [InlineData("PreToolUse", "session_123", "call_123", null, null)]
    [InlineData("PostToolUse", "session_123", "call_123", null, null)]
    [InlineData("PreModelRequest", "issuing-thread", "request_123", "gpt-6", 2)]
    public async Task ForwardsOnlyEightMetadataFields(string name, string thread, string? eventId, string? model, int? attempt)
    {
        using var directory = new TestDirectory();
        var project = Path.Combine(directory.Root, "Project Dir");
        var state = await WriteAdminAsync(directory);
        using var transport = new CaptureTransport();
        var input = HookInput(name, project);
        if (name == "PermissionRequest") input["tool_name"] = "Bash";

        Assert.Equal(0, await ObserveAsync(state, project, input, transport));

        var sent = Assert.Single(transport.Requests);
        Assert.Equal(HttpMethod.Post, sent.Method);
        Assert.Equal($"http://127.0.0.1:{Port}/internal/codex-hooks", sent.Uri);
        Assert.Equal(Token, sent.Token);
        Assert.Equal("application/json", sent.MediaType);
        using var json = JsonDocument.Parse(sent.Body);
        var body = json.RootElement;
        Assert.Equal(8, body.EnumerateObject().Count());
        Assert.Equal(name, body.GetProperty("event").GetString());
        Assert.Equal(project, body.GetProperty("projectRoot").GetString());
        Assert.Equal(project, body.GetProperty("cwd").GetString());
        Assert.Equal(thread, body.GetProperty("threadId").GetString());
        Assert.Equal("turn-123", body.GetProperty("turnId").GetString());
        Assert.Equal(eventId, body.GetProperty("eventId").GetString());
        Assert.Equal(model, body.GetProperty("model").GetString());
        var attemptField = body.GetProperty("attempt");
        Assert.Equal(attempt, attemptField.ValueKind == JsonValueKind.Null ? (int?)null : attemptField.GetInt32());
        Assert.DoesNotContain("private-fixture", sent.Body);
        Assert.DoesNotContain(Token, sent.Body);
    }

    [Theory]
    [InlineData("PreToolUse", "tool_name", "Bash")]
    [InlineData("PostToolUse", "tool_name", "mcp__demo__request_user_input")]
    [InlineData("PreToolUse", "tool_name", "request_user_input_async")]
    [InlineData("PostToolUse", "tool_use_id", null)]
    [InlineData("PermissionRequest", "agent_id", "subagent-1")]
    [InlineData("PermissionRequest", "session_id", "private fixture text")]
    [InlineData("PermissionRequest", "turn_id", null)]
    [InlineData("PermissionRequest", "cwd", "relative-project")]
    [InlineData("PreModelRequest", "kind", "foreground_compaction")]
    [InlineData("PreModelRequest", "kind", null)]
    [InlineData("PreModelRequest", "thread_id", null)]
    [InlineData("PreModelRequest", "request_id", null)]
    [InlineData("PreModelRequest", "model", "private fixture model")]
    [InlineData("PreModelRequest", "attempt_number", "2")]
    [InlineData("Stop", "text", "private-fixture")]
    public async Task SilentlyDiscardsUnsupportedEventsAndUnsafeMetadata(string name, string field, string? value)
    {
        using var directory = new TestDirectory();
        var state = await WriteAdminAsync(directory);
        var input = HookInput(name, directory.Root);
        input[field] = value;
        using var transport = new CaptureTransport();

        Assert.Equal(0, await ObserveAsync(state, directory.Root, input, transport));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task SilentlyDiscardsDifferentProjectAndMalformedOrOversizedInput()
    {
        using var directory = new TestDirectory();
        var state = await WriteAdminAsync(directory);
        using var transport = new CaptureTransport();
        var project = Path.Combine(directory.Root, "project");
        var input = HookInput("PermissionRequest", project + "-other");
        Assert.Equal(0, await ObserveAsync(state, project, input, transport));

        var valid = JsonSerializer.Serialize(HookInput("PermissionRequest", project));
        foreach (var raw in new[] { "{", "{}", valid.Insert(1, "\"turn_id\":\"ambiguous\","), valid + new string(' ', 256 * 1024) })
            Assert.Equal(0, await CodexHookCommand.ObserveAsync([state, project],
                () => new MemoryStream(Encoding.UTF8.GetBytes(raw)), transport));
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task MissingOrInvalidAdminStateIsDiscardedWithoutCreatingState()
    {
        using var directory = new TestDirectory();
        var state = Path.Combine(directory.Root, "state");
        var input = HookInput("PermissionRequest", directory.Root);
        using var transport = new CaptureTransport();
        Assert.Equal(0, await ObserveAsync(state, directory.Root, input, transport));
        Assert.False(Directory.Exists(state));

        var documents = new PrivateDocuments(state);
        foreach (var record in new[]
        {
            JsonSerializer.Serialize(new { pid = 17, port = 65536, token = Token }),
            JsonSerializer.Serialize(new { pid = 17, port = Port, token = "invalid-credential" }),
            JsonSerializer.Serialize(new { pid = 17, port = Port, token = Token }) + new string(' ', 1024)
        })
        {
            await documents.WriteAsync("admin.json", Encoding.UTF8.GetBytes(record), TestContext.Current.CancellationToken);
            Assert.Equal(0, await ObserveAsync(state, directory.Root, input, transport));
        }
        Assert.Empty(transport.Requests);
    }

    [Fact]
    public async Task DeadlineSilentlyDiscardsInputThatIgnoresCancellation()
    {
        using var directory = new TestDirectory();
        using var input = new StalledInput();
        using var transport = new CaptureTransport();
        var operation = CodexHookCommand.ObserveAsync([directory.Root, directory.Root], () => input, transport);
        try
        {
            var ct = TestContext.Current.CancellationToken;
            await input.Reading.Task.WaitAsync(TimeSpan.FromSeconds(5), ct);
            Assert.Equal(0, await operation.WaitAsync(TimeSpan.FromSeconds(5), ct));
            Assert.Empty(transport.Requests);
        }
        finally { input.Release.TrySetResult(0); }
    }

    [Fact]
    public void WindowsDefinitionQuotesTheExactApphostAndOnlyEmitsTheTemplate()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Path.Combine(Path.GetPathRoot(Environment.SystemDirectory)!, $"codex-mobile-hook-template-{Guid.NewGuid():N}");
        var state = Path.Combine(root, "BFF state");
        var project = Path.Combine(root, "My Project");
        var executable = Path.Combine(root, "Version 42", "CodexMobile.Server.exe");
        using var output = new StringWriter();

        Assert.Equal(0, CodexHookCommand.WriteDefinition([state + Path.DirectorySeparatorChar, project], executable, output));
        using var json = JsonDocument.Parse(output.ToString());
        var hooks = json.RootElement.GetProperty("hooks");
        Assert.Equal(4, hooks.EnumerateObject().Count());
        foreach (var name in new[] { "PermissionRequest", "PreToolUse", "PostToolUse", "PreModelRequest" })
        {
            var group = Assert.Single(hooks.GetProperty(name).EnumerateArray());
            if (name is "PreToolUse" or "PostToolUse") Assert.Equal("^request_user_input$", group.GetProperty("matcher").GetString());
            else Assert.False(group.TryGetProperty("matcher", out _));
            var handler = Assert.Single(group.GetProperty("hooks").EnumerateArray());
            Assert.Equal("command", handler.GetProperty("type").GetString());
            Assert.Equal($"{SystemPowerShell} -NoLogo -NoProfile -NonInteractive -Command \"& '{executable}' --codex-hook '{state}' '{project}'\"",
                handler.GetProperty("command").GetString());
            Assert.Equal(2, handler.GetProperty("timeout").GetInt32());
        }
        Assert.False(Directory.Exists(root));
    }

    [Theory]
    [InlineData(@"C:\state\%PATH%")]
    [InlineData(@"C:\state\bang!")]
    [InlineData(@"C:\state\bad&path")]
    [InlineData(@"C:\state\$variable")]
    [InlineData(@"C:\state\apostrophe'")]
    [InlineData(@"C:\state\backtick`")]
    [InlineData(@"C:\state\semicolon;")]
    [InlineData(@"C:relative")]
    [InlineData(@"\\server\share\state")]
    [InlineData(@"\\?\C:\state")]
    public void WindowsDefinitionRejectsUnsupportedPathsAndDotnetHost(string state)
    {
        using var output = new StringWriter();
        Assert.Equal(1, CodexHookCommand.WriteDefinition([state, @"C:\project"], @"C:\app\CodexMobile.Server.exe", output));
        Assert.Equal(1, CodexHookCommand.WriteDefinition([@"C:\state", @"C:\project"], @"C:\app\dotnet.exe", output));
        Assert.Equal("", output.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WindowsHookRunsThroughSessionPowerShellAndFallbackCmdWithOriginalStdin(bool fallbackCmd)
    {
        if (!OperatingSystem.IsWindows()) return;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(20));
        var ct = deadline.Token;
        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions { ContentRootPath = AppContext.BaseDirectory });
        builder.Logging.ClearProviders();
        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
        await using var server = builder.Build();
        var receipt = new TaskCompletionSource<(string Token, JsonElement Body)>(TaskCreationOptions.RunContinuationsAsynchronously);
        server.MapPost("/internal/codex-hooks", async (HttpRequest request) =>
        {
            using var body = await JsonDocument.ParseAsync(request.Body, cancellationToken: request.HttpContext.RequestAborted);
            receipt.TrySetResult((request.Headers["x-pc-admin"].ToString(), body.RootElement.Clone()));
            return Results.NoContent();
        });
        await server.StartAsync(ct);

        var project = Path.Combine(AppContext.BaseDirectory, $"hook shell {Guid.NewGuid():N}");
        var state = Path.Combine(project, "fixture state");
        var executable = Path.Combine(AppContext.BaseDirectory, "CodexMobile.Server.exe");
        Assert.True(File.Exists(executable));
        using var definition = new StringWriter();
        Assert.Equal(0, CodexHookCommand.WriteDefinition([state, project], executable, definition));
        using var manifest = JsonDocument.Parse(definition.ToString());
        var command = manifest.RootElement.GetProperty("hooks").GetProperty("PreModelRequest")[0]
            .GetProperty("hooks")[0].GetProperty("command").GetString()!;

        try
        {
            var documents = new PrivateDocuments(state);
            var port = new Uri(server.Urls.Single()).Port;
            await documents.WriteAsync("admin.json", JsonSerializer.SerializeToUtf8Bytes(new { pid = Environment.ProcessId, port, token = Token }), ct);
            var shell = fallbackCmd ? Path.Combine(Environment.SystemDirectory, "cmd.exe") : FindSessionPowerShell();
            var start = new ProcessStartInfo(shell)
            {
                WorkingDirectory = project,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardInputEncoding = new UTF8Encoding(false)
            };
            // Match the pinned hook runner: cmd gets one raw outer quote pair.
            if (fallbackCmd) start.Arguments = $"/C \"{command}\"";
            else foreach (var argument in new[] { "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", command })
                start.ArgumentList.Add(argument);

            using var process = Process.Start(start)!;
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync(ct);
                var stderr = process.StandardError.ReadToEndAsync(ct);
                var input = JsonSerializer.SerializeToUtf8Bytes(HookInput("PreModelRequest", project));
                await process.StandardInput.BaseStream.WriteAsync(input, ct);
                process.StandardInput.Close();
                await process.WaitForExitAsync(ct);
                Assert.True(process.ExitCode == 0, $"Shell exited {process.ExitCode}. {await stderr}");
                Assert.Equal("", await stderr);
                Assert.Equal("", await stdout);
                Assert.True(receipt.Task.IsCompletedSuccessfully, $"{Path.GetFileName(shell)} did not carry hook stdin to the apphost.");
                var sent = await receipt.Task;
                Assert.Equal(Token, sent.Token);
                Assert.Equal("PreModelRequest", sent.Body.GetProperty("event").GetString());
                Assert.Equal("issuing-thread", sent.Body.GetProperty("threadId").GetString());
                Assert.Equal("request_123", sent.Body.GetProperty("eventId").GetString());
                Assert.Equal(project, sent.Body.GetProperty("cwd").GetString());
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill();
                    await process.WaitForExitAsync(CancellationToken.None);
                }
            }
        }
        finally
        {
            if (Directory.Exists(state))
            {
                File.Delete(Path.Combine(state, "admin.json"));
                Directory.Delete(state);
            }
            if (Directory.Exists(project)) Directory.Delete(project);
        }
    }

    private static string SystemPowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    private static string FindSessionPowerShell()
    {
        foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var path = directory.Trim('"');
            if (!Path.IsPathFullyQualified(path)) continue;
            var candidate = Path.Combine(path, "pwsh.exe");
            if (File.Exists(candidate)) return candidate;
        }
        return SystemPowerShell;
    }

    private static Dictionary<string, object?> HookInput(string name, string cwd) => new()
    {
        ["hook_event_name"] = name,
        ["cwd"] = cwd,
        ["session_id"] = "session_123",
        ["thread_id"] = "issuing-thread",
        ["turn_id"] = "turn-123",
        ["request_id"] = "request_123",
        ["attempt_number"] = 2,
        ["kind"] = "sampling",
        ["model"] = "gpt-6",
        ["tool_name"] = "request_user_input",
        ["tool_use_id"] = "call_123",
        ["prompt"] = "private-fixture",
        ["transcript_path"] = "private-fixture",
        ["tool_input"] = new { questions = new[] { "private-fixture" } },
        ["tool_response"] = new { answer = "private-fixture" }
    };

    private static async Task<string> WriteAdminAsync(TestDirectory directory)
    {
        var documents = new PrivateDocuments(Path.Combine(directory.Root, "state"));
        await documents.WriteAsync("admin.json", JsonSerializer.SerializeToUtf8Bytes(new { pid = 17, port = Port, token = Token }),
            TestContext.Current.CancellationToken);
        return documents.Root;
    }

    private static Task<int> ObserveAsync(string state, string project, Dictionary<string, object?> input, CaptureTransport transport) =>
        CodexHookCommand.ObserveAsync([state, project], () => new MemoryStream(JsonSerializer.SerializeToUtf8Bytes(input)), transport);

    private sealed record CapturedRequest(HttpMethod Method, string Uri, string Token, string? MediaType, string Body);

    private sealed class CaptureTransport : HttpMessageHandler
    {
        public List<CapturedRequest> Requests { get; } = [];
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var content = request.Content!;
            Requests.Add(new(request.Method, request.RequestUri!.AbsoluteUri, request.Headers.GetValues("x-pc-admin").Single(),
                content.Headers.ContentType?.MediaType, await content.ReadAsStringAsync(cancellationToken)));
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }
    }

    private sealed class StalledInput : MemoryStream
    {
        public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<int> Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Reading.TrySetResult();
            return new(Release.Task);
        }
    }
}
