using XbdmBridge.Core;

namespace XbdmBridge.Server;

public sealed record ActivityCommand(string Command, string Meaning, long Requests, long FirstSequence);

public sealed record ActivityInterval(string Name, long FirstSequence, long LastSequence, bool Finished,
    long Events, long RequestEvents, long SentEvents, long OtherTerminalEvents,
    long RawChunks, long RawBytes, IReadOnlyList<ActivityCommand> Commands)
{
    public ProxyActivityCounts? Decoded { get; init; }
    public SimulatorOutcomeCounts? SimulatorOutcomes { get; init; }

    public string Label => $"{Name} (#{FirstSequence}–{LastSequence}{(Finished ? "" : "; unfinished")})";

    public string Describe(bool proxy)
    {
        var lines = new List<string>
        {
            $"Source events #{FirstSequence}–{LastSequence}",
            $"{Events:N0} events within interval; {RawChunks:N0} raw chunks / {RawBytes:N0} bytes.",
            proxy ? "Proxy: raw chunks are not commands. Decoded requests are listed separately below when available."
                : $"{RequestEvents:N0} recorded requests; {SentEvents:N0} recorded send outcomes; {OtherTerminalEvents:N0} other terminal outcomes.",
            "Raw outcome-event totals count where recorded. Correlated results follow the request start. A send does not prove receipt or state change.",
            "Startup, polling and unrelated traffic may overlap the action. Timing alone does not prove causality."
        };
        if (!Finished) lines.Add("No matching finish marker retained. This interval is unfinished.");
        if (proxy && Decoded is { } decoded)
        {
            lines.Add("");
            lines.AddRange(decoded.Describe());
        }
        else if (!proxy)
        {
            lines.Add("");
            if (SimulatorOutcomes is { } outcomes)
            {
                lines.AddRange(outcomes.Describe());
                lines.Add("");
            }
            lines.Add("Requested operations (not confirmed effects):");
            foreach (var command in Commands)
                lines.Add($"{command.Requests:N0} × {command.Meaning} [{command.Command}] · first request #{command.FirstSequence}");
            if (Commands.Count == 0) lines.Add("No logical request records in this interval.");
        }
        return string.Join(Environment.NewLine, lines);
    }
}

public sealed record GuidedActivityReport(bool IsProxy, ActivityInterval Whole,
    IReadOnlyList<ActivityInterval> Investigations, bool Truncated, long? RecordedGaps, bool Finalized,
    bool StorageFault, bool TrailingPartial)
{
    public SessionId Session { get; init; }
    public int? UnsupportedStreams { get; init; }
    public long? UnconfirmedForwardBytes { get; init; }
    public string? ProxyAnalysisNotice { get; init; }
    public string? SimulatorAnalysisNotice { get; init; }
    public bool IsPractice { get; init; }
    public string? PracticeName { get; init; }
}

/// <summary>Bounded read-only projection over existing raw events. Markers remain ordinary capture events.</summary>
public static class GuidedActivity
{
    public const int MaxInvestigations = 200;
    public const int MaxNameLength = 128;
    private const string StartPrefix = "UX01 START ";
    private const string EndPrefix = "UX01 END ";

    public static string StartMarker(Guid id, string name)
    {
        name = name.Trim();
        if (id == Guid.Empty || name.Length is < 1 or > MaxNameLength || name.Any(char.IsControl))
            throw new ArgumentException("Enter an investigation name (1–128 printable characters).");
        return StartPrefix + id.ToString("N") + " " + name;
    }

    public static string EndMarker(Guid id) => EndPrefix + id.ToString("N");

    // Scope selection needs the same numbering as activity, without decoding its command summaries.
    internal static (ActivityInterval Scope, ProxyJournalSummary Journal) SelectProxyScope(
        string path, int number, CancellationToken cancellation)
    {
        var collector = new Collector();
        var journal = ProxyCaptureReader.Read(path, collector.Observe, cancellation);
        var report = collector.Finish(true, journal.LostEvents, journal.Finalized,
            journal.StorageError is not null, journal.TrailingPartialRecord);
        if (number < 1 || number > report.Investigations.Count)
            throw new ArgumentException("Unknown investigation number. Use activity to list investigations.");
        return (report.Investigations[number - 1], journal);
    }

