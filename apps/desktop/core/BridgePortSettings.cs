using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace CodexMobile.Host;

/// <summary>Atomically changes only the selected profile's port after its replacement listener is ready.</summary>
internal sealed class BridgePortSettings
{
    private readonly string file;
    private readonly byte[] original;
    private readonly byte[] replacement;

    public BridgePortSettings(string file, HostSettings current, HostSettings next)
    {
        this.file = Path.GetFullPath(file);
        HostSettings.RejectLinkedAncestors(this.file);
        if (new FileInfo(this.file).Length > 32768) throw new InvalidOperationException("Bridge configuration exceeds its size budget.");
        original = File.ReadAllBytes(this.file);
        if (original.Length > 32768) throw new InvalidOperationException("Bridge configuration exceeds its size budget.");
        var text = Encoding.UTF8.GetString(original).TrimStart('\uFEFF');
        var saved = JsonSerializer.Deserialize<HostSettings>(text, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("Bridge configuration is missing.");
        saved.Validate();
        if (JsonSerializer.Serialize(saved) != JsonSerializer.Serialize(current))
            throw new InvalidOperationException("Bridge configuration changed. Reload the profile before changing its port.");
        var json = JsonNode.Parse(text)!.AsObject();
        Set(json, "Port", next.Port);
        if (!next.Preview) Set(json, "ProtectedPort", next.Port);
        // Older serializers included this derived, read-only property.
        var address = json.Select(row => row.Key).SingleOrDefault(key => key.Equals("Address", StringComparison.OrdinalIgnoreCase));
        if (address is not null) json[address] = next.Address;
        replacement = Encoding.UTF8.GetBytes(json.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + Environment.NewLine);
        if (replacement.Length > 32768) throw new InvalidOperationException("Bridge configuration exceeds its size budget.");
    }

    private static void Set(JsonObject json, string name, int value)
    {
        var key = json.Select(row => row.Key).SingleOrDefault(key => key.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? name;
        json[key] = value;
    }

    public void Commit()
    {
        HostSettings.RejectLinkedAncestors(file);
        var temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(replacement);
                stream.Flush(flushToDisk: true);
            }
            if (!File.ReadAllBytes(file).AsSpan().SequenceEqual(original))
                throw new IOException("Bridge configuration changed during the port switch.");
            File.Move(temporary, file, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }
}
