using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;
using CodexMobile.Core;

namespace CodexMobile.Infrastructure.Codex;

/// <summary>
/// Framed native IPC with a selective streaming JSON reader. A standard DOM or
/// Utf8JsonReader buffering an incomplete token would retain a whole multi-MiB
/// transcript string before it could be discarded. This reader validates the
/// entire wire grammar while storing only the audited projection.
/// </summary>
public sealed class DesktopStatusFrames(Action<JsonObject> receive, Func<string, bool>? pendingClaim = null)
{
    public const int MaximumWireBytes = 64 * 1024 * 1024;
    public const int MaximumStatusBytes = 512 * 1024;
    public const int MaximumClaimBytes = 24 * 1024 * 1024;
    private readonly byte[] header = new byte[4];
    private readonly char[] characters = new char[65538];
    private int headerBytes, remaining;
    private Decoder? decoder;
    private Projection? projection;
    private bool failed;
    internal Action<string>? NoClientFound { private get; init; }
    public int ProjectionPeakBytes { get; private set; }
    public int ScalarPeakCharacters { get; private set; }
    internal static ApiFault Invalid(string code = "desktop_protocol_error") => new(502, code, "Desktop returned an invalid or oversized status frame.", true);

    // One connection owns one feed loop. Nothing is published until an entire
    // frame validates, including trailing bytes and split UTF-8 sequences.
    public void Feed(ReadOnlySpan<byte> data)
    {
        if (failed) throw Invalid();
        try
        {
            while (!data.IsEmpty)
            {
                if (remaining == 0)
                {
                    var count = Math.Min(4 - headerBytes, data.Length);
                    data[..count].CopyTo(header.AsSpan(headerBytes)); data = data[count..]; headerBytes += count;
                    if (headerBytes < 4) continue;
                    var length = BinaryPrimitives.ReadUInt32LittleEndian(header); headerBytes = 0;
                    if (length is 0 or > MaximumWireBytes) throw Invalid("desktop_frame_budget");
                    remaining = (int)length;
                    decoder = new UTF8Encoding(false, true).GetDecoder();
                    projection = new(pendingClaim ?? (_ => false));
                }
                var bytes = Math.Min(Math.Min(remaining, data.Length), 65536);
                var countChars = decoder!.GetChars(data[..bytes], characters, flush: bytes == remaining);
                projection!.Feed(characters.AsSpan(0, countChars)); data = data[bytes..]; remaining -= bytes;
                if (remaining != 0) continue;
                var result = projection.Complete();
                var noClientFound = projection.NoClientFoundRequestId;
                ProjectionPeakBytes = Math.Max(ProjectionPeakBytes, projection.RetainedBytes);
                ScalarPeakCharacters = Math.Max(ScalarPeakCharacters, projection.ScalarPeakCharacters);
                projection = null; decoder = null;
                if (noClientFound is not null) NoClientFound?.Invoke(noClientFound);
                receive(result);
            }
        }
        catch (DecoderFallbackException) { failed = true; projection = null; decoder = null; throw Invalid(); }
        catch { failed = true; projection = null; decoder = null; throw; }
    }
    public void Complete()
    { if (failed || remaining != 0 || headerBytes != 0) throw Invalid(); }

