using System.Text;
using XbdmBridge.Core;

namespace XbdmBridge.Server;

public sealed record RecordedCommand(long Sequence, long? Offset, string Command, int? InitialStatus,
    string Outcome, string Provenance)
{
    public string? ExtensionDiagnostic { get; init; }
}

public sealed record RecordedCommandWindow(string Mode, long ObservedRequests,
    IReadOnlyList<RecordedCommand> Rows, bool Finalized, long? LostEvents, bool StorageFault,
    bool TrailingPartial, int? UnsupportedStreams, long? UnconfirmedForwardBytes)
{
    public bool Limited => ObservedRequests > Rows.Count;
}

/// <summary>Offline, argument-free diagnostic projection. Never invokes a policy or contacts a listener.
/// Keeps the most recent bounded window in request order, not proxy decoder completion order.</summary>
public static class RecordedCommandComparison
{
    public const int MaxRows = 512;

    public static RecordedCommandWindow Read(string path, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        using var lease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (ProxyJournalReader.IsSimulatorJournal(path, cancellation))
        {
            var index = new TransactionIndex(MaxRows);
            long total = 0;
            var journal = ProxyJournalReader.ReadSimulator(path, entry =>
            {
                if (entry.Kind == "request" && entry.Request is not null && entry.Connection.Value != Guid.Empty)
                    total++;
                index.Apply([entry], cancellation);
            }, cancellation);
            var rows = index.Snapshot().Select(row => new RecordedCommand(row.RequestEvent.Sequence,
                null, ReviewedVerb(row.Command), InitialStatus(row), SafeOutcome(row.Outcome),
                Classify(row.Decision))
                { ExtensionDiagnostic = SimulatorExtensionDiagnostic(row) }).ToArray();
            return new("simulator", total, Array.AsReadOnly(rows), journal.Finalized, journal.LostEvents,
                journal.StorageError is not null, journal.TrailingPartialRecord, null, null);
        }

        long observed = 0;
        var retained = new PriorityQueue<RecordedCommand, (long Sequence, long Offset)>();
        var report = ProxyDiscovery.ObserveTransactions(path, row =>
        {
            observed++;
            var item = new RecordedCommand(row.RequestSequence, row.RequestOffset,
                // The proxy decoder updates Status when an upload's terminal reply arrives.
                ReviewedVerb(row.Command), row.Upload is not null ? 204 : row.Status, row.Outcome switch
                {
                    "Framed response" => "framed response",
                    "Error response" => "error response",
                    _ => "unresolved or incomplete"
                }, "proxy received")
            {
                ExtensionDiagnostic = row.Outcome is "Framed response" or "Error response" &&
                    row.ResponsePreview.Length < 1024 && !row.ResponsePreview.Contains('\n')
                    ? ExtensionErrorDiagnostics.Classify(ReviewedVerb(row.Command), row.Status, row.ResponsePreview)
                    : null
            };
            retained.Enqueue(item, (row.RequestSequence, row.RequestOffset));
            if (retained.Count > MaxRows) retained.Dequeue();
        }, cancellation);
        var result = retained.UnorderedItems.Select(item => item.Element)
            .OrderBy(row => row.Sequence).ThenBy(row => row.Offset).ToArray();
        var j = report.Journal;
        return new("proxy", observed, Array.AsReadOnly(result), j.Finalized, j.LostEvents,
            j.StorageError is not null, j.TrailingPartialRecord, report.UnsupportedStreams,
            report.UnconfirmedForwardBytes);
    }

