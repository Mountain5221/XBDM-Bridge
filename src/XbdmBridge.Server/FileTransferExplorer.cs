using XbdmBridge.Core;

namespace XbdmBridge.Server;

public sealed record FileTransferRow(string Command, string RequestPreview, ConnectionId Connection,
    long RequestSequence, long? RequestOffset, long LastSequence, string Marker,
    int? Status, string Outcome, long? PayloadBytes, bool CanRetain)
{
    public string? RemotePath { get; init; }
    public string? DestinationPath { get; init; }
    public string Operation => Command switch { "sendfile" => "Upload", "getfile" => "Download", "delete" => "Delete request", "rename" => "Rename request", _ => Command };
    public string PathLabel => Command == "rename" && DestinationPath is not null
        ? (RemotePath ?? "(unrecognized source)") + " → " + DestinationPath
        : RemotePath ?? "(unrecognized path; inspect request)";
}

public sealed record FileTransferPage(ProxyJournalSummary Journal, string Mode,
    IReadOnlyList<FileTransferRow> Rows, long MatchingCount, long Skip, int? UnsupportedStreams)
{
    public bool IncludesDeletes { get; init; }
}

public sealed record FileTransferRetentionResult(string Path, Guid ArtifactId, string RemotePath,
    uint DeclaredLength, int RetainedLength, bool PayloadComplete, string Sha256, string Outcome);

/// <summary>Bounded local selection of file transfer attempts in either journal mode.
/// A candidate is not a verified artifact; retention revalidates the source and framing.</summary>
public static class FileTransferExplorer
{
    public const int PageSize = 100;

    public static FileTransferPage Browse(string path, long skip = 0,
        CancellationToken cancellation = default) => BrowseCore(path, skip, false, cancellation);

    /// <summary>File requests including observed DELETE and RENAME; never alters local or remote files.</summary>
    public static FileTransferPage BrowseLifecycle(string path, long skip = 0,
        CancellationToken cancellation = default) => BrowseCore(path, skip, true, cancellation);