    private sealed class Projection(Func<string, bool> claim)
    {
        private enum Position { ObjectKeyOrEnd, ObjectKey, Colon, Value, ObjectCommaOrEnd, ArrayValueOrEnd, ArrayValue, ArrayCommaOrEnd }
        private enum Lexical { None, String, Number, Literal }
        private sealed class Frame(object[] path, bool keep, bool array)
        {
            public object[] Path { get; } = path;
            public bool Keep { get; } = keep;
            public bool Array { get; } = array;
            public int Index { get; set; }
            public string Key { get; set; } = "";
            public JsonNode? Value { get; set; } = keep ? array ? new JsonArray() : new JsonObject() : null;
            public Position Position { get; set; } = array ? Position.ArrayValueOrEnd : Position.ObjectKeyOrEnd;
        }
        private readonly List<Frame> stack = [];
        private Lexical lexical;
        private JsonNode? root;
        private bool rootStarted, rootFinished, key, scalarKeep, escape;
        private object[] scalarPath = [];
        private StringBuilder? text;
        private string literal = "";
        private int literalPosition, unicodeDigits, unicodeValue, numberState;
        private readonly HashSet<int> incompletePatches = [];
        private string? retainedClaim;
        private int rootFields, rootFieldMask;
        public int RetainedBytes { get; private set; }
        public int ScalarPeakCharacters { get; private set; }
        private bool IsClaim => root is JsonObject obj && String(obj["type"]) == "response" && String(obj["method"]) == "thread-follower-remove-queued-message" && String(obj["requestId"]) is { } id && claim(id);
        private static string? String(JsonNode? value) => value is JsonValue scalar && scalar.TryGetValue<string>(out var result) ? result : null;
        public string? NoClientFoundRequestId => rootFields == 4 && rootFieldMask == 15 && root is JsonObject value &&
            String(value["type"]) == "response" && String(value["resultType"]) == "error" && String(value["error"]) == "no-client-found"
                ? String(value["requestId"]) : null;
        private Frame? Parent => stack.Count == 0 ? null : stack[^1];

