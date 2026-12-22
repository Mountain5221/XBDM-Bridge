namespace XbdmBridge.Server;

/// <summary>Structural capture summary, independent of protocol decoding and without retaining payloads.</summary>
public sealed record CaptureOverview(bool IsProxy, bool IsJournal, ProxyJournalSummary Journal,
    DateTimeOffset? FirstObserved, long MarkerCount)
{
    public string? PracticeName { get; init; }
    public bool PracticeVerified { get; init; }

    public static CaptureOverview Read(string path, CancellationToken cancellation = default)
    {
        var isJournal = Path.GetExtension(path).Equals(".jsonl", StringComparison.OrdinalIgnoreCase);
        var simulator = isJournal && ProxyJournalReader.IsSimulatorJournal(path, cancellation);
        DateTimeOffset? first = null;
        long markers = 0;
        string? practice = null;
        bool verified = false;
        void Observe(CaptureEntry entry)
        {
            first ??= entry.At;
            if (entry.Kind == "action") markers++;
            if (simulator && entry.Kind == PracticeEvidence.ProvenanceKind && PracticeEvidence.IsName(entry.Detail))
            { practice = entry.Detail; verified = false; }
            if (simulator && entry.Kind == PracticeEvidence.CompletionKind && practice is not null && entry.Detail == practice) verified = true;
        }

        var summary = simulator
            ? ProxyJournalReader.ReadSimulator(path, Observe, cancellation)
            : ProxyCaptureReader.Read(path, Observe, cancellation);
        return new(!simulator, isJournal, summary, first, markers) { PracticeName = practice, PracticeVerified = verified && summary.Finalized && summary.LostEvents == 0 && summary.StorageError is null };
    }

    public string Describe()
    {
        var mode = IsProxy ? "Proxy recording from a real console (may contain private data)" : "Older simulator recording (made-up data)";
        var health = !IsJournal ? "Portable archive" :
            !Journal.Finalized ? "Not stopped normally; gap count unknown" :
            Journal.LostEvents != 0 || Journal.StorageError is not null ? "Incomplete recording" :
            "Complete recording; no gaps";
        return (PracticeName is { } practice ? $"Practice recording · {practice}\n" +
            (PracticeVerified && Journal.Finalized && Journal.LostEvents == 0 && Journal.StorageError is null
                ? "Recorded exercise completion marker; fixed client checked replies.\n" : "Exercise incomplete or completion unverified.\n") +
            PracticeEvidence.Guidance(practice) + "\n\n" : "") + $"{mode} · {health}\n" +
            $"First recorded event: {FirstObserved?.ToString("u") ?? "unknown"} · {Journal.Events:N0} events · " +
            $"{Journal.RawBytes:N0} raw bytes · {MarkerCount:N0} action markers · " +
            $"Recorded gaps: {Journal.LostEvents?.ToString() ?? "unknown"}" +
            (Journal.StorageError is null ? "" : " · Storage error") +
            (Journal.TrailingPartialRecord ? " · Last record incomplete" : "") +
            "\nCounts come from the recording; they don't confirm the console changed.";
    }
}
