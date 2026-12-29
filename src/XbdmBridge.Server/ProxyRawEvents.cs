using System.Text;
using XbdmBridge.Core;

namespace XbdmBridge.Server;

public sealed record ProxyEventFilter(string Kind = "", string Connection = "", string Marker = "",
    long? FirstSequence = null, long? LastSequence = null);

public sealed record ProxyEventRow(CaptureEntry Entry, long? MarkerSequence, string Marker)
{
    public long Sequence => Entry.Sequence;
    public string Elapsed => Entry.Elapsed.ToString(@"hh\:mm\:ss\.fff");
    public string Connection => Entry.Connection.Value == Guid.Empty ? "" : Entry.Connection.ToString();
    public string Kind => Entry.Kind;
    public string Direction => Entry.Traffic?.Direction switch
    {
        TrafficDirection.ClientToSimulator => "Client → console",
        TrafficDirection.SimulatorToClient => "Console → client",
        _ => ""
    };
    public int? Bytes => Entry.Traffic?.Length;
    public string Summary => Entry.Detail is { } detail
        ? detail.Length <= 160 ? detail : detail[..159] + "…"
        : "";
}

public sealed record ProxyEventPage(ProxyJournalSummary Journal,
    IReadOnlyList<ProxyEventRow> Rows, long MatchingCount, long Skip);

public sealed record ProxyByteSlice(long Sequence, long Offset, int Length);
public sealed record ProxyByteRange(ProxyJournalSummary Journal, string Hex, IReadOnlyList<ProxyByteSlice> Sources);

/// <summary>Local, read-only access to original records, independent of protocol framing.</summary>
public static class ProxyRawEvents
{
    public const int MaxPageSize = 100;
    public const int MaxRangeBytes = 65536;

    /// <summary>Read an exact stream interval independent of framing. Never return a partial or ambiguous range.</summary>
    public static ProxyByteRange ReadRange(string path, Guid connection, TrafficDirection direction,
        long offset, int length, CancellationToken cancellation = default)
    {
        if (connection == Guid.Empty || !Enum.IsDefined(direction) || offset < 0 ||
            length is < 1 or > MaxRangeBytes || offset > long.MaxValue - length)
            throw new ArgumentException("Invalid connection, direction or byte range.");
        var sources = new List<ProxyByteSlice>();
        var bytes = new StringBuilder(length * 2);
        bool seenConnection = false;
        var journal = ProxyCaptureReader.Read(path, entry =>
        {
            if (entry.Connection.Value != connection) return;
            if (entry.Kind == "connected")
            {
                if (seenConnection) throw new InvalidDataException("Connection ID was reused. Inspect individual events.");
                seenConnection = true;
            }
            if (entry.Traffic is not { } traffic || traffic.Direction != direction) return;
            long start = Math.Max(offset, traffic.Offset);
            long end = Math.Min(offset + length, traffic.Offset + traffic.Length);
            if (start >= end) return;
            if (start != offset + bytes.Length / 2 || entry.Hex is not { } hex || hex.Length != traffic.Length * 2)
                throw new InvalidDataException("Inconsistent raw byte range.");
            int count = (int)(end - start);
            bytes.Append(hex, (int)(start - traffic.Offset) * 2, count * 2);
            sources.Add(new(entry.Sequence, start, count));
        }, cancellation, allowSimulatorJournal: true);
        if (bytes.Length != length * 2)
            throw new InvalidDataException("The requested byte range is not fully retained. Inspect individual events.");
        return new(journal, bytes.ToString(), sources.AsReadOnly());
    }

    public static ProxyEventPage Browse(string path, ProxyEventFilter filter,
        long skip = 0, int take = MaxPageSize, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        if (skip < 0 || take is < 1 or > MaxPageSize || filter.Kind.Length > 128 ||
            filter.Connection.Length > 36 || filter.Marker.Length > 1024 ||
            filter.FirstSequence is < 0 || filter.LastSequence is < 0 ||
            (filter.FirstSequence.HasValue && filter.LastSequence.HasValue &&
                filter.FirstSequence.Value > filter.LastSequence.Value))
            throw new ArgumentException("Invalid event filter or page.");
        Guid? connection = null;
        if (filter.Connection.Length > 0)
        {
            if (!Guid.TryParse(filter.Connection, out var parsed))
                throw new ArgumentException("Enter a full connection GUID.");
            connection = parsed;
        }
        var rows = new List<ProxyEventRow>(take);
        long matches = 0;
        ActionMarkerId? currentAction = null;
        long? currentSequence = null;
        string currentLabel = "(unmarked)";
        var summary = ProxyCaptureReader.Read(path, entry =>
        {
            if (entry.Kind == "action")
            {
                currentAction = entry.Action;
                currentSequence = entry.Sequence;
                string label = entry.Detail ?? "(unnamed marker)";
                currentLabel = label.Length <= 1024 ? label : label[..1023] + "…";
            }
            long? markerSequence = entry.Action is not null && entry.Action == currentAction
                ? currentSequence : null;
            string marker = entry.Action is null ? "(unmarked)" :
                markerSequence is not null ? currentLabel : "(unknown marker)";
            if (filter.FirstSequence is long first && entry.Sequence < first ||
                filter.LastSequence is long last && entry.Sequence > last ||
                connection is Guid id && entry.Connection.Value != id ||
                filter.Kind.Length > 0 && !entry.Kind.Contains(filter.Kind, StringComparison.OrdinalIgnoreCase) ||
                filter.Marker.Length > 0 &&
                    !marker.Contains(filter.Marker, StringComparison.OrdinalIgnoreCase) &&
                    !(markerSequence is long seq && filter.Marker == "#" + seq))
                return;
            if (matches++ >= skip && rows.Count < take)
                rows.Add(new(entry, markerSequence, marker));
        }, cancellation, allowSimulatorJournal: true);
        return new(summary, rows.AsReadOnly(), matches, skip);
    }

    /// <summary>All retained bytes of one event, never a reconstructed transaction.</summary>
    public static string HexDump(CaptureEntry entry)
    {
        if (entry.Traffic is not { } traffic || entry.Hex is not { } hex) return "";
        if (traffic.Length > 16384 || hex.Length != traffic.Length * 2)
            throw new InvalidDataException("Invalid proxy event size.");
        byte[] bytes = Convert.FromHexString(hex);
        var text = new StringBuilder(bytes.Length * 6);
        for (int i = 0; i < bytes.Length; i += 16)
        {
            text.Append((traffic.Offset + i).ToString("X8")).Append("  ");
            int count = Math.Min(16, bytes.Length - i);
            for (int j = 0; j < 16; j++)
                text.Append(j < count ? bytes[i + j].ToString("X2") : "  ").Append(' ');
            text.Append(" |");
            for (int j = 0; j < count; j++)
            {
                byte value = bytes[i + j];
                text.Append(value is >= 32 and <= 126 ? (char)value : '.');
            }
            text.AppendLine("|");
        }
        return text.ToString();
    }
}
