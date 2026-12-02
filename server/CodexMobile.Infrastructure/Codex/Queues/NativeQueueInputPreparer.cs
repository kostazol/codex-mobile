using System.Buffers.Text;
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using CodexMobile.Core;
using CodexMobile.Core.Attachments;
using CodexMobile.Infrastructure.Persistence;
using static CodexMobile.Infrastructure.Codex.NativeReadJson;

namespace CodexMobile.Infrastructure.Codex.Queues;

/// <summary>Uses a private, unloaded native queue to prepare fresh local images before authoritative admission.</summary>
public sealed class NativeQueueInputPreparer(Func<string> executable, IAttachmentFiles files) : INativeQueueInputPreparer
{
    private static readonly SemaphoreSlim Worker = new(1, 1);
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);
    private static bool workerTerminationUnconfirmed;
    private const string ScratchPrefix = "codex-mobile-queue-input-";
    private const string DisabledEndpoint = "http://127.0.0.1:0";
    private const string Config = """
        model = "queue-input-preparation"
        model_provider = "queue_input_preparation"
        chatgpt_base_url = "http://127.0.0.1:0/backend-api/"
        cli_auth_credentials_store = "file"
        approval_policy = "never"
        sandbox_mode = "read-only"
        check_for_update_on_startup = false

        [analytics]
        enabled = false

        [otel]
        exporter = "none"
        metrics_exporter = "none"
        trace_exporter = "none"

        [features]
        remote_control = false
        remote_models = false
        plugins = false
        remote_plugin = false
        skip_host_skill_discovery = true

        [model_providers.queue_input_preparation]
        name = "Queue input preparation"
        base_url = "http://127.0.0.1:0/v1"
        wire_api = "responses"
        request_max_retries = 0
        stream_max_retries = 0
        """;

    public async Task<JsonArray> PrepareAsync(JsonArray input, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (!input.Any(part => part is JsonObject obj && obj["type"] is JsonValue kind && kind.TryGetValue<string>(out var type) && type == "localImage"))
            return input;

        // Do not accumulate image preparations or parallel native decodes across chats.
        if (!await Worker.WaitAsync(0, ct).ConfigureAwait(false)) throw Unavailable();
        try
        {
            if (workerTerminationUnconfirmed) throw Unavailable();
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            deadline.CancelAfter(Timeout);
            var prepared = await PrepareIsolatedAsync(input, deadline.Token).ConfigureAwait(false);
            deadline.Token.ThrowIfCancellationRequested();
            return prepared;
        }
        catch (Exception failure)
        {
            ct.ThrowIfCancellationRequested();
            if (failure is ApiFault { Code: "invalid_attachment" or "queue_context_too_large" }) throw;
            throw Unavailable();
        }
        finally { Worker.Release(); }
    }

    private async Task<JsonArray> PrepareIsolatedAsync(JsonArray input, CancellationToken ct)
    {
        var path = executable();
        if (!Path.IsPathFullyQualified(path) || path.Any(char.IsControl) || !File.Exists(path)) throw Unavailable();

        var preparedInput = (JsonArray)input.DeepClone();
        var directory = Directory.CreateTempSubdirectory(ScratchPrefix).FullName;
        // Keep a failed-to-stop worker's files private and avoid deleting them underneath it.
        var stopped = true;
        try
        {
            PrivateDirectory.Secure(directory);
            var home = Directory.CreateDirectory(Path.Combine(directory, "profile")).FullName;
            var working = Directory.CreateDirectory(Path.Combine(directory, "work")).FullName;
            var temp = Directory.CreateDirectory(Path.Combine(directory, "temp")).FullName;
            var (scratchInput, imageIndices) = await StageImagesAsync(preparedInput, working, ct).ConfigureAwait(false);
            using var scratch = JsonDocument.Parse(NativeJson.Serialize(scratchInput), new JsonDocumentOptions { MaxDepth = 128 });
            await File.WriteAllTextAsync(Path.Combine(home, "config.toml"), Config, ct).ConfigureAwait(false);
            var start = StartInfo(path, home, working, temp);
            ct.ThrowIfCancellationRequested();
            using var process = Process.Start(start) ?? throw Unavailable();
            stopped = false;
            JsonLineTransport? transport = null;
            Task stderr = Task.CompletedTask;
            Task<JsonArray>? preparation = null;
            try
            {
                stderr = DrainErrorAsync(process.StandardError.BaseStream, ct);
                transport = new JsonLineTransport(process.StandardOutput.BaseStream, process.StandardInput.BaseStream, () => ValueTask.CompletedTask);
                preparation = new ScratchQueue(transport, ct).PrepareAsync(working, scratch.RootElement, preparedInput, imageIndices);
                // Pipe cancellation may not interrupt a pending read on Windows.
                // Keep process termination independent of that read completing.
                return await preparation.WaitAsync(ct).ConfigureAwait(false);
            }
            finally
            {
                try
                {
                    // The worker receives no turn or tool calls and owns only
                    // this process. Use the same bounded stop as other native peers.
                    ProxyTransportFactory.StopOwnedProxy(process);
                    stopped = true;
                    // Join the pipe tasks before disposing the request document.
                    try { await Task.WhenAll((Task?)preparation ?? Task.CompletedTask, stderr).WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false); }
                    catch (Exception) { /* The original result or exception goes to the caller. */ }
                }
                finally
                {
                    if (!stopped) workerTerminationUnconfirmed = true;
                    if (transport is not null) await transport.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
                }
            }
        }
        finally
        {
            if (stopped) RemoveScratch(directory);
        }
    }

    private async Task<(JsonArray Input, List<int> ImageIndices)> StageImagesAsync(JsonArray input, string working, CancellationToken ct)
    {
        var scratch = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Prepare images", ["text_elements"] = new JsonArray() });
        var indices = new List<int>();
        var buffer = new byte[65536];
        long remaining = NativeQueueProjection.ContextBytes;
        for (var index = 0; index < input.Count; index++)
        {
            if (input[index] is not JsonObject part || part["type"] is not JsonValue kind || !kind.TryGetValue<string>(out var type) || type != "localImage") continue;
            if (part["path"] is not JsonValue value || !value.TryGetValue<string>(out var path) || string.IsNullOrEmpty(path) ||
                !Path.IsPathFullyQualified(path) || path.Any(char.IsControl)) throw Unavailable();
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".png" or ".jpg" or ".jpeg" or ".webp" or ".gif")) extension = "";
            var privatePath = Path.Combine(working, $"image-{indices.Count}{extension}");
            var localImage = new JsonObject { ["type"] = "localImage", ["path"] = privatePath };
            if (part["detail"] is { } detail)
            {
                if (detail is not JsonValue detailValue || !detailValue.TryGetValue<string>(out var option) || option is not ("auto" or "low" or "high" or "original"))
                    throw Unavailable();
                localImage["detail"] = option;
            }
            remaining -= await CopyImageAsync(path, privatePath, remaining, buffer, ct).ConfigureAwait(false);
            scratch.Add(localImage);
            indices.Add(index);
        }
        return (scratch, indices);
    }

    private async Task<long> CopyImageAsync(string path, string privatePath, long remaining, byte[] buffer, CancellationToken ct)
    {
        using var source = files.Open(path, writable: false);
        var identity = source.Identity();
        if (identity.Size > remaining) throw TooLarge();
        if (identity.Size <= 0 || !source.MatchesVisibleObject(identity)) throw Unavailable();
        await using var target = new FileStream(privatePath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 4096, FileOptions.Asynchronous);
        long offset = 0;
        while (offset < identity.Size)
        {
            var wanted = (int)Math.Min(buffer.Length, identity.Size - offset);
            var count = await source.ReadAsync(buffer.AsMemory(0, wanted), offset, ct).ConfigureAwait(false);
            if (count <= 0 || count > wanted) throw Unavailable();
            await target.WriteAsync(buffer.AsMemory(0, count), ct).ConfigureAwait(false);
            offset += count;
        }
        ct.ThrowIfCancellationRequested();
        if (source.Identity() != identity || !source.MatchesVisibleObject(identity)) throw Unavailable();
        return offset;
    }

    private static ProcessStartInfo StartInfo(string path, string home, string working, string temp)
    {
        var start = new ProcessStartInfo(path)
        {
            WorkingDirectory = working, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var argument in new[] { "app-server", "--listen", "stdio://", "--strict-config" }) start.ArgumentList.Add(argument);
        start.Environment.Clear();
        foreach (var key in new[] { "SystemRoot", "WINDIR" })
            if (Environment.GetEnvironmentVariable(key) is { Length: > 0 } value) start.Environment[key] = value;
        foreach (var key in new[] { "HOME", "USERPROFILE", "APPDATA", "LOCALAPPDATA", "PROGRAMDATA", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_STATE_HOME", "XDG_CACHE_HOME", "CODEX_HOME", "CODEX_SQLITE_HOME" })
            start.Environment[key] = home;
        foreach (var key in new[] { "TMP", "TEMP", "TMPDIR" }) start.Environment[key] = temp;
        foreach (var key in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY" }) start.Environment[key] = DisabledEndpoint;
        start.Environment["CODEX_APP_SERVER_DISABLE_MANAGED_CONFIG"] = "1";
        return start;
    }

    private static async Task DrainErrorAsync(Stream stderr, CancellationToken ct)
    {
        try { await stderr.CopyToAsync(Stream.Null, ct).ConfigureAwait(false); }
        catch (Exception failure) when (failure is IOException or ObjectDisposedException or OperationCanceledException) { }
    }

    private static void RemoveScratch(string directory)
    {
        var relative = Path.GetRelativePath(Path.GetTempPath(), directory);
        if (relative != Path.GetFileName(relative) || !relative.StartsWith(ScratchPrefix, StringComparison.Ordinal)) throw Unavailable();
        Directory.Delete(PrivateDirectory.Normalize(directory), recursive: true);
    }

    private static ApiFault Unavailable() => new(503, "queue_context_unavailable", "The native queue could not prepare the uploaded images. Your draft and uploads have been kept.", true);
    private static ApiFault TooLarge() => new(413, "queue_context_too_large", "The prepared images are too large for the native queue. Your draft and uploads have been kept.");

    private sealed class ScratchQueue(JsonLineTransport transport, CancellationToken ct)
    {
        private const int ReplyBudget = NativeRpc.MaximumFrameBytes + 512 * 1024;
        private int replies, bytes, requestId;

        public async Task<JsonArray> PrepareAsync(string working, JsonElement scratch, JsonArray output, IReadOnlyList<int> imageIndices)
        {
            var initialized = await CallAsync("initialize", new
            {
                clientInfo = new { name = "codex-mobile-queue-preparation", version = "1.0" },
                capabilities = new { experimentalApi = true },
            }).ConfigureAwait(false);
            if (!CodexProviderIdentity.IsUserAgent(Text(Field(initialized, "userAgent")))) throw Unavailable();
            await transport.SendAsync(NativeJson.Serialize(new { method = "initialized" }), ct).ConfigureAwait(false);

            const string name = "Codex Mobile native queue preparation";
            var started = await CallAsync("thread/start", new
            {
                cwd = working, ephemeral = false, runtimeWorkspaceRoots = Array.Empty<string>(),
                config = new Dictionary<string, int> { ["thread_unload_delay_secs"] = 0 },
            }).ConfigureAwait(false);
            var threadId = Text(Field(Field(started, "thread"), "id"));
            if (!Guid.TryParseExact(threadId, "D", out _)) throw Unavailable();
            await CallAsync("thread/name/set", new { threadId, name }).ConfigureAwait(false);
            var released = await CallAsync("thread/unsubscribe", new { threadId }).ConfigureAwait(false);
            if (Text(Field(released, "status")) is not ("unsubscribed" or "notLoaded")) throw Unavailable();
            for (;;)
            {
                var loaded = await CallAsync("thread/loaded/list", new { }).ConfigureAwait(false);
                var data = Field(loaded, "data");
                if (data.ValueKind != JsonValueKind.Array || Field(loaded, "nextCursor").ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined)) throw Unavailable();
                if (data.GetArrayLength() == 0) break;
                if (data.GetArrayLength() != 1 || Text(data[0]) != threadId) throw Unavailable();
                await Task.Delay(100, ct).ConfigureAwait(false);
            }
            await RequireUnloadedAsync(threadId!, name).ConfigureAwait(false);

            var clientUserMessageId = Guid.NewGuid().ToString("D");
            var added = await CallAsync("thread/queue/add", new { threadId, input = scratch, clientUserMessageId }).ConfigureAwait(false);
            var submission = Field(added, "queuedSubmission");
            if (Text(Field(submission, "clientUserMessageId")) != clientUserMessageId || Text(Field(submission, "id")) is not { Length: > 0 and <= 128 }) throw Unavailable();
            ApplyPreparedImages(scratch, Field(submission, "input"), output, imageIndices);
            await RequireUnloadedAsync(threadId!, name).ConfigureAwait(false);
            return output;
        }

        private async Task RequireUnloadedAsync(string threadId, string name)
        {
            var read = await CallAsync("thread/read", new { threadId, includeTurns = false }).ConfigureAwait(false);
            var thread = Field(read, "thread");
            if (Text(Field(thread, "id")) != threadId || Text(Field(thread, "name")) != name || Text(Field(Field(thread, "status"), "type")) != "notLoaded") throw Unavailable();
        }

        private async Task<JsonElement> CallAsync(string method, object parameters)
        {
            var id = ++requestId;
            await transport.SendAsync(NativeJson.Serialize(new { id, method, @params = parameters }), ct).ConfigureAwait(false);
            while (true)
            {
                byte[] frame;
                try { frame = await transport.ReceiveAsync(ct).ConfigureAwait(false); }
                catch (ApiFault fault) when (method == "thread/queue/add" && fault.Code == "source_budget_exceeded") { throw TooLarge(); }
                if (++replies > 512 || (bytes += frame.Length) > ReplyBudget) throw Unavailable();
                using var message = JsonDocument.Parse(frame, new JsonDocumentOptions { MaxDepth = 128 });
                var root = message.RootElement;
                var replyId = Field(root, "id");
                if (replyId.ValueKind == JsonValueKind.Undefined && Text(Field(root, "method")) is not null) continue;
                if (replyId.ValueKind != JsonValueKind.Number || !replyId.TryGetInt32(out var observed) || observed != id || Field(root, "method").ValueKind != JsonValueKind.Undefined) throw Unavailable();
                var error = Field(root, "error");
                if (error.ValueKind != JsonValueKind.Undefined)
                {
                    var code = Field(error, "code");
                    if (method == "thread/queue/add" && code.ValueKind == JsonValueKind.Number && code.TryGetInt32(out var number) && number == -32600 &&
                        Text(Field(error, "message"))?.StartsWith("local queued attachment is invalid: ", StringComparison.Ordinal) == true)
                        throw new ApiFault(422, "invalid_attachment", "Codex could not decode an uploaded image. Attach a valid image and try again.");
                    throw Unavailable();
                }
                var result = Field(root, "result");
                if (result.ValueKind != JsonValueKind.Object) throw Unavailable();
                return result.Clone();
            }
        }
    }

    private static void ApplyPreparedImages(JsonElement scratch, JsonElement prepared, JsonArray output, IReadOnlyList<int> imageIndices)
    {
        if (prepared.ValueKind != JsonValueKind.Array || prepared.GetArrayLength() != imageIndices.Count + 1 || !JsonElement.DeepEquals(scratch[0], prepared[0]))
            throw Unavailable();
        if (Bytes(prepared) > NativeQueueProjection.ContextBytes) throw TooLarge();
        for (var index = 0; index < imageIndices.Count; index++)
        {
            var result = prepared[index + 1];
            var detail = Field(scratch[index + 1], "detail");
            var preparedDetail = Field(result, "detail");
            if (Text(Field(result, "type")) != "image" || Field(result, "url") is not { ValueKind: JsonValueKind.String } url ||
                !IsInlineImage(url.GetString()!) || result.EnumerateObject().Count() != 3 ||
                (detail.ValueKind == JsonValueKind.Undefined ? preparedDetail.ValueKind != JsonValueKind.Null : !JsonElement.DeepEquals(detail, preparedDetail)))
                throw Unavailable();
            output[imageIndices[index]] = NativeJson.Own(result);
        }
        if (NativeJson.Serialize(output).Length > NativeQueueProjection.ContextBytes) throw TooLarge();
    }

    private static bool IsInlineImage(string url)
    {
        var separator = url.IndexOf(',');
        if (separator < 0 || separator + 1 == url.Length) return false;
        var mediaType = url.AsSpan(0, separator);
        return (mediaType is "data:image/png;base64" or "data:image/jpeg;base64" or "data:image/webp;base64" or "data:image/gif;base64") &&
            Base64.IsValid(url.AsSpan(separator + 1));
    }
}
