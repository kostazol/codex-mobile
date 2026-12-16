using System.Text.Json;

namespace CodexMobile.Infrastructure.Codex;

public interface IRpcTransport : IAsyncDisposable
{
    Task SendAsync(ReadOnlyMemory<byte> message, CancellationToken cancellationToken);
    Task<byte[]> ReceiveAsync(CancellationToken cancellationToken);
}

public interface IRpcTransportFactory
{
    Task<IRpcTransport> ConnectAsync(CancellationToken cancellationToken);
}

public enum NativeCommand
{
    CreateThread, ForkThread, RenameThread, ResumeThread, UpdateSettings,
    StartTurn, SteerTurn, InterruptTurn, SetGoal, ClearGoal,
    AddQueueItem, UpdateQueueItem, DeleteQueueItem, ReorderQueue, StartQueuedTurn, UnsubscribeThread, ArchiveThread, RevertThread
}

public sealed record RpcNotification(string Method, JsonElement? Parameters);