        private (object[] Path, bool Keep) Next()
        {
            var parent = Parent;
            var path = parent is null ? [] : parent.Path.Append(parent.Array ? (object)parent.Index++ : parent.Key).ToArray();
            if (path.Length > 128) throw Invalid("desktop_nesting_budget");
            return (path, (parent?.Keep ?? true) && DesktopProjectionPaths.Allowed(path, IsClaim));
        }
        private void Put(object[] path, bool keep, JsonNode? value, int bytes)
        {
            if (!keep) return;
            if (path.Length >= 2 && Equals(path[0], "result") && Equals(path[1], "removed")) retainedClaim ??= String(root?["requestId"]);
            RetainedBytes += bytes;
            if (RetainedBytes > (IsClaim ? MaximumClaimBytes : MaximumStatusBytes)) throw Invalid("desktop_projection_budget");
            var parent = Parent;
            if (parent is null) root = value;
            else if (parent.Value is JsonArray array)
            {
                var index = (int)path[^1]; while (array.Count <= index) array.Add((JsonNode?)null); array[index] = value;
            }
            else ((JsonObject)parent.Value!)[(string)path[^1]] = value;
        }
        private void ConsumeValue()
        {
            var parent = Parent;
            if (parent is null)
            { if (rootStarted) throw Invalid(); rootStarted = true; return; }
            parent.Position = parent.Position switch
            {
                Position.Value => Position.ObjectCommaOrEnd,
                Position.ArrayValueOrEnd or Position.ArrayValue => Position.ArrayCommaOrEnd,
                _ => throw Invalid()
            };
        }
        private void BeginContainer(bool array)
        {
            ConsumeValue(); var next = Next(); var frame = new Frame(next.Path, next.Keep, array);
            Put(next.Path, next.Keep, frame.Value, 16); stack.Add(frame);
        }
        private void EndContainer(bool array)
        {
            var parent = Parent ?? throw Invalid();
            if (parent.Array != array || (array ? parent.Position is not (Position.ArrayValueOrEnd or Position.ArrayCommaOrEnd) : parent.Position is not (Position.ObjectKeyOrEnd or Position.ObjectCommaOrEnd))) throw Invalid();
            stack.RemoveAt(stack.Count - 1); if (stack.Count == 0) rootFinished = true;
        }
        private void BeginScalar(bool isKey)
        {
            key = isKey;
            if (key) { scalarPath = []; scalarKeep = true; }
            else { ConsumeValue(); var next = Next(); scalarPath = next.Path; scalarKeep = next.Keep; }
            text = scalarKeep ? new StringBuilder() : null;
        }
        private void Append(char value)
        {
            if (!scalarKeep) return;
            text!.Append(value); ScalarPeakCharacters = Math.Max(ScalarPeakCharacters, text.Length);
            var limit = key ? 256 : scalarPath.Length >= 2 && Equals(scalarPath[0], "result") && Equals(scalarPath[1], "removed") ? MaximumClaimBytes
                : scalarPath.Contains("latestCollaborationMode") || scalarPath.Contains("developer_instructions") ? 65536 : 2048;
            if (text.Length <= limit) return;
            if (key) throw Invalid("desktop_key_budget");
            if (scalarPath.Length < 5 || !Equals(scalarPath[2], "patches") || !Equals(scalarPath[4], "value")) throw Invalid("desktop_scalar_budget");
            if (scalarPath[3] is int index) incompletePatches.Add(index);
            scalarKeep = false; text = null;
        }
        private void FinishScalar(JsonNode? value, int bytes = 16)
        {
            Put(scalarPath, scalarKeep, value, bytes); if (stack.Count == 0) rootFinished = true;
            lexical = Lexical.None; text = null;
        }
        private void FinishString()
        {
            var value = text?.ToString();
            if (key)
            {
                var parent = Parent!; parent.Key = value!; parent.Position = Position.Colon;
                // Check the complete raw envelope before projection discards
                // unknown fields. Four fields and all four bits exclude both
                // duplicate keys and extra members without retaining their names.
                if (parent.Path.Length == 0)
                {
                    rootFields++;
                    rootFieldMask |= value switch { "type" => 1, "requestId" => 2, "resultType" => 4, "error" => 8, _ => 0 };
                }
                if (parent.Keep && parent.Path.Contains("requests") && parent.Path.Length >= 2 && Equals(parent.Path[^2], "requestedSchema") && Equals(parent.Path[^1], "properties"))
                    ((JsonObject)parent.Value!)["__hasFields"] = true;
                if (parent.Keep && parent.Path.Contains("requests") && parent.Path.Length >= 1 && Equals(parent.Path[^1], "requestedSchema") && value is "__proto__" or "constructor" or "prototype")
                    ((JsonObject)parent.Value!)["__hasUnknownFields"] = true;
                lexical = Lexical.None; text = null; return;
            }
            FinishScalar(scalarKeep ? JsonValue.Create(value) : null, value is null ? 0 : Encoding.UTF8.GetByteCount(value));
        }
        public void Feed(ReadOnlySpan<char> data)
        {
            foreach (var character in data)
            {
                var again = true;
                while (again)
                {
                    again = false;
                    if (lexical == Lexical.String) { StringCharacter(character); continue; }
                    if (lexical == Lexical.Number)
                    {
                        if (NumberCharacter(character)) continue;
                        FinishNumber(); again = true; continue;
                    }
                    if (lexical == Lexical.Literal)
                    {
                        if (literalPosition < literal.Length)
                        { if (character != literal[literalPosition++]) throw Invalid(); continue; }
                        FinishScalar(literal == "null" ? null : JsonValue.Create(literal == "true")); again = true; continue;
                    }
                    if (character is ' ' or '\t' or '\r' or '\n') continue;
                    if (rootFinished) throw Invalid();
                    switch (character)
                    {
                        case '{': BeginContainer(false); break;
                        case '[': BeginContainer(true); break;
                        case '}': EndContainer(false); break;
                        case ']': EndContainer(true); break;
                        case ':':
                            if (Parent?.Position != Position.Colon) throw Invalid(); Parent.Position = Position.Value; break;
                        case ',':
                            if (Parent is not { } parent) throw Invalid();
                            parent.Position = parent.Position switch { Position.ObjectCommaOrEnd => Position.ObjectKey, Position.ArrayCommaOrEnd => Position.ArrayValue, _ => throw Invalid() }; break;
                        case '"':
                            BeginScalar(Parent?.Position is Position.ObjectKeyOrEnd or Position.ObjectKey); escape = false; unicodeDigits = 0; lexical = Lexical.String; break;
                        case 't': case 'f': case 'n':
                            BeginScalar(false); literal = character == 't' ? "true" : character == 'f' ? "false" : "null"; literalPosition = 1; lexical = Lexical.Literal; break;
                        default:
                            if (character != '-' && !char.IsAsciiDigit(character)) throw Invalid();
                            BeginScalar(false); lexical = Lexical.Number; numberState = 0;
                            if (!NumberCharacter(character)) throw Invalid(); break;
                    }
                }
            }
        }
        private void StringCharacter(char value)
        {
            if (unicodeDigits != 0)
            {
                var digit = value is >= '0' and <= '9' ? value - '0' : value is >= 'a' and <= 'f' ? value - 'a' + 10 : value is >= 'A' and <= 'F' ? value - 'A' + 10 : -1;
                if (digit < 0) throw Invalid(); unicodeValue = unicodeValue * 16 + digit;
                if (--unicodeDigits == 0) Append((char)unicodeValue); return;
            }
            if (escape)
            {
                escape = false;
                if (value == 'u') { unicodeDigits = 4; unicodeValue = 0; return; }
                Append(value switch { '"' => '"', '\\' => '\\', '/' => '/', 'b' => '\b', 'f' => '\f', 'n' => '\n', 'r' => '\r', 't' => '\t', _ => throw Invalid() }); return;
            }
            if (value == '"') { FinishString(); return; }
            if (value == '\\') { escape = true; return; }
            if (value < 32) throw Invalid(); Append(value);
        }
        private bool NumberCharacter(char value)
        {
            var digit = char.IsAsciiDigit(value);
            var next = numberState switch
            {
                0 => value == '-' ? 1 : value == '0' ? 2 : value is >= '1' and <= '9' ? 3 : -1,
                1 => value == '0' ? 2 : value is >= '1' and <= '9' ? 3 : -1,
                2 => value == '.' ? 4 : value is 'e' or 'E' ? 6 : -1,
                3 => digit ? 3 : value == '.' ? 4 : value is 'e' or 'E' ? 6 : -1,
                4 => digit ? 5 : -1,
                5 => digit ? 5 : value is 'e' or 'E' ? 6 : -1,
                6 => value is '+' or '-' ? 7 : digit ? 8 : -1,
                7 => digit ? 8 : -1,
                8 => digit ? 8 : -1,
                _ => -1
            };
            if (next == -1) return false;
            numberState = next; Append(value); return true;
        }
        private void FinishNumber()
        {
            if (numberState is not (2 or 3 or 5 or 8)) throw Invalid();
            JsonNode? value = null;
            if (scalarKeep)
            {
                if (!double.TryParse(text!.ToString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var number)) throw Invalid();
                value = double.IsFinite(number) ? JsonValue.Create(number) : null;
            }
            FinishScalar(value);
        }
        public JsonObject Complete()
        {
            if (lexical == Lexical.Number) FinishNumber();
            else if (lexical == Lexical.Literal && literalPosition == literal.Length) FinishScalar(literal == "null" ? null : JsonValue.Create(literal == "true"));
            if (lexical != Lexical.None || !rootFinished || stack.Count != 0 || root is not JsonObject result) throw Invalid();
            if (retainedClaim is not null && (!IsClaim || String(result["requestId"]) != retainedClaim)) throw Invalid();
            if (result["params"] is JsonObject parameters && parameters["change"] is JsonObject change && change["patches"] is JsonArray patches)
            {
                for (var index = patches.Count - 1; index >= 0; index--)
                {
                    if (patches[index] is not JsonObject patch || patch["path"] is not JsonArray path || !DesktopProjectionPaths.State(path.Select(PathPart).ToArray())) patches.RemoveAt(index);
                    else if (incompletePatches.Contains(index)) change["type"] = "incomplete";
                }
                if (patches.Any(node => node is JsonObject patch && String(patch["op"]) != "remove" && !patch.ContainsKey("value"))) change["type"] = "incomplete";
            }
            return result;
        }
        private static object PathPart(JsonNode? node)
        {
            if (node is JsonValue value)
            {
                if (value.TryGetValue<string>(out var text)) return text;
                if (value.TryGetValue<double>(out var number) && number == Math.Truncate(number) && number is >= int.MinValue and <= int.MaxValue) return (int)number;
            }
            return new object();
        }
    }
}