    public static void WriteReport(RecordedCommandWindow left, RecordedCommandWindow right, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        ArgumentNullException.ThrowIfNull(output);
        output.WriteLine("Offline recorded-command comparison (arguments and payloads omitted).");
        Describe("Left", left);
        Describe("Right", right);
        output.WriteLine("Rows are independent request-order windows. Equal ordinal positions do not establish corresponding operations.");
        output.WriteLine("Initial status is not terminal upload status or proof of state change. Proxy received is not proof of forwarding or peer receipt.");
        output.WriteLine("Unknown verbs are grouped as unreviewed; equal names do not establish equal arguments or behavior.");
        if (left.Limited || right.Limited)
            output.WriteLine("At least one window is truncated; ordinal comparisons are not meaningful across omitted prefixes.");

        var names = left.Rows.Select(row => row.Command).Union(right.Rows.Select(row => row.Command))
            .Order(StringComparer.Ordinal);
        output.WriteLine("Command counts within retained windows:");
        foreach (string name in names)
            output.WriteLine($"{name}: left {left.Rows.Count(row => row.Command == name)} | right {right.Rows.Count(row => row.Command == name)}");

        if (!left.Limited && !right.Limited)
        {
            int common = Math.Min(left.Rows.Count, right.Rows.Count);
            int first = 0;
            while (first < common && left.Rows[first].Command == right.Rows[first].Command &&
                   left.Rows[first].InitialStatus == right.Rows[first].InitialStatus) first++;
            output.WriteLine(first == common && left.Rows.Count == right.Rows.Count
                ? "No ordinal command/initial-status differences in the decoded rows."
                : $"First ordinal command/initial-status difference: position {first + 1} (not a causal finding).");
        }

        // Separate sequences rather than implying one-to-one alignment.
        WriteRows("Left", left);
        WriteRows("Right", right);

        void Describe(string label, RecordedCommandWindow window) =>
            output.WriteLine($"{label}: {window.Mode}; {window.Rows.Count}/{window.ObservedRequests} decoded/recorded requests shown; " +
                $"finalized={window.Finalized}; lost={window.LostEvents?.ToString() ?? "unknown"}; storage fault={window.StorageFault}; " +
                $"trailing partial={window.TrailingPartial}; unsupported streams={window.UnsupportedStreams?.ToString() ?? "n/a"}; " +
                $"unconfirmed forward bytes={window.UnconfirmedForwardBytes?.ToString() ?? "n/a"}.");
        void WriteRows(string label, RecordedCommandWindow window)
        {
            output.WriteLine($"{label} request sequence:");
            foreach (var row in window.Rows)
            {
                output.WriteLine($"#{row.Sequence}{(row.Offset is long offset ? $"@{offset}" : "")} {row.Command} | " +
                    $"{row.InitialStatus?.ToString() ?? "unknown"} | {row.Outcome} | {row.Provenance}");
                if (row.ExtensionDiagnostic is { } diagnostic)
                    output.WriteLine("  Observed extension error text: " + diagnostic + " (not proof of the underlying operation).");
                // Reviewed SDK error definition and observed SETMEM status correlation.
                // This explains the observed error, not the client's internal control flow.
                if (row.Command == "setmem" && row.InitialStatus == 404)
                {
                    output.WriteLine("  SETMEM 404 corresponds to XBDM_MEMUNMAPPED (HRESULT 0x82DA0004).");
                    if (window.Mode == "simulator" && row.Provenance == "synthetic core")
                        output.WriteLine("  Built-in virtual writes reject out-of-range spans or exhausted page quota; this status alone does not identify which limit was hit.");
                }
            }
        }
    }

    private static string ReviewedVerb(string line)
    {
        var verb = XbdmArguments.SplitCommand(line).Verb;
        return CommandReference.Find(verb)?.Verb ?? "(unreviewed)";
    }

    private static string? SimulatorExtensionDiagnostic(ResearchTransaction row)
    {
        if (row.Outcome != "request-sent" || row.LegacyAssociation ||
            ReviewedVerb(row.Command) != "consolefeatures" || row.ResponseHex.Length < 8 ||
            row.ResponseBytes > TransactionIndex.PreviewBytes)
            return null;
        var bytes = Convert.FromHexString(row.ResponseHex);
        if (!bytes.AsSpan().EndsWith("\r\n"u8) || bytes.AsSpan(0, bytes.Length - 2).Contains((byte)'\n'))
            return null;
        return ExtensionErrorDiagnostics.Classify("consolefeatures", InitialStatus(row),
            Encoding.ASCII.GetString(bytes, 0, bytes.Length - 2));
    }

    private static int? InitialStatus(ResearchTransaction row)
    {
        // Do not elevate an old untagged association to a recorded response.
        if (row.LegacyAssociation || row.ResponseHex.Length < 8) return null;
        var prefix = Convert.FromHexString(row.ResponseHex.AsSpan(0, 8));
        if (prefix[0] is < (byte)'0' or > (byte)'9' ||
            prefix[1] is < (byte)'0' or > (byte)'9' ||
            prefix[2] is < (byte)'0' or > (byte)'9' || prefix[3] != (byte)'-') return null;
        return (prefix[0] - '0') * 100 + (prefix[1] - '0') * 10 + prefix[2] - '0';
    }

    private static string SafeOutcome(string outcome) => outcome switch
    {
        "request-sent" or "request-failed" or "request-timeout" or "request-canceled" or
        "request-disconnected" or "request-unmatched" or "closed-without-outcome" or "pending" or "decision" => outcome,
        _ => "no recorded terminal outcome"
    };

    private static string Classify(string? source)
    {
        if (source is null) return "no recorded decision";
        if (source.StartsWith("core XBDM", StringComparison.Ordinal)) return "synthetic core";
        if (source.StartsWith("manual ", StringComparison.Ordinal)) return "manual reply";
        if (source.StartsWith("synthetic fixture", StringComparison.Ordinal) ||
            source == "automatic policy; synthetic fixture") return "synthetic fixture";
        return "other recorded decision";
    }
}