    public static GuidedActivityReport Read(string path, CancellationToken cancellation = default)
    {
        var collector = new Collector();
        if (Path.GetExtension(path).Equals(".jsonl", StringComparison.OrdinalIgnoreCase))
        {
            var simulator = ProxyJournalReader.IsSimulatorJournal(path, cancellation);
            var journal = simulator
                ? ProxyJournalReader.ReadSimulator(path, collector.Observe, cancellation)
                : ProxyJournalReader.Read(path, collector.Observe, cancellation);
            var report = collector.Finish(!simulator, journal.LostEvents, journal.Finalized,
                journal.StorageError is not null, journal.TrailingPartialRecord) with { Session = journal.Session };
            return simulator ? CorrelateSimulator(report, observe =>
            {
                if (ProxyJournalReader.ReadSimulator(path, observe, cancellation) != journal)
                    throw new InvalidDataException("Recording metadata changed; reopen it.");
            }, cancellation) : DecodeProxy(report, observe =>
            {
                var decoded = ProxyDiscovery.ObserveTransactions(path, observe, cancellation);
                if (decoded.Journal != journal)
                    throw new InvalidDataException("Recording metadata changed; reopen it.");
                return decoded;
            }, cancellation);
        }
        if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select a JSON or JSONL recording.");
        return FromArchive(SessionArchive.Load(path, cancellation), cancellation);
    }

    public static GuidedActivityReport FromArchive(ResearchSession archive, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(archive);
        cancellation.ThrowIfCancellationRequested();
        var collector = new Collector();
        foreach (var entry in archive.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            collector.Observe(entry);
        }
        var report = collector.Finish(archive.Entries.Any(entry => entry.Kind == "proxy-session"),
            archive.LostEvents, false, false, false) with
        {
            Session = archive.Id,
            IsPractice = archive.Entries.Count > 0 && archive.Entries[0].Detail == PracticeEvidence.ScriptedProvenance
        };
        return report.IsProxy ? DecodeProxy(report,
            observe => ProxyDiscovery.ObserveTransactions(archive, observe, cancellation), cancellation) :
            CorrelateSimulator(report, observe =>
            {
                foreach (var entry in archive.Entries)
                {
                    cancellation.ThrowIfCancellationRequested();
                    observe(entry);
                }
            }, cancellation);
    }

    private static GuidedActivityReport CorrelateSimulator(GuidedActivityReport report,
        Action<Action<CaptureEntry>> read, CancellationToken cancellation)
    {
        var whole = new SimulatorOutcomeAccumulator(report.Whole);
        var intervals = report.Investigations.Select(scope => new SimulatorOutcomeAccumulator(scope)).ToArray();
        var index = new TransactionIndex(512);
        var batch = new CaptureEntry[1];
        void Terminal(ResearchTransaction row, CaptureEntry terminal)
        {
            whole.Observe(row, terminal);
            int low = 0, high = intervals.Length - 1;
            while (low <= high)
            {
                int mid = low + (high - low) / 2;
                var scope = intervals[mid].Scope;
                if (row.RequestEvent.Sequence < scope.FirstSequence) high = mid - 1;
                else if (row.RequestEvent.Sequence > scope.LastSequence) low = mid + 1;
                else { intervals[mid].Observe(row, terminal); break; }
            }
        }
        try
        {
            read(entry =>
            {
                batch[0] = entry;
                index.Apply(batch, null, cancellation, observeTerminal: Terminal);
            });
            return report with
            {
                Whole = whole.Snapshot(),
                Investigations = Array.AsReadOnly(intervals.Select(interval => interval.Snapshot()).ToArray())
            };
        }
        catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
        {
            return report with { SimulatorAnalysisNotice = "Request correlation unavailable: " + ex.Message +
                " Original event counts remain available." };
        }
    }

    private static GuidedActivityReport DecodeProxy(GuidedActivityReport report,
        Func<Action<ProxyTransactionRow>, ProxyDiscoveryReport> read, CancellationToken cancellation)
    {
        var whole = new ProxyActivityAccumulator(report.Whole);
        var intervals = report.Investigations.Select(scope => new ProxyActivityAccumulator(scope)).ToArray();
        try
        {
            var decoded = read(row =>
            {
                cancellation.ThrowIfCancellationRequested();
                whole.Observe(row);
                // Scopes are nonoverlapping and sorted by start sequence. Decoder rows
                // may arrive in completion order rather than request order.
                int low = 0, high = intervals.Length - 1;
                while (low <= high)
                {
                    int mid = low + (high - low) / 2;
                    var scope = intervals[mid].Scope;
                    if (row.RequestSequence < scope.FirstSequence) high = mid - 1;
                    else if (row.RequestSequence > scope.LastSequence) low = mid + 1;
                    else { intervals[mid].Observe(row); break; }
                }
            });
            return report with
            {
                Whole = whole.Snapshot(),
                Investigations = Array.AsReadOnly(intervals.Select(interval => interval.Snapshot()).ToArray()),
                UnsupportedStreams = decoded.UnsupportedStreams,
                UnconfirmedForwardBytes = decoded.UnconfirmedForwardBytes,
                ProxyAnalysisNotice = $"{decoded.UnsupportedStreams:N0} unsupported streams; " +
                    $"{decoded.UnconfirmedForwardBytes:N0} received bytes without recorded forwarding. " +
                    "Decoded results cover retained recognizable requests only."
            };
        }
        catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
        {
            // Never present a partial decoding as a completed summary.
            return report with { ProxyAnalysisNotice = "Command decoding unavailable: " + ex.Message +
                " Structural activity and source evidence remain available." };
        }
    }

