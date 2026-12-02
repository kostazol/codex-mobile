using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Attachments;
using CodexMobile.Core.Storage;
using CodexMobile.Infrastructure.Attachments;
using CodexMobile.Infrastructure.Persistence;

namespace CodexMobile.Server.Hosting;

public static class StateBackupCommand
{
    public static async Task<int> RunAsync(string[] arguments, TextWriter output, TextWriter error, CancellationToken ct = default)
    {
        try
        {
            if (arguments.Length != 0) throw new ArgumentException();
            var directory = Path.GetFullPath(Environment.GetEnvironmentVariable("CODEX_MOBILE_STATE") ?? ".local/bff");
            var capacity = new StorageCapacity(new FileSystemSpaceProbe(directory), StorageCapacity.ParseReserve(Environment.GetEnvironmentVariable("CODEX_MOBILE_UPLOAD_RESERVE_BYTES")));
            var result = await new PrivateStateBackup(directory, capacity).CreateAsync(ct).ConfigureAwait(false);
            await output.WriteLineAsync(JsonSerializer.Serialize(result, ApiJson.Wire).AsMemory(), ct).ConfigureAwait(false); return 0;
        }
        catch (SnapshotInUseException)
        { await error.WriteLineAsync("Offline snapshot refused: state ownership is locked. Stop only this BFF cleanly; keep Desktop running. Preserve and inspect any stale lock.").ConfigureAwait(false); return 1; }
        catch
        { await error.WriteLineAsync("Offline snapshot failed. No successful snapshot is acknowledged. Preserve the source and any .incomplete directory; check state integrity, disk space, permissions and reserve configuration.").ConfigureAwait(false); return 1; }
    }
}
