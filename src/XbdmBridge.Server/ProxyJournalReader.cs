using System.Text.Json;
using System.Text.Json.Serialization;
using XbdmBridge.Core;

namespace XbdmBridge.Server;

public sealed record ProxyJournalSummary(SessionId Session, int Events, long RawBytes,
    bool Finalized, long? LostEvents, string? StorageError, bool TrailingPartialRecord);

/// <summary>Bounded read-only sequential validation of a stopped local journal.
/// No whole-file allocation, no socket or replay effects.</summary>
public static class ProxyJournalReader
{
    private const int MaxLine = 128 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        MaxDepth = 12,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private sealed record Header(string format, int schema, SessionId session);
    private sealed record Footer(string kind, int retainedEvents, int rawBytes, long lostEvents, string? storageError);

    public static ProxyJournalSummary Read(string path, Action<CaptureEntry>? visit = null,
        CancellationToken cancellation = default) => ReadCore(path, visit, cancellation, false);

    public static ProxyJournalSummary ReadSimulator(string path, Action<CaptureEntry>? visit = null,
        CancellationToken cancellation = default) => ReadCore(path, visit, cancellation, true);

    public static bool IsSimulatorJournal(string path, CancellationToken cancellation = default)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var lines = new BoundedLines(stream, cancellation);
        if (!lines.Next(out var line)) throw new InvalidDataException("Missing journal header.");
        try
        {
            var header = JsonSerializer.Deserialize<Header>(line.Span, Options);
            if (header is null || header.schema != 1 || header.session.Value == Guid.Empty ||
                header.format is not (ProxyCaptureJournal.SimulatorFormat or ProxyCaptureJournal.ProxyFormat))
                throw new InvalidDataException("Invalid journal header.");
            return header.format == ProxyCaptureJournal.SimulatorFormat;
        }
        catch (JsonException ex) { throw new InvalidDataException("Malformed journal header.", ex); }
    }

    private static ProxyJournalSummary ReadCore(string path, Action<CaptureEntry>? visit,
        CancellationToken cancellation, bool simulator)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            65536, FileOptions.SequentialScan);
        if (stream.Length is < 1 or > ProxyCaptureJournal.FileLimit)
            throw new InvalidDataException("Journal size is outside the supported limit.");
        var lines = new BoundedLines(stream, cancellation);
        try
        {
            if (!lines.Next(out var line)) throw new InvalidDataException("Missing journal header.");
            var header = JsonSerializer.Deserialize<Header>(line.Span, Options);
            if (header is null || header.format != (simulator ? ProxyCaptureJournal.SimulatorFormat : ProxyCaptureJournal.ProxyFormat) ||
                header.schema != 1 || header.session.Value == Guid.Empty)
                throw new InvalidDataException("Invalid journal header.");
            int count = 0;
            long raw = 0;
            TimeSpan elapsed = TimeSpan.Zero;
            Footer? footer = null;
            // Bound concurrent stream accounting; closed connection state is discarded.
            var active = new Dictionary<ConnectionId, (long In, long Out)>();
            while (lines.Next(out line))
            {
                cancellation.ThrowIfCancellationRequested();
                if (footer is not null) throw new InvalidDataException("Data after journal footer.");
                using var doc = JsonDocument.Parse(line, new JsonDocumentOptions { MaxDepth = 12 });
                if (doc.RootElement.TryGetProperty("kind", out var kind) &&
                    kind.ValueKind == JsonValueKind.String && kind.GetString() == "journal-end")
                {
                    footer = JsonSerializer.Deserialize<Footer>(line.Span, Options);
                    if (footer is null || footer.retainedEvents != count || footer.rawBytes != raw ||
                        footer.lostEvents < 0)
                        throw new InvalidDataException("Journal footer totals do not match retained events.");
                    continue;
                }
                var entry = JsonSerializer.Deserialize<CaptureEntry>(line.Span, Options)
                    ?? throw new InvalidDataException("Missing event.");
                if (count >= ProxyCaptureJournal.EventLimit || entry.Sequence != count ||
                    entry.Elapsed < elapsed || string.IsNullOrWhiteSpace(entry.Kind) ||
                    entry.Kind.Length > 128 || entry.Detail?.Length > 65536 ||
                    entry.Action?.Value == Guid.Empty || entry.Request?.Value == Guid.Empty)
                    throw new InvalidDataException($"Invalid event metadata at sequence {count}.");
                if (count == 0 && entry.Kind != (simulator ? "simulator-session" : "proxy-session"))
                    throw new InvalidDataException("Missing journal session provenance.");
                if (simulator && (entry.Kind == "proxy-session" || entry.Kind.StartsWith("proxy-", StringComparison.Ordinal)))
                    throw new InvalidDataException("Proxy event in a simulator journal.");
                if (entry.Kind == "connected")
                {
                    if (entry.Connection.Value == Guid.Empty || active.Count >= 64 ||
                        !active.TryAdd(entry.Connection, (0, 0)))
                        throw new InvalidDataException("Invalid or excessive active connections.");
                }
                if (entry.Traffic is { } t)
                {
                    if (entry.Kind != "raw" || t.Session != header.session ||
                        t.Connection != entry.Connection || t.Sequence != entry.Sequence ||
                        t.Elapsed != entry.Elapsed || t.ObservedAt != entry.At ||
                        t.Length > 16384 || entry.Hex is not { } hex ||
                        hex.Length != t.Length * 2 || !hex.All(char.IsAsciiHexDigit) ||
                        !active.TryGetValue(entry.Connection, out var offsets))
                        throw new InvalidDataException($"Invalid raw event at sequence {count}.");
                    bool inbound = t.Direction == TrafficDirection.ClientToSimulator;
                    if (t.Offset != (inbound ? offsets.In : offsets.Out))
                        throw new InvalidDataException($"Noncontiguous stream at sequence {count}.");
                    active[entry.Connection] = inbound ? (t.Offset + t.Length, offsets.Out)
                        : (offsets.In, t.Offset + t.Length);
                    raw += t.Length;
                    if (raw > ProxyCaptureJournal.RawLimit)
                        throw new InvalidDataException("Raw byte limit exceeded.");
                }
                else if (entry.Kind == "raw" || entry.Hex is not null)
                    throw new InvalidDataException("Raw event lacks traffic metadata.");
                if (entry.Kind == "closed" && !active.Remove(entry.Connection))
                    throw new InvalidDataException("Unknown closed connection.");
                elapsed = entry.Elapsed;
                count++;
                visit?.Invoke(entry);
            }
            if (count == 0) throw new InvalidDataException("Missing journal session event.");
            if (footer is not null && lines.Partial)
                throw new InvalidDataException("Partial data after journal footer.");
            if (footer is not null && footer.lostEvents == 0 && active.Count != 0)
                throw new InvalidDataException("Finalized lossless journal has unclosed connections.");
            return new(header.session, count, raw, footer is not null,
                footer?.lostEvents, footer?.storageError, lines.Partial);
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException("Malformed proxy journal.", ex);
        }
    }

    // Read at most MaxLine bytes, including for hostile files without a newline.
    private sealed class BoundedLines(Stream stream, CancellationToken token)
    {
        private readonly byte[] _input = new byte[65536];
        private readonly byte[] _line = new byte[MaxLine];
        private int _start, _end;
        public bool Partial { get; private set; }

        public bool Next(out ReadOnlyMemory<byte> line)
        {
            int length = 0;
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (_start == _end)
                {
                    _end = stream.Read(_input);
                    _start = 0;
                    if (_end == 0)
                    {
                        Partial = length != 0;
                        line = default;
                        return false;
                    }
                }
                int newline = Array.IndexOf(_input, (byte)'\n', _start, _end - _start);
                int stop = newline < 0 ? _end : newline;
                int n = stop - _start;
                if (n > MaxLine - length) throw new InvalidDataException("Journal record exceeds 128 KiB.");
                _input.AsSpan(_start, n).CopyTo(_line.AsSpan(length));
                length += n;
                _start = stop;
                if (newline < 0) continue;
                _start++;
                if (length > 0 && _line[length - 1] == '\r') length--;
                if (length == 0) throw new InvalidDataException("Empty journal record.");
                line = _line.AsMemory(0, length);
                return true;
            }
        }
    }
}