    private static FileTransferPage BrowseCore(string path, long skip, bool includeDeletes, CancellationToken cancellation)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(skip);
        cancellation.ThrowIfCancellationRequested();
        if (!Path.GetExtension(path).Equals(".jsonl", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("File transfer browsing requires a stopped JSONL journal.");
        using var lease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (ProxyJournalReader.IsSimulatorJournal(path, cancellation))
            return BrowseSimulator(path, skip, includeDeletes, cancellation);

        var rows = new List<FileTransferRow>(PageSize);
        long matches = 0;
        var report = ProxyDiscovery.ObserveTransactions(path, row =>
        {
            if (!IsFileRequest(row.Command, includeDeletes)) return;
            if (matches++ < skip || rows.Count >= PageSize) return;
            rows.Add(FromProxy(row));
        }, cancellation);
        return new(report.Journal, "proxy", rows.AsReadOnly(), matches, skip, report.UnsupportedStreams) { IncludesDeletes = includeDeletes };
    }

    internal static FileTransferRow FromProxy(ProxyTransactionRow row)
    {
        long last = Math.Max(row.RequestEndSequence, row.ResponseEndSequence ?? row.RequestEndSequence);
        if (row.Upload?.LastPayloadSequence is long payloadLast) last = Math.Max(last, payloadLast);
        bool candidate = row.Command == "sendfile"
            ? row.Upload is { } upload && upload.DeclaredLength <= DownloadRetention.MaxPayloadBytes
            : row.Command == "getfile" && row.Status == 203 && row.ResponseOffset is not null && row.ResponseBytes > 0;
        return new(row.Command, row.RequestPreview, row.Connection, row.RequestSequence,
            row.RequestOffset, last, row.Marker, row.Status, row.Outcome, row.PayloadBytes, candidate)
        { RemotePath = row.Upload?.RemotePath ?? ReadPath(row.Command, row.RequestPreview),
            DestinationPath = ReadDestination(row.Command, row.RequestPreview) };
    }

    private sealed class SimulatorSelection(FileTransferRow row)
    {
        public FileTransferRow Row = row;
        public bool UploadReady;
        public readonly byte[] Prefix = new byte[4];
        public int PrefixLength;
    }

    private static FileTransferPage BrowseSimulator(string path, long skip, bool includeDeletes, CancellationToken cancellation)
    {
        var selections = new List<SimulatorSelection>(PageSize);
        var tracked = new Dictionary<(ConnectionId, RequestId), SimulatorSelection>();
        long matches = 0;
        ActionMarkerId? markerId = null;
        string marker = "(unmarked)";
        var journal = ProxyJournalReader.ReadSimulator(path, entry =>
        {
            if (entry.Kind == "action")
            {
                markerId = entry.Action;
                marker = Preview(entry.Detail ?? "(unnamed marker)");
            }

            if (entry.Kind == "request" && entry.Request is { } request && entry.Detail is { } line)
            {
                var parsed = XbdmArguments.SplitCommand(line);
                string verb = parsed.Verb.ToLowerInvariant();
                if (!IsFileRequest(verb, includeDeletes)) return;
                if (matches++ < skip || selections.Count >= PageSize) return;
                string context = entry.Action is null ? "(unmarked)" :
                    entry.Action == markerId ? marker : "(unknown marker)";
                var selection = new SimulatorSelection(new(verb, Preview(line), entry.Connection,
                    entry.Sequence, null, entry.Sequence, context, null, "Request recorded", null, false)
                { RemotePath = ReadPath(verb, line), DestinationPath = ReadDestination(verb, line) });
                if (!tracked.TryAdd((entry.Connection, request), selection))
                    throw new InvalidDataException("Duplicate selected simulator request ID.");
                selections.Add(selection);
                return;
            }

            if (entry.Request is not { } id || !tracked.TryGetValue((entry.Connection, id), out var item)) return;
            var row = item.Row with { LastSequence = entry.Sequence };
            if (entry.Kind == "upload-ready") item.UploadReady = true;
            if (entry.Traffic is { } traffic)
            {
                if (traffic.Direction == TrafficDirection.SimulatorToClient && item.PrefixLength < 4)
                {
                    byte[] bytes = Convert.FromHexString(entry.Hex!);
                    int count = Math.Min(4 - item.PrefixLength, bytes.Length);
                    bytes.AsSpan(0, count).CopyTo(item.Prefix.AsSpan(item.PrefixLength));
                    item.PrefixLength += count;
                    if (item.PrefixLength == 4 &&
                        item.Prefix[0] is >= (byte)'0' and <= (byte)'9' &&
                        item.Prefix[1] is >= (byte)'0' and <= (byte)'9' &&
                        item.Prefix[2] is >= (byte)'0' and <= (byte)'9' && item.Prefix[3] == '-')
                        row = row with { Status = (item.Prefix[0] - '0') * 100 +
                            (item.Prefix[1] - '0') * 10 + item.Prefix[2] - '0' };
                }
                else if (traffic.Direction == TrafficDirection.ClientToSimulator && row.Command == "sendfile")
                    row = row with { PayloadBytes = checked((row.PayloadBytes ?? 0) + traffic.Length) };
            }
            if (entry.Kind is "request-sent" or "request-failed" or "request-timeout" or
                "request-canceled" or "request-disconnected" or "request-unmatched")
            {
                row = row with { Outcome = entry.Kind };
                tracked.Remove((entry.Connection, id));
            }
            item.Row = row with
            {
                CanRetain = row.Command == "getfile" ? row.Status == 203 :
                    row.Command == "sendfile" && item.UploadReady && row.Status == 204
            };
        }, cancellation);
        return new(journal, "simulator", Array.AsReadOnly(selections.Select(item => item.Row).ToArray()),
            matches, skip, null) { IncludesDeletes = includeDeletes };
    }

    /// <summary>Revalidate selection under a read-only lease, then explicitly write a new private artifact.
    /// No client-supplied path is used for local storage.</summary>
    public static FileTransferRetentionResult Retain(string path, FileTransferPage page, FileTransferRow selected,
        string localDirectory, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(selected);
        if (!selected.CanRetain || !page.Rows.Contains(selected))
            throw new InvalidDataException("Select a supported transfer candidate from this page.");
        cancellation.ThrowIfCancellationRequested();
        using var lease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var current = BrowseCore(path, page.Skip, page.IncludesDeletes, cancellation);
        if (current.Journal != page.Journal || current.Mode != page.Mode || !current.Rows.Contains(selected))
            throw new InvalidDataException("Selected capture or transfer changed. Refresh the page.");
        return RetainUnderLease(path, selected, localDirectory, cancellation);
    }

    // The automatic pass holds the same read lease from selection through extraction.
    // Both extractors independently verify the source coordinates and framing.
    internal static FileTransferRetentionResult RetainUnderLease(string path, FileTransferRow selected,
        string localDirectory, CancellationToken cancellation)
    {
        if (selected.Command == "getfile")
        {
            var result = DownloadRetention.Retain(path, selected.RequestSequence, localDirectory,
                selected.RequestOffset, cancellation);
            var m = result.Metadata;
            return new(result.Path, m.ArtifactId, m.RemotePath, m.DeclaredLength, m.RetainedLength,
                m.FrameComplete, m.Sha256, m.DeliveryOutcome);
        }
        if (selected.Command == "sendfile")
        {
            var result = UploadRetention.Retain(path, selected.RequestSequence, localDirectory,
                selected.RequestOffset, cancellation);
            var m = result.Metadata;
            return new(result.Path, m.ArtifactId, m.RemotePath, m.DeclaredLength, m.RetainedLength,
                m.PayloadComplete, m.Sha256, $"Terminal status: {m.TerminalStatus?.ToString() ?? "not observed"}; {m.Outcome}");
        }
        throw new InvalidDataException("Unsupported file transfer command.");
    }

    private static bool IsFileRequest(string verb, bool includeDeletes) =>
        verb is "getfile" or "sendfile" || (includeDeletes && verb is ("delete" or "rename"));

    private static string? ReadPath(string verb, string line)
    {
        // The proxy preview is bounded. Never parse a truncated request as exact.
        if (line.EndsWith('…')) return null;
        var request = XbdmArguments.SplitCommand(line);
        if (!request.Verb.Equals(verb, StringComparison.OrdinalIgnoreCase) ||
            !XbdmArguments.TryParse(request.Arguments, out var args) ||
            !args.TryGetValue("name", out var name) || string.IsNullOrWhiteSpace(name)) return null;
        if (verb == "delete" && args.Count == 2 && args.HasFlag("dir")) return name;
        if (verb == "sendfile" ? args.Count != 2 || !args.TryGetUInt32("length", out _) :
            verb == "rename" ? args.Count != 2 || !args.TryGetValue("newname", out var destination) || string.IsNullOrWhiteSpace(destination) : args.Count != 1)
            return null;
        return name;
    }

    private static string? ReadDestination(string verb, string line)
    {
        if (verb != "rename" || ReadPath(verb, line) is null) return null;
        var request = XbdmArguments.SplitCommand(line);
        return XbdmArguments.TryParse(request.Arguments, out var args) &&
            args.TryGetValue("newname", out var destination) ? destination : null;
    }

    /// <summary>Compare observed console paths within a single recording. Simulator aliases
    /// follow the original fictional roots; proxy paths are compared literally, case-insensitively.</summary>
    public static bool SamePath(string mode, string a, string b)
    {
        if (mode == "simulator" && SimulatorFileRules.TryNormalizePath(a, out var first) &&
            SimulatorFileRules.TryNormalizePath(b, out var second))
            return first.Equals(second, StringComparison.OrdinalIgnoreCase);
        return a.Equals(b, StringComparison.OrdinalIgnoreCase);
    }

    private static string Preview(string value) => value.Length <= 1024 ? value : value[..1023] + "…";
}
