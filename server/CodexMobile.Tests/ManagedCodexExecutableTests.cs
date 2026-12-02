using System.Diagnostics;
using System.Text.Json;
using CodexMobile.Core;
using CodexMobile.Infrastructure.Codex;
using CodexMobile.Server.Hosting;
using Xunit;

namespace CodexMobile.Tests;

public sealed class ManagedCodexExecutableTests
{
    private static readonly string ExecutableName = OperatingSystem.IsWindows() ? "codex.exe" : "codex";

    [Fact]
    public void RemovedManagedPathFollowsOnlyTheCurrentContainedRelease()
    {
        using var directory = new TestDirectory();
        var package = Path.Combine(directory.Root, "packages", "app-server-daemon");
        var current = Path.Combine(package, "current");
        var first = CreateExecutable(Path.Combine(package, "releases", "first"));
        var second = CreateExecutable(Path.Combine(package, "releases", "second"));
        var retired = Path.Combine(package, "releases", "retired", "bin", ExecutableName);
        var selection = new ManagedCodexExecutable(retired, directory.Root);
        var settings = new NativeSourceSettings { Enabled = true, CodexHome = directory.Root, CodexExecutable = retired };

        settings.Validate();
        Assert.Equal("codex_unavailable", Assert.Throws<ApiFault>(selection.Resolve).Code);
        try
        {
            PointAt(current, Path.GetDirectoryName(Path.GetDirectoryName(first))!);
            var captured = selection.Resolve();
            Assert.Equal(first, captured);
            var stable = new ManagedCodexExecutable(Path.Combine(current, "bin", ExecutableName), directory.Root);
            Assert.Equal(first, stable.Resolve());

            Directory.Delete(current);
            Assert.Equal("codex_unavailable", Assert.Throws<ApiFault>(selection.Resolve).Code);
            PointAt(current, Path.GetDirectoryName(Path.GetDirectoryName(second))!);
            Assert.Equal(second, selection.Resolve());
            Assert.Equal(second, stable.Resolve());
            Assert.Equal(first, captured);

            Directory.Delete(current);
            var explicitPath = CreateExecutable(Path.Combine(directory.Root, "external"));
            PointAt(current, Path.GetDirectoryName(Path.GetDirectoryName(explicitPath))!);
            Assert.Equal("codex_unavailable", Assert.Throws<ApiFault>(selection.Resolve).Code);
            Assert.Equal(explicitPath, new ManagedCodexExecutable(explicitPath, directory.Root).Resolve());
            Assert.Throws<InvalidDataException>(() => new NativeSourceSettings
            {
                Enabled = true, CodexHome = directory.Root, CodexExecutable = explicitPath + ".missing"
            }.Validate());
        }
        finally
        {
            if (Directory.Exists(current)) Directory.Delete(current);
        }
    }

    [Fact]
    public async Task RotatingManagedSelectionRetiresReaderWithoutChangingAuthRevision()
    {
        using var directory = new TestDirectory();
        Directory.CreateDirectory(directory.Root);
        var first = Path.Combine(directory.Root, "first", ExecutableName);
        var second = Path.Combine(directory.Root, "second", ExecutableName);
        var selected = first;
        var readers = new List<string>();
        var retired = new List<string>();
        await using var account = new LocalAccountSource(Path.Combine(directory.Root, "auth.json"), first, () => selected, executable =>
        {
            readers.Add(executable);
            return new Reader(executable, retired.Add);
        });
        var ct = TestContext.Current.CancellationToken;
        var before = await account.CredentialsAsync(false, ct);
        Assert.Equal(first, before.Value.Account.GetString());
        selected = second;
        var after = await account.CredentialsAsync(false, ct);
        Assert.Equal(second, after.Value.Account.GetString());
        Assert.Equal(before.Revision, after.Revision);
        Assert.Equal(new[] { first, second }, readers);
        Assert.Equal(new[] { first }, retired);
    }

    private sealed class Reader(string executable, Action<string> closed) : IManagedAuthReader
    {
        public Task<NativeAuthSnapshot> ReadAsync(bool refresh, CancellationToken cancellationToken)
        {
            var value = JsonSerializer.SerializeToElement(executable);
            return Task.FromResult(new NativeAuthSnapshot(value, value, value));
        }

        public ValueTask DisposeAsync()
        {
            closed(executable);
            return ValueTask.CompletedTask;
        }
    }

    private static string CreateExecutable(string directory)
    {
        var bin = Directory.CreateDirectory(Path.Combine(directory, "bin"));
        var executable = Path.Combine(bin.FullName, ExecutableName);
        File.WriteAllText(executable, "synthetic executable fixture");
        return executable;
    }

    private static void PointAt(string current, string release)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(current, release);
            return;
        }
        var command = new ProcessStartInfo("cmd.exe")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true
        };
        foreach (var argument in new[] { "/d", "/c", "mklink", "/J", current, release })
            command.ArgumentList.Add(argument);
        using var creation = Process.Start(command)!;
        if (!creation.WaitForExit(5000))
        {
            creation.Kill();
            creation.WaitForExit();
            throw new TimeoutException("Synthetic junction creation timed out.");
        }
        Assert.Equal(0, creation.ExitCode);
    }
}
