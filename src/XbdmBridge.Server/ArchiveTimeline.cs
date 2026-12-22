namespace XbdmBridge.Server;

public sealed record ArchiveTimelineItem(CaptureEntry Event, ResearchTransaction? Transaction = null)
{
    public EventNoteKey NoteKey => EventNoteKey.From(Event);
}

/// <summary>Read-only projections of the complete retained archive in capture order.</summary>
public sealed class ArchiveTimeline
{
    private readonly IReadOnlyList<ArchiveTimelineItem> _events;
    private readonly IReadOnlyList<ArchiveTimelineItem> _transactions;

    public ArchiveTimeline(ResearchSession session, CancellationToken cancellation = default)
    {
        var index = new TransactionIndex(SessionArchive.MaxEntries);
        index.Apply(session.Entries, cancellation);
        _events = Array.AsReadOnly(session.Entries.Select(entry => new ArchiveTimelineItem(entry)).ToArray());
        _transactions = Array.AsReadOnly(index.Snapshot()
            .Select(transaction => new ArchiveTimelineItem(transaction.RequestEvent, transaction)).ToArray());
    }

    public IReadOnlyList<ArchiveTimelineItem> Find(bool transactions, string search, string connection,
        IReadOnlyDictionary<EventNoteKey, string>? notes, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var source = transactions ? _transactions : _events;
        var query = search.Trim();
        var prefix = connection.Trim();
        if (query.Length == 0 && prefix.Length == 0) return source;

        var matches = new List<ArchiveTimelineItem>();
        foreach (var item in source)
        {
            cancellation.ThrowIfCancellationRequested();
            if (!CaptureSearch.Matches(item.Event, "", prefix)) continue;
            if ((item.Transaction is { } transaction
                    ? CaptureSearch.MatchesTransaction(transaction, query, "")
                    : CaptureSearch.Matches(item.Event, query, "")) ||
                (notes is { Count: > 0 } && notes.GetValueOrDefault(item.NoteKey)?.Contains(query, StringComparison.OrdinalIgnoreCase) == true))
                matches.Add(item);
        }
        return matches.AsReadOnly();
    }
}
