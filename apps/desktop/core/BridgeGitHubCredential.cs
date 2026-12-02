using System.ComponentModel;
using System.Diagnostics;

namespace CodexMobile.Host;

internal static class BridgeGitHubCredential
{
    private const int MaximumResponse = 8192;
    private static readonly TimeSpan CommandTimeout = TimeSpan.FromSeconds(7);

    internal static async Task<string?> ReadAsync(string repository, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return null;
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var input = "protocol=https\nhost=github.com\npath=" + repository + ".git\n\n";
        var gcm = Path.Combine(programs, "Git", "mingw64", "bin", "git-credential-manager.exe");
        var entry = await ReadCommandAsync(gcm, ["get"], input, ct).ConfigureAwait(false);
        var passwords = entry?.Split('\n').Where(line => line.StartsWith("password=", StringComparison.Ordinal)).Take(2).ToArray();
        var token = passwords is [var line] ? line[9..].Trim() : null;
        if (IsToken(token)) return token;

        var cli = new[]
        {
            Path.Combine(programs, "GitHub CLI", "gh.exe"),
            Path.Combine(local, "Microsoft", "WinGet", "Packages", "GitHub.cli_Microsoft.Winget.Source_8wekyb3d8bbwe", "bin", "gh.exe")
        };
        foreach (var executable in cli)
        {
            var value = (await ReadCommandAsync(executable, ["auth", "token", "--hostname", "github.com"], null, ct)
                .ConfigureAwait(false))?.Trim();
            if (IsToken(value)) return value;
        }
        return null;
    }

    internal static bool IsToken(string? token) => token is { Length: >= 20 and <= 1024 } &&
        token.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-');

    private static async Task<string?> ReadCommandAsync(string executable, string[] arguments, string? input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!Path.IsPathFullyQualified(executable) || !File.Exists(executable)) return null;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(CommandTimeout);
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Path.GetDirectoryName(executable)!,
            RedirectStandardInput = input is not null,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        // Use the signed-in user's existing stores. Process output and command
        // errors stay here, since either can contain authentication data.
        foreach (var name in new[] { "GH_TOKEN", "GITHUB_TOKEN", "GH_CONFIG_DIR", "GCM_TRACE_SECRETS", "GIT_TRACE",
            "GIT_TRACE_CURL", "GIT_CURL_VERBOSE", "GIT_CONFIG_PARAMETERS", "GIT_CONFIG_COUNT" })
            start.Environment.Remove(name);
        start.Environment["GH_PROMPT_DISABLED"] = "1";
        start.Environment["GIT_TERMINAL_PROMPT"] = "0";
        start.Environment["GCM_INTERACTIVE"] = "Never";
        start.Environment["GCM_TRACE"] = "0";
        try
        {
            using var child = Process.Start(start);
            if (child is null) return null;
            try
            {
                var discard = child.StandardError.BaseStream.CopyToAsync(Stream.Null, deadline.Token);
                if (input is not null)
                {
                    await child.StandardInput.WriteAsync(input.AsMemory(), deadline.Token).ConfigureAwait(false);
                    child.StandardInput.Close();
                }
                var buffer = new char[MaximumResponse + 1];
                var used = 0;
                while (used < buffer.Length)
                {
                    var read = await child.StandardOutput.ReadAsync(buffer.AsMemory(used), deadline.Token).ConfigureAwait(false);
                    if (read == 0) break;
                    used += read;
                }
                if (used > MaximumResponse) return null;
                await child.WaitForExitAsync(deadline.Token).ConfigureAwait(false);
                await discard.ConfigureAwait(false);
                return child.ExitCode == 0 ? new string(buffer, 0, used) : null;
            }
            finally
            {
                try { if (!child.HasExited) child.Kill(); }
                catch (Exception error) when (error is InvalidOperationException or Win32Exception) { }
            }
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return null; }
        catch (Exception error) when (error is IOException or InvalidOperationException or Win32Exception or UnauthorizedAccessException)
        { return null; }
    }
}