    private sealed class Counts
    {
        private readonly string _name;
        private readonly long _first;
        public long Last;

        public Counts(string name, long first)
        {
            _name = name;
            _first = first;
            Last = first;
        }
        private long _events, _requests, _sent, _otherTerminal, _chunks, _bytes;
        private readonly Dictionary<string, ActivityCommand> _commands = new(StringComparer.Ordinal);

        public void Observe(CaptureEntry entry)
        {
            Last = entry.Sequence;
            _events++;
            if (entry.Traffic is { } traffic) { _chunks++; _bytes += traffic.Length; }
            if (entry.Kind == "request")
            {
                _requests++;
                var info = CommandReference.Find(entry.Detail);
                var key = info?.Key ?? "(unknown)";
                if (_commands.TryGetValue(key, out var prior))
                    _commands[key] = prior with { Requests = prior.Requests + 1 };
                else
                    _commands.Add(key, new(key, info?.Meaning ?? "Unrecognized request", 1, entry.Sequence));
            }
            if (entry.Kind == "request-sent") _sent++;
            if (entry.Kind is "request-failed" or "request-timeout" or "request-canceled" or
                "request-disconnected" or "request-unmatched") _otherTerminal++;
        }

        public ActivityInterval Snapshot(bool finished) => new(_name, _first, Last, finished,
            _events, _requests, _sent, _otherTerminal, _chunks, _bytes,
            _commands.Values.OrderByDescending(command => command.Requests)
                .ThenBy(command => command.Command, StringComparer.Ordinal).ToArray());
    }

    private sealed class Collector
    {
        private readonly Counts _whole = new("Whole recording", 0);
        private readonly List<ActivityInterval> _intervals = [];
        private Counts? _active;
        private Guid _id;
        private (Counts Scope, bool Finished)? _latestOutsideLimit;
        private string? _practiceName;

        public void Observe(CaptureEntry entry)
        {
            _whole.Observe(entry);
            if (entry.Kind == PracticeEvidence.ProvenanceKind && PracticeEvidence.IsName(entry.Detail)) _practiceName = entry.Detail;
            if (entry.Kind == "action" && entry.Detail is { } detail)
            {
                if (TryStart(detail, out var id, out var name))
                {
                    Close(false);
                    _id = id;
                    _active = new Counts(name, entry.Sequence);
                    _active.Observe(entry);
                    return;
                }
                if (_active is not null && detail == EndMarker(_id))
                {
                    _active.Observe(entry);
                    Close(true);
                    return;
                }
            }
            _active?.Observe(entry);
        }

        private static bool TryStart(string detail, out Guid id, out string name)
        {
            id = default;
            name = "";
            if (!detail.StartsWith(StartPrefix, StringComparison.Ordinal) ||
                detail.Length < StartPrefix.Length + 34 || detail[StartPrefix.Length + 32] != ' ' ||
                !Guid.TryParseExact(detail.AsSpan(StartPrefix.Length, 32), "N", out id) || id == Guid.Empty)
                return false;
            name = detail[(StartPrefix.Length + 33)..];
            return name.Length is >= 1 and <= MaxNameLength && !name.Any(char.IsControl) &&
                !string.IsNullOrWhiteSpace(name);
        }

        private void Close(bool finished)
        {
            if (_active is { } scope)
            {
                if (_intervals.Count < MaxInvestigations) _intervals.Add(scope.Snapshot(finished));
                else _latestOutsideLimit = (scope, finished);
            }
            _active = null;
        }

        public GuidedActivityReport Finish(bool proxy, long? gaps, bool finalized, bool fault, bool partial)
        {
            Close(false);
            if (_latestOutsideLimit is { } latest)
                _intervals[^1] = latest.Scope.Snapshot(latest.Finished);
            // Whole recording is a scope, not a named investigation; finalization is separate.
            return new(proxy, _whole.Snapshot(true), _intervals.AsReadOnly(), _latestOutsideLimit is not null,
                gaps, finalized, fault, partial) { PracticeName = proxy ? null : _practiceName };
        }
    }
}
