using XbdmBridge.Core;

namespace XbdmBridge.Server;

/// <summary>Derived view; the original capture is authoritative.</summary>
public sealed record ResearchTransaction(CaptureEntry RequestEvent, string Outcome = "request",
    string? Decision = null, string? Detail = null, TimeSpan? EndElapsed = null,
    long ResponseBytes = 0, string ResponseHex = "", bool LegacyAssociation = false)
{
    public ConnectionId Connection => RequestEvent.Connection;
    public RequestId Request => RequestEvent.Request!.Value;
    public string Command => RequestEvent.Detail ?? "";
    public TimeSpan? Duration => EndElapsed - RequestEvent.Elapsed;
}

/// <summary>Consumes ordered events and retains the latest bounded set of requests.</summary>
public sealed class TransactionIndex
{
    public const int PreviewBytes = 1024;
    private readonly int _limit;
    private readonly Queue<(ConnectionId, RequestId)> _order = new();
    private readonly Dictionary<(ConnectionId, RequestId), ResearchTransaction> _rows = new();
    private readonly Dictionary<ConnectionId, RequestId> _active = new();
    private long _lastSequence = -1;

    public TransactionIndex(int limit = 500)
    {
        if (limit is < 1 or > 65536) throw new ArgumentOutOfRangeException(nameof(limit));
        _limit = limit;
    }

    public ResearchTransaction[] Snapshot() => _order.Select(key => _rows[key]).ToArray();

    public bool Apply(IEnumerable<CaptureEntry> entries, CancellationToken cancellation = default) =>
        Apply(entries, null, cancellation);

    internal bool Apply(IEnumerable<CaptureEntry> entries, Action<ResearchTransaction, CaptureEntry>? observeResponse,
        CancellationToken cancellation, Action<ResearchTransaction>? observeRequest = null,
        Action<ResearchTransaction, CaptureEntry>? observeTerminal = null)
    {
        bool changed = false;
        foreach (var entry in entries)
        {
            cancellation.ThrowIfCancellationRequested();
            if (entry.Sequence <= _lastSequence)
                throw new ArgumentException("Events must be in increasing sequence order.");
            _lastSequence = entry.Sequence;
            if (entry.Kind == "request" && entry.Request is { } request && entry.Connection.Value != Guid.Empty)
            {
                var key = (entry.Connection, request);
                if (_rows.ContainsKey(key)) continue;
                if (_order.Count == _limit)
                {
                    var evicted = _order.Dequeue();
                    _rows.Remove(evicted);
                    if (_active.TryGetValue(evicted.Item1, out var prior) && prior == evicted.Item2)
                        _active.Remove(evicted.Item1);
                }
                _order.Enqueue(key);
                var created = new ResearchTransaction(entry);
                _rows.Add(key, created);
                observeRequest?.Invoke(created);
                _active[entry.Connection] = request;
                changed = true;
                continue;
            }
            if (entry.Kind == "closed")
            {
                if (_active.Remove(entry.Connection, out var active) &&
                    _rows.TryGetValue((entry.Connection, active), out var open))
                {
                    _rows[(entry.Connection, active)] = open with
                    { Outcome = "closed-without-outcome", Detail = "No terminal request event retained." };
                    changed = true;
                }
                continue;
            }
            if (!_active.TryGetValue(entry.Connection, out var current)) continue;
            if (entry.Request is { } tagged && tagged != current) continue;
            var currentKey = (entry.Connection, current);
            if (!_rows.TryGetValue(currentKey, out var row)) continue;
            // Old untagged archives are associated only during a recorded, serialized send interval.
            if (entry.Kind == "raw" && entry.Traffic is
                { Direction: TrafficDirection.SimulatorToClient } traffic &&
                entry.Hex is { } hex && row.Outcome == "decision")
            {
                observeResponse?.Invoke(row, entry);
                int remaining = PreviewBytes * 2 - row.ResponseHex.Length;
                _rows[currentKey] = row with
                {
                    ResponseBytes = row.ResponseBytes + traffic.Length,
                    ResponseHex = row.ResponseHex + hex[..Math.Min(remaining, hex.Length)],
                    LegacyAssociation = row.LegacyAssociation || entry.Request is null
                };
                changed = true;
                continue;
            }
            if (entry.Request != current) continue;
            switch (entry.Kind)
            {
                case "pending":
                    _rows[currentKey] = row with { Outcome = "pending", Detail = entry.Detail };
                    changed = true;
                    break;
                case "decision":
                    _rows[currentKey] = row with { Outcome = "decision", Decision = entry.Detail, Detail = null };
                    changed = true;
                    break;
                case "request-sent":
                case "request-failed":
                case "request-timeout":
                case "request-canceled":
                case "request-disconnected":
                case "request-unmatched":
                    _rows[currentKey] = row with
                    { Outcome = entry.Kind, Detail = entry.Detail, EndElapsed = entry.Elapsed };
                    _active.Remove(entry.Connection);
                    observeTerminal?.Invoke(_rows[currentKey], entry);
                    changed = true;
                    break;
            }
        }
        return changed;
    }
}
