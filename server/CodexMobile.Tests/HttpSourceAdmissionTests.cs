using System.Net;
using System.Net.Http.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Authorization;
using CodexMobile.Core.Persistence;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CodexMobile.Server.Http;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace CodexMobile.Tests;

public sealed class HttpSourceAdmissionTests
{
    private sealed class BodyGate : IStartupFilter
    {
        public readonly TaskCompletionSource Entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly TaskCompletionSource Release = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use(async (context, continuation) =>
            {
                if (!context.Request.Headers.ContainsKey("x-hold-fixture-body")) { await continuation(context); return; }
                var original = context.Request.Body;
                context.Request.Body = new HeldBody(original, this);
                try { await continuation(context); } finally { context.Request.Body = original; }
            });
            next(app);
        };
    }
    private sealed class HeldBody(Stream inner, BodyGate gate) : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken ct = default)
        { gate.Entered.TrySetResult(); await gate.Release.Task.WaitAsync(ct); return await inner.ReadAsync(buffer, ct); }
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken ct) => ReadAsync(buffer.AsMemory(offset, count), ct).AsTask();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory(Timeout = 30000)]
    [InlineData("account")]
    [InlineData("generation")]
    [InlineData("revocation")]
    [InlineData("unchanged")]
    public async Task RequestSourceAndGenerationAreCapturedBeforeAnyBodyParsing(string change)
    {
        var ct = TestContext.Current.CancellationToken; var gate = new BodyGate();
        var source = new ChatFixtureSource();
        await using var server = new ServerFixture { OverrideSource = source, ConfigureServices = services => services.AddSingleton<IStartupFilter>(gate) };
        server.UseRealHttp(); var (phone, session) = await server.Phone(); using var client = phone;
        var documents = server.Services.GetRequiredService<IPrivateDocuments>(); var before = await documents.ReadAsync("operations.json", 8 * 1024 * 1024, ct);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/threads/chat/messages")
        { Content = JsonContent.Create(new MessageRequest(Guid.NewGuid().ToString(), "Do not cross the original source.", null, null, [], []), options: ApiJson.Wire) };
        request.Headers.Add("x-hold-fixture-body", "1"); var pending = client.SendAsync(request, ct);
        try
        {
            await gate.Entered.Task.WaitAsync(ct);
            if (change == "account") source.Epoch = "replacement-account";
            else if (change == "generation") source.Generation++;
            else if (change == "revocation") await server.Services.GetRequiredService<DeviceAuthorization>().RevokeAsync(session.DeviceId, ct);
            gate.Release.TrySetResult(); using var response = await pending;
            Assert.Equal(change == "unchanged" ? HttpStatusCode.OK : change == "revocation" ? HttpStatusCode.Unauthorized : HttpStatusCode.Conflict, response.StatusCode);
            if (change == "unchanged") Assert.Single(source.Calls);
            else
            {
                Assert.Empty(source.Calls);
                Assert.Equal(before, await documents.ReadAsync("operations.json", 8 * 1024 * 1024, ct));
            }
        }
        finally { gate.Release.TrySetResult(); }
    }

    [Fact]
    public async Task PublishedSourceSensitiveEndpointsCarryPreBodyAdmissionMetadata()
    {
        await using var server = new ServerFixture(); using var client = server.CreateClient();
        var endpoints = server.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().ToArray();
        Assert.NotEmpty(endpoints);
        foreach (var endpoint in endpoints)
        {
            var path = endpoint.RoutePattern.RawText ?? throw new InvalidDataException();
            var sensitive = path.StartsWith("/v1/", StringComparison.Ordinal) && !path.StartsWith("/v1/auth/", StringComparison.Ordinal)
                && path is not ("/v1/desktop" or "/v1/desktop/start" or "/v1/settings/usage-limit-continuation")
                || path is "/internal/pair" or "/internal/codex-hooks"
                || path.StartsWith("/internal/queue/", StringComparison.Ordinal);
            Assert.Equal(sensitive, endpoint.Metadata.GetMetadata<SourceSensitiveRequest>() is not null);
        }
    }
}
