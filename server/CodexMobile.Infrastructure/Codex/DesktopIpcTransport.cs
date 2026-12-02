using System.IO.Pipes;
using System.Net.Sockets;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

public interface IDesktopIpcTransportFactory
{
    Task<Stream> ConnectAsync(CancellationToken cancellationToken);
}

/// <summary>Only platform endpoint selection; no desktop/process ownership.</summary>
public sealed class DesktopIpcTransportFactory(string codexHome, string windowsPipeName = "codex-ipc") : IDesktopIpcTransportFactory
{
    public async Task<Stream> ConnectAsync(CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(codexHome) || codexHome.Any(char.IsControl)) throw new InvalidDataException("An absolute Codex home is required.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); timeout.CancelAfter(TimeSpan.FromMilliseconds(1500));
        Stream? owned = null; Socket? socket = null;
        try
        {
            if (OperatingSystem.IsWindows())
            {
                if (windowsPipeName.Length is 0 or > 128 || windowsPipeName.Any(value => !char.IsAsciiLetterOrDigit(value) && value is not ('_' or '-' or '.'))) throw new InvalidDataException("Invalid Desktop pipe name.");
                var pipe = new NamedPipeClientStream(".", windowsPipeName, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                owned = pipe; await pipe.ConnectAsync(timeout.Token).ConfigureAwait(false); return pipe;
            }
            socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(Path.Combine(codexHome, "ipc", "ipc.sock")), timeout.Token).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            owned?.Dispose(); socket?.Dispose();
            cancellationToken.ThrowIfCancellationRequested();
            throw new ApiFault(503, "desktop_unavailable", "Open Codex Desktop and retry.", true);
        }
    }
}
