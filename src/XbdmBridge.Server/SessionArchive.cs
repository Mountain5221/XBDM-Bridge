using System.Text.Json;
using System.Text.Json.Serialization;
using XbdmBridge.Core;

namespace XbdmBridge.Server;

public sealed class ResearchSession
{
    internal ResearchSession(SessionId id, CaptureEntry[] entries, long lostEvents)
    {
        Id = id;
        Entries = Array.AsReadOnly(entries);
        LostEvents = lostEvents;
    }

    public SessionId Id { get; }
    public IReadOnlyList<CaptureEntry> Entries { get; }
    public long LostEvents { get; }
}

/// <summary>Portable schema-1 capture snapshots. Reopening has no listener or request-policy effects.</summary>
public static class SessionArchive
{
    public const int MaxFileBytes = 128 * 1024 * 1024;
    public const int MaxEntries = 65536;
    public const int MaxRawBytes = 32 * 1024 * 1024;
    private const int MaxRawEntryBytes = 4 * 1024 * 1024;
    private const int MaxEncodedEntryBytes = 9 * 1024 * 1024;
    private static readonly JsonSerializerOptions EntryOptions = new()
    {
        MaxDepth = 12,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    public static ResearchSession Load(string path, CancellationToken cancellation = default)
    {
        using var stream = File.OpenRead(path);
        if (stream.Length is < 1 or > MaxFileBytes)
            throw new InvalidDataException("Session file must be between 1 byte and 128 MiB.");
        cancellation.ThrowIfCancellationRequested();
        var bytes = new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1)
            throw new InvalidDataException("Session file changed while reading.");
        try { return Parse(bytes, cancellation); }
        catch (Exception ex) when (ex is JsonException or ArgumentException or FormatException or InvalidOperationException)
        {
            throw new InvalidDataException("The file contains invalid session data.", ex);
        }
    }

    public static void SaveNew(string path, ResearchSession session, CancellationToken cancellation = default)
    {
        Validate(session, cancellation);
        var destination = Path.GetFullPath(path);
        var temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".xbdmbridge-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                using var writer = new Utf8JsonWriter(file);
                writer.WriteStartObject();
                writer.WriteNumber("schema", 1);
                writer.WritePropertyName("session");
                JsonSerializer.Serialize(writer, session.Id, EntryOptions);
                writer.WriteStartArray("entries");
                foreach (var entry in session.Entries)
                {
                    cancellation.ThrowIfCancellationRequested();
                    JsonSerializer.Serialize(writer, entry, EntryOptions);
                    writer.Flush();
                    if (writer.BytesCommitted > MaxFileBytes)
                        throw new InvalidDataException("Session file exceeds 128 MiB.");
                }
                writer.WriteEndArray();
                writer.WriteNumber("lostEvents", session.LostEvents);
                writer.WriteEndObject();
                writer.Flush();
                if (writer.BytesCommitted > MaxFileBytes)
                    throw new InvalidDataException("Session file exceeds 128 MiB.");
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, destination);
            created = false;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }

    private static ResearchSession Parse(ReadOnlySpan<byte> bytes, CancellationToken cancellation)
    {
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = 12 });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            throw new InvalidDataException("Expected a session object.");

        int? schema = null;
        SessionId? id = null;
        long? lost = null;
        List<CaptureEntry>? entries = null;
        while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
        {
            var name = reader.GetString();
            if (!reader.Read()) throw new InvalidDataException("Missing session property value.");
            switch (name)
            {
                case "schema" when schema is null && reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var version):
                    schema = version;
                    if (schema != 1) throw new InvalidDataException("Unsupported session schema.");
                    break;
                case "session" when id is null:
                    id = JsonSerializer.Deserialize<SessionId>(ref reader, EntryOptions);
                    break;
                case "lostEvents" when lost is null && reader.TokenType == JsonTokenType.Number && reader.TryGetInt64(out var gaps):
                    lost = gaps;
                    break;
                case "entries" when entries is null:
                    entries = ReadEntries(ref reader, cancellation);
                    break;
                default:
                    throw new InvalidDataException("Unexpected, malformed, or duplicate session property.");
            }
        }
        if (reader.TokenType != JsonTokenType.EndObject || reader.Read() ||
            schema != 1 || id is null || lost is null || entries is null)
            throw new InvalidDataException("Missing or invalid session metadata.");

        var session = new ResearchSession(id.Value, entries.ToArray(), lost.Value);
        Validate(session, cancellation);
        return session;
    }

    private static List<CaptureEntry> ReadEntries(ref Utf8JsonReader reader, CancellationToken cancellation)
    {
        if (reader.TokenType != JsonTokenType.StartArray)
            throw new InvalidDataException("Expected a session entry array.");
        var entries = new List<CaptureEntry>();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            cancellation.ThrowIfCancellationRequested();
            if (entries.Count == MaxEntries || reader.TokenType != JsonTokenType.StartObject)
                throw new InvalidDataException("Expected at most 65,536 session entry objects.");
            var end = reader;
            end.Skip();
            if (end.BytesConsumed - reader.TokenStartIndex > MaxEncodedEntryBytes)
                throw new InvalidDataException("A session entry exceeds the encoded size limit.");
            entries.Add(JsonSerializer.Deserialize<CaptureEntry>(ref reader, EntryOptions)
                ?? throw new InvalidDataException("Missing session entry."));
        }
        if (reader.TokenType != JsonTokenType.EndArray)
            throw new InvalidDataException("Incomplete session entry array.");
        return entries;
    }

    private static void Validate(ResearchSession session, CancellationToken cancellation)
    {
        if (session.Id.Value == Guid.Empty || session.LostEvents < 0 || session.Entries.Count > MaxEntries)
            throw new InvalidDataException("Invalid session ID, gap count, or event count.");
        var rawBytes = 0L;
        var elapsed = TimeSpan.Zero;
        for (var index = 0; index < session.Entries.Count; index++)
        {
            cancellation.ThrowIfCancellationRequested();
            var entry = session.Entries[index];
            if (entry.Sequence != index || entry.Elapsed < elapsed ||
                string.IsNullOrWhiteSpace(entry.Kind) || entry.Kind.Length > 128 || entry.Detail?.Length > 65536 ||
                entry.Action?.Value == Guid.Empty || entry.Request?.Value == Guid.Empty)
                throw new InvalidDataException($"Invalid metadata for event {index}.");
            elapsed = entry.Elapsed;

            if (entry.Traffic is not { } traffic)
            {
                if (entry.Hex is not null || entry.Kind == "raw")
                    throw new InvalidDataException($"Missing raw metadata for event {index}.");
                continue;
            }

            rawBytes += traffic.Length;
            if (rawBytes > MaxRawBytes || traffic.Length > MaxRawEntryBytes ||
                entry.Kind != "raw" || traffic.Session != session.Id || traffic.Connection != entry.Connection ||
                traffic.Sequence != entry.Sequence || traffic.Elapsed != entry.Elapsed || traffic.ObservedAt != entry.At ||
                entry.Hex is not { } hex || hex.Length != traffic.Length * 2 || !hex.All(char.IsAsciiHexDigit))
                throw new InvalidDataException($"Invalid raw byte range or data limit for event {index}.");
        }
    }
}
