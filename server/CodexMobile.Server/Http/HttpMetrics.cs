using CodexMobile.Contracts;

namespace CodexMobile.Server.Http;

public sealed class HttpMetrics
{
    private const long MaximumSafeInteger = 9007199254740991;
    private readonly object gate = new();
    private long requests, bytes, notModified;
    public MobileMetrics Snapshot { get { lock (gate) return new(requests, bytes, notModified); } }
    public void Request() { lock (gate) requests = Math.Min(MaximumSafeInteger, requests + 1); }
    public void Write(int count) { lock (gate) bytes = Math.Min(MaximumSafeInteger, bytes + count); }
    public void Complete(int status) { if (status == 304) lock (gate) notModified = Math.Min(MaximumSafeInteger, notModified + 1); }
}

/// <summary>Count emitted body bytes without retaining payloads or owning the response stream.</summary>
public sealed class HttpMetricsMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, HttpMetrics metrics)
    {
        metrics.Request(); var original = context.Response.Body;
        context.Response.Body = new CountingStream(original, metrics);
        try { await next(context); }
        finally { metrics.Complete(context.Response.StatusCode); context.Response.Body = original; }
    }

    private sealed class CountingStream(Stream destination, HttpMetrics metrics) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => destination.CanWrite;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => destination.Flush();
        public override Task FlushAsync(CancellationToken ct) => destination.FlushAsync(ct);
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) { destination.Write(buffer, offset, count); metrics.Write(count); }
        public override void Write(ReadOnlySpan<byte> buffer) { destination.Write(buffer); metrics.Write(buffer.Length); }
        public override async Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken ct)
        { await destination.WriteAsync(buffer.AsMemory(offset, count), ct).ConfigureAwait(false); metrics.Write(count); }
        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken ct = default)
        { await destination.WriteAsync(buffer, ct).ConfigureAwait(false); metrics.Write(buffer.Length); }
    }
}
