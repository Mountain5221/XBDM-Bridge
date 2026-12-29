using System.Diagnostics;
using XbdmBridge.Core;

namespace XbdmBridge.Server;

public sealed record CaptureEntry(long Sequence, DateTimeOffset At, TimeSpan Elapsed,
    ConnectionId Connection, string Kind, TrafficMetadata? Traffic, string? Hex,
    RequestId? Request, string? Detail, ActionMarkerId? Action);

public readonly record struct CaptureBatch(CaptureEntry[] Entries, int RetainedCount, long LostEvents);
public readonly record struct CaptureUsage(int Events, int EventLimit, int RawBytes, int RawLimit,
    long LostEvents, string? JournalPath, long JournalBytes, string? StorageError)
{
    public bool Finalized { get; init; }
}

public sealed class ResearchCapture
{
    private readonly object _gate = new();
    private readonly List<CaptureEntry> _events = new();
    private readonly Queue<CaptureEntry> _recent = new();
    private const int RecentLimit = 512;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private int _byteLimit, _eventLimit;
    private ProxyCaptureJournal? _journal;
    private int _bytes, _count;
    private long _lost;
    private ActionMarkerId? _action;
    private string? _storageError;
    private bool _completed;

    internal ResearchCapture(TransportLimits limits, string? journalDirectory = null, bool simulator = false)
    {
        _byteLimit = limits.CaptureBytes;
        _eventLimit = limits.CaptureEvents;
        if (journalDirectory is not null) OpenJournal(journalDirectory, simulator);
    }

    private void OpenJournal(string directory, bool simulator)
    {
        _journal = new ProxyCaptureJournal(directory, Session, simulator);
        _byteLimit = ProxyCaptureJournal.RawLimit;
        _eventLimit = ProxyCaptureJournal.EventLimit;
    }

    internal bool StartProxySession(string? directory)
    {
        lock (_gate)
        {
            if (_journal is not null || _count != 0 || _lost != 0) return false;
            if (directory is not null) OpenJournal(directory, simulator: false);
            return Event(default, "proxy-session", detail:
                "Observation-only relay; raw events are source-received bytes. Forward events record actual socket sends. Private real-console data.");
        }
    }

    internal ResearchCapture(TransportLimits limits, ProxyCaptureJournal journal, SessionId session)
    {
        // Fault-test seam; production constructs journal and session together.
        Session = session;
        _journal = journal;
        _byteLimit = limits.CaptureBytes;
        _eventLimit = limits.CaptureEvents;
    }

    public SessionId Session { get; } = SessionId.New();
    public long LostEvents { get { lock (_gate) return _lost; } }
    public CaptureUsage Usage
    {
        get
        {
            lock (_gate) return new(_count, _eventLimit, _bytes, _byteLimit, _lost,
                _journal?.Path, _journal?.BytesWritten ?? 0, _storageError)
                { Finalized = _journal?.Finalized == true };
        }
    }

    public CaptureEntry[] Snapshot()
    {
        lock (_gate) return SnapshotEntries();
    }

    public ResearchSession SnapshotSession()
    {
        lock (_gate) return new(Session, SnapshotEntries(), _lost);
    }

    private CaptureEntry[] SnapshotEntries()
    {
        if (_journal is null) return _events.ToArray();
        if (_count > SessionArchive.MaxEntries || _bytes > SessionArchive.MaxRawBytes ||
            _journal.BytesWritten > SessionArchive.MaxFileBytes - 1024)
            throw new InvalidDataException("Large capture is already saved locally as JSONL: " + _journal.Path);
        return _journal.ReadSmallPrefix(_count);
    }

    /// <summary>Returns the newest bounded set of entries at or after a retained index.</summary>
    public CaptureBatch ReadRecent(int nextIndex, int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(nextIndex);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        lock (_gate)
        {
            var end = _count;
            var start = Math.Max(nextIndex, end - maximum);
            if (start >= end) return new([], end, _lost);
            if (_journal is not null)
            {
                start = Math.Max(start, end - _recent.Count);
                return new(_recent.Skip(start - (end - _recent.Count)).ToArray(), end, _lost);
            }
            var entries = new CaptureEntry[end - start];
            _events.CopyTo(start, entries, 0, entries.Length);
            return new(entries, end, _lost);
        }
    }

    /// <summary>Sequential simulator projection; proxy journals have only a bounded live tail.</summary>
    public CaptureBatch ReadNext(int nextIndex, int maximum)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(nextIndex);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximum);
        lock (_gate)
        {
            var end = _count;
            if (nextIndex >= end) return new([], end, _lost);
            if (_journal is not null)
            {
                int first = end - _recent.Count;
                if (nextIndex < first)
                    throw new InvalidOperationException("Historical entries are in the disk journal.");
                return new(_recent.Skip(nextIndex - first).Take(maximum).ToArray(), end, _lost);
            }
            var entries = new CaptureEntry[Math.Min(maximum, end - nextIndex)];
            _events.CopyTo(nextIndex, entries, 0, entries.Length);
            return new(entries, end, _lost);
        }
    }

    private bool Append(CaptureEntry entry)
    {
        if (_completed || _storageError is not null || _count >= _eventLimit)
        { _lost++; return false; }
        if (_journal is not null)
        {
            try { _journal.Append(entry); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                _storageError = ex.Message;
                _lost++;
                return false;
            }
            _recent.Enqueue(entry);
            if (_recent.Count > RecentLimit) _recent.Dequeue();
        }
        else _events.Add(entry);
        _count++;
        return true;
    }

    internal bool Raw(ConnectionId connection, TrafficDirection direction, long offset, ReadOnlySpan<byte> bytes,
        RequestId? request = null, string? detail = null)
    {
        lock (_gate)
        {
            var retainedLength = Math.Min(bytes.Length, _byteLimit - _bytes);
            if (_count >= _eventLimit || retainedLength == 0 || _storageError is not null || _completed)
            { _lost++; return false; }
            var complete = retainedLength == bytes.Length;
            if (!complete) _lost++;
            var seq = (long)_count;
            var now = DateTimeOffset.UtcNow;
            var elapsed = _clock.Elapsed;
            var metadata = new TrafficMetadata(Session, connection, direction, seq, elapsed, now, offset, retainedLength);
            if (!Append(new(seq, now, elapsed, connection, "raw", metadata,
                Convert.ToHexString(bytes[..retainedLength]), request, detail, _action))) return false;
            _bytes += retainedLength;
            return complete;
        }
    }

    internal bool Event(ConnectionId connection, string kind, RequestId? request = null, string? detail = null)
    {
        lock (_gate)
            return Append(new(_count, DateTimeOffset.UtcNow, _clock.Elapsed,
                connection, kind, null, null, request, detail, _action));
    }

    public bool Mark(string note) => Mark(note, out _);

    public bool Mark(string note, out long sequence)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(note);
        if (note.Length > 1024) throw new ArgumentOutOfRangeException(nameof(note));
        lock (_gate)
        {
            var prior = _action;
            _action = ActionMarkerId.New();
            sequence = _count;
            if (Event(default, "action", detail: note)) return true;
            sequence = -1;
            _action = prior;
            return false;
        }
    }

    internal void CompleteJournal()
    {
        lock (_gate)
        {
            if (_journal is null || _completed) return;
            _completed = true;
            try { _journal.Complete(_count, _bytes, _lost, _storageError); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                _storageError ??= ex.Message;
                _lost++;
            }
        }
    }
}
