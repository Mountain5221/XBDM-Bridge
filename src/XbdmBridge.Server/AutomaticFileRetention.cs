using XbdmBridge.Core;

namespace XbdmBridge.Server;

public sealed record AutomaticRetentionReport(int Saved, int AlreadyRetained, int NotCandidates, int Failed,
    bool Limited, bool Canceled, int? UnsupportedStreams, string? Notice)
{
    public string Describe() =>
        $"Saved files: {Saved} new, {AlreadyRetained} already saved, {NotCandidates} skipped, {Failed} failed." +
        (Limited ? " The limit was reached; some transfers were not checked." : "") +
        (Canceled ? " Stopped early; files saved so far are kept." : "") +
        (UnsupportedStreams is > 0 ? $" {UnsupportedStreams} connections could not be read; some transfers may be missing." : "") +
        (Notice is null ? "" : " " + Notice) +
        (Limited || Canceled || Failed > 0 ? " Open File requests in the recording to save the rest." : "");
}

/// <summary>Best-effort bounded offline pass over a stopped journal. Never runs on a socket thread.</summary>
public static class AutomaticFileRetention
{
    public const long MaxJournalBytes = 64L * 1024 * 1024;
    public const int MaxNewAttempts = 16;
    public static readonly TimeSpan TimeBudget = TimeSpan.FromSeconds(15);

    public static AutomaticRetentionReport Run(string path, string directory, CancellationToken cancellation = default)
    {
        int saved = 0, existing = 0, unsupported = 0, failed = 0;
        int? streams = null;
        bool limited = false;
        string? notice = null;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        budget.CancelAfter(TimeBudget);
        var token = budget.Token;
        AutomaticRetentionReport Result(bool canceled = false) =>
            new(saved, existing, unsupported, failed, limited, canceled, streams, notice);
        try
        {
            token.ThrowIfCancellationRequested();
            using var lease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (lease.Length > MaxJournalBytes)
            {
                limited = true;
                notice = "Journal exceeds the automatic 64 MiB scan limit.";
                return Result();
            }
            var page = FileTransferExplorer.Browse(path, cancellation: token);
            streams = page.UnsupportedStreams;
            if (!page.Journal.Finalized)
            {
                limited = true;
                notice = "Journal is not finalized; retain individual attempts after reviewing evidence.";
                return Result();
            }
            if (page.MatchingCount == 0) return Result();
            // Use the existing validated artifact catalog. A partial scan cannot safely
            // establish whether an occurrence is already retained.
            var catalog = RetainedFileCatalog.Browse(directory, token);
            if (catalog.Limited)
            {
                limited = true;
                notice = "Artifact catalog scan incomplete; automatic retention skipped.";
                return Result();
            }
            if (catalog.InvalidArtifacts != 0)
                notice = $"{catalog.InvalidArtifacts} invalid artifacts excluded; only validated occurrences are recognized.";
            var known = catalog.Rows.Where(row => row.Session == page.Journal.Session && row.Mode == page.Mode)
                .Select(row => (row.RequestSequence, row.RequestOffset, row.Direction)).ToHashSet();
            var candidates = new List<FileTransferRow>(MaxNewAttempts);
            void Consider(FileTransferRow row)
            {
                token.ThrowIfCancellationRequested();
                if (limited) return;
                if (!row.CanRetain) { unsupported++; return; }
                var key = (row.RequestSequence, row.RequestOffset, row.Command == "getfile" ? "Download" : "Upload");
                if (known.Contains(key)) { existing++; return; }
                if (candidates.Count == MaxNewAttempts) { limited = true; return; }
                known.Add(key);
                candidates.Add(row);
            }

            foreach (var row in page.Rows) Consider(row);
            if (!limited && page.MatchingCount > page.Rows.Count && page.Mode == "proxy")
            {
                // A browse page scans the entire journal. Stream the remaining rows
                // once instead of rescanning the journal for each UI page.
                long seen = 0;
                var report = ProxyDiscovery.ObserveFileTransfers(path, row =>
                {
                    if (++seen > page.Rows.Count && !limited) Consider(FileTransferExplorer.FromProxy(row));
                }, token);
                if (report.Journal != page.Journal || seen != page.MatchingCount)
                    throw new InvalidDataException("Recording changed during the file scan.");
            }
            else if (page.Mode == "simulator")
            {
                while (!limited && page.Skip + page.Rows.Count < page.MatchingCount)
                {
                    var next = FileTransferExplorer.Browse(path, page.Skip + page.Rows.Count, token);
                    if (next.Journal != page.Journal || next.MatchingCount != page.MatchingCount || next.Rows.Count == 0)
                        throw new InvalidDataException("Recording changed during the file scan.");
                    page = next;
                    foreach (var row in page.Rows) Consider(row);
                }
            }
            foreach (var row in candidates)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    FileTransferExplorer.RetainUnderLease(path, row, directory, token);
                    saved++;
                }
                catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
                {
                    failed++;
                    notice ??= ex.Message;
                }
            }
            return Result();
        }
        catch (OperationCanceledException) { return Result(true); }
        catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
        {
            failed++;
            notice = ex.Message;
            return Result();
        }
    }
}
