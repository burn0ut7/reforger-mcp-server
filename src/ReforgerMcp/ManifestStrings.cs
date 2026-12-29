using System.Text.Json;
using System.Text.Json.Serialization;

namespace ReforgerMcp;

// A catalogue repeats the source, archive and storage on every entry, and often
// shares paths and hashes across archives. Pool only during one manifest read.
internal sealed class ManifestStrings : JsonConverter<string>
{
    private readonly char[] scratch = new char[512];
    private HashSet<string>.AlternateLookup<ReadOnlySpan<char>> lookup;
    private readonly CancellationToken cancellation;

    private ManifestStrings(CancellationToken cancellation)
    {
        this.cancellation = cancellation;
        lookup = new HashSet<string>(StringComparer.Ordinal).GetAlternateLookup<ReadOnlySpan<char>>();
    }

    internal static PakSnapshot ReadSnapshot(Stream input, JsonSerializerOptions manifest, CancellationToken cancellation)
    {
        var pool = new ManifestStrings(cancellation);
        var options = new JsonSerializerOptions(manifest) { Converters = { pool } };
        try
        {
            return JsonSerializer.Deserialize<PakSnapshot>(input, options)
                ?? throw new InvalidDataException("Invalid PAK manifest.");
        }
        finally { pool.lookup = default; } // Serializer metadata may outlive this load.
    }

    public override string Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
    {
        cancellation.ThrowIfCancellationRequested();
        // A UTF-8 token always fits in at most its byte length in UTF-16 code units.
        // Use the serializer's usual decoding for unusually long or segmented values.
        var large = reader.HasValueSequence || reader.ValueSpan.Length > scratch.Length ? reader.GetString() : null;
        ReadOnlySpan<char> value = large is not null ? large : scratch.AsSpan(0, reader.CopyString(scratch));
        if (lookup.TryGetValue(value, out var known)) return known;
        var text = large ?? value.ToString();
        lookup.Set.Add(text);
        return text;
    }

    public override string ReadAsPropertyName(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options) => reader.GetString()!;
    public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
}
