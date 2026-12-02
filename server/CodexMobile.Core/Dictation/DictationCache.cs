using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;
using CodexMobile.Contracts;
using CodexMobile.Core.Persistence;

namespace CodexMobile.Core.Dictation;

public interface IDictationSource
{
    Task<string> TranscribeAsync(byte[] audio, string? language, string epoch, Func<CancellationToken, Task> verify, CancellationToken ct);
}

/// <summary>Volatile, device-scoped receipts. Neither recordings nor text are persisted.</summary>
public sealed class DictationCache(TimeProvider clock) : IAsyncDisposable
{
    public const int AudioBytes = 1_920_044, TextBytes = 16_384, ResponseBytes = 65_536, Base64Limit = (AudioBytes + 2) / 3 * 4;
    private sealed class Receipt(string scope, string hash, long expires)
    {
        internal readonly string Scope = scope, Hash = hash;
        internal long Expires = expires;
        internal DictationResult? Result;
        internal Task<DictationResult>? Task;
        internal readonly CancellationTokenSource Cancel = new();
        internal int Callers;
    }
    private readonly object gate = new();
    private readonly Dictionary<string, Receipt> entries = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> running = new(StringComparer.Ordinal);
    private readonly HashSet<Task<DictationResult>> owned = [];
    private bool closed;
    private Task? disposal;
    private long Now => clock.GetUtcNow().ToUnixTimeMilliseconds();
    public static byte[] Decode(DictationRequest input)
    {
        var value = input.AudioBase64;
        if (value is null || value.Length > Base64Limit || value.Length % 4 != 0 || !Regex.IsMatch(value, "\\A[A-Za-z0-9+/]*={0,2}\\z", RegexOptions.CultureInvariant))
            throw new ApiFault(400, "invalid_audio", "Record up to sixty seconds of audio and try again.");
        byte[] audio;
        try { audio = Convert.FromBase64String(value); }
        catch (FormatException) { throw new ApiFault(400, "invalid_audio", "Record up to sixty seconds of audio and try again."); }
        bool Word(int start, string text) => audio.AsSpan(start, text.Length).SequenceEqual(Encoding.ASCII.GetBytes(text));
        uint UInt(int at) => BinaryPrimitives.ReadUInt32LittleEndian(audio.AsSpan(at));
        ushort Short(int at) => BinaryPrimitives.ReadUInt16LittleEndian(audio.AsSpan(at));
        if (Convert.ToBase64String(audio) != value || audio.Length < 8044 || audio.Length > AudioBytes || (audio.Length - 44) % 2 != 0 ||
            !Word(0, "RIFF") || UInt(4) != audio.Length - 8 || !Word(8, "WAVEfmt ") || UInt(16) != 16 || Short(20) != 1 || Short(22) != 1 ||
            UInt(24) != 16000 || UInt(28) != 32000 || Short(32) != 2 || Short(34) != 16 || !Word(36, "data") || UInt(40) != audio.Length - 44)
            throw new ApiFault(400, "invalid_audio", "The recording must be mono PCM16 WAV at 16 kHz, between 0.25 and 60 seconds.");
        if (input.Language is not null && !Regex.IsMatch(input.Language, "\\A[A-Za-z]{2,8}(?:-[A-Za-z0-9]{1,8}){0,3}\\z", RegexOptions.CultureInvariant))
            throw new ApiFault(400, "invalid_language", "Choose a supported recording language.");
        return audio;
    }
    public Task<DictationResult> ExecuteAsync(string scope, DictationRequest input, CancellationToken ct, Func<byte[], CancellationToken, Task<string>> work)
    {
        ct.ThrowIfCancellationRequested();
        var audio = Decode(input);
        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        digest.AppendData(audio); digest.AppendData([0]); digest.AppendData(Encoding.UTF8.GetBytes(input.Language ?? ""));
        var hash = Convert.ToHexStringLower(digest.GetHashAndReset());
        var key = LegacyJson.Stringify(JsonSerializer.SerializeToElement(new[] { scope, input.OperationId }, ApiJson.Wire)); Receipt entry; Task<DictationResult> task;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(closed, this); PruneLocked();
            if (entries.TryGetValue(key, out var previous))
            {
                if (previous.Hash != hash) throw new ApiFault(409, "operation_conflict", "This dictation ID belongs to a different recording.");
                if (previous.Result is { } result) return Task.FromResult(result);
                entry = previous;
            }
            else entry = null!;
            if (entry is null || entry.Task is null)
            {
                if (running.GetValueOrDefault(scope) >= 1 || running.Values.Sum() >= 2)
                    throw new ApiFault(429, "dictation_busy", "Another recording is being transcribed. Retry when it finishes.", true);
                if (previous is null && entries.Count >= 64) throw new ApiFault(429, "dictation_busy", "The recent dictation cache is full. Retry in a few minutes.", true);
                entry = new(scope, hash, Now + 300000); entries[key] = entry;
                running[scope] = running.GetValueOrDefault(scope) + 1;
                entry.Task = Task.Run(() => RunAsync(key, entry, input.OperationId, audio, work));
                owned.Add(entry.Task);
                _ = entry.Task.ContinueWith(failed => { _ = failed.Exception; }, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            task = entry.Task; entry.Callers++;
        }
        return SubscribeAsync(entry, task, ct);
    }
    private async Task<DictationResult> SubscribeAsync(Receipt entry, Task<DictationResult> task, CancellationToken ct)
    {
        try { return await task.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw Cancelled(); }
        finally
        {
            lock (gate) if (--entry.Callers == 0 && ReferenceEquals(entry.Task, task)) entry.Cancel.Cancel();
        }
    }
    private async Task<DictationResult> RunAsync(string key, Receipt entry, string operation, byte[] audio, Func<byte[], CancellationToken, Task<string>> work)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45), clock);
        using var canceled = CancellationTokenSource.CreateLinkedTokenSource(entry.Cancel.Token, timeout.Token);
        try
        {
            canceled.Token.ThrowIfCancellationRequested(); var text = await work(audio, canceled.Token).ConfigureAwait(false); canceled.Token.ThrowIfCancellationRequested();
            if (text is null || Encoding.UTF8.GetByteCount(text) > TextBytes) throw new ApiFault(502, "dictation_response_invalid", "The transcription response exceeded its text limit.");
            var result = new DictationResult(operation, text);
            if (Encoding.UTF8.GetByteCount(LegacyJson.Stringify(JsonSerializer.SerializeToElement(result, ApiJson.Wire))) > ResponseBytes) throw new ApiFault(502, "dictation_response_invalid", "The encoded transcription response exceeded its limit.");
            lock (gate) if (entries.GetValueOrDefault(key) == entry) { entry.Result = result; entry.Expires = Now + 300000; }
            return result;
        }
        catch (Exception) when (canceled.IsCancellationRequested)
        { throw timeout.IsCancellationRequested ? new ApiFault(504, "dictation_timeout", "Transcription timed out. Retry this recording explicitly.", true) : Cancelled(); }
        finally
        {
            lock (gate)
            {
                owned.Remove(entry.Task!); entry.Task = null;
                var count = running[entry.Scope] - 1; if (count == 0) running.Remove(entry.Scope); else running[entry.Scope] = count;
                entry.Cancel.Dispose();
            }
        }
    }
    private static ApiFault Cancelled() => new(499, "dictation_cancelled", "Dictation was cancelled.", true);
    public void Prune() { lock (gate) PruneLocked(); }
    private void PruneLocked()
    {
        foreach (var (key, entry) in entries.ToArray()) if (entry.Task is null && entry.Expires <= Now) { entries.Remove(key); entry.Cancel.Dispose(); }
    }
    public void Clear(string? scope = null)
    {
        lock (gate)
            foreach (var (key, entry) in entries.ToArray()) if (scope is null || entry.Scope == scope)
            { entries.Remove(key); if (entry.Task is not null) entry.Cancel.Cancel(); else entry.Cancel.Dispose(); }
    }
    public ValueTask DisposeAsync()
    {
        lock (gate) { closed = true; Clear(); return new(disposal ??= DrainAsync(owned.ToArray())); }
    }
    private static async Task DrainAsync(Task<DictationResult>[] tasks) { try { await Task.WhenAll(tasks).ConfigureAwait(false); } catch { /* Every caller receives its result; shutdown still drains all owned work. */ } }
}
