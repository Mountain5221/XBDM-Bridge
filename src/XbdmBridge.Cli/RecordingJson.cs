using System.Text.Json;
using XbdmBridge.Core;
using XbdmBridge.Server;

namespace XbdmBridge.Cli;

/// <summary>Explicit, versioned projections for offline discovery and raw evidence.</summary>
internal static class RecordingJson
{
    private static void Write(CliContext c, object result)
    {
        c.Cancellation.ThrowIfCancellationRequested();
        c.Output.WriteLine(JsonSerializer.Serialize(result));
    }

    public static void Recordings(CliContext c, CaptureCatalogEntry[] rows, bool truncated) =>
        Write(c, new
        {
            schema = "xbdmbridge.recordings.v1", root = c.Paths.Root, storageNotice = c.StorageNotice(),
            truncated, limitPerDirectory = CaptureCatalog.LimitPerDirectory,
            rows = rows.Select(row => new
            {
                path = row.FullPath, name = row.DisplayName, sourceHint = row.SourceHint,
                format = row.FormatLabel, listedUtc = row.ListedUtc, modifiedUtc = row.ModifiedUtc,
                filenameStartUtc = row.FilenameStartUtc
            })
        });

    public static void Activity(CliContext c, GuidedActivityReport report, ActivityInterval[] scopes, int selected)
    {
        var warnings = JournalWarnings(report.Finalized, report.RecordedGaps, report.StorageFault, report.TrailingPartial);
        if (report.Truncated) warnings.Add("investigations_truncated");
        if (report.Investigations.Any(scope => !scope.Finished)) warnings.Add("unfinished_investigation");
        if (report.UnsupportedStreams > 0) warnings.Add("decoder_stopped");
        if (report.UnconfirmedForwardBytes > 0) warnings.Add("unconfirmed_forwarding");
        if (report.Whole.Decoded?.Unresolved > 0) warnings.Add("unresolved_requests");
        if (report.IsProxy && report.Whole.Decoded is null) warnings.Add("decoding_unavailable");
        if (report.SimulatorAnalysisNotice is not null) warnings.Add("correlation_unavailable");
        if (report.Whole.SimulatorOutcomes?.WithoutCorrelatedTerminal > 0) warnings.Add("uncorrelated_requests");
        Write(c, new
        {
            schema = "xbdmbridge.activity.v1", session = report.Session.ToString(), isProxy = report.IsProxy,
            isPractice = report.IsPractice, selected, truncated = report.Truncated, warnings,
            coverage = new
            {
                complete = warnings.Count == 0, finalized = report.Finalized, lostEvents = report.RecordedGaps,
                storageError = report.StorageFault, trailingPartialRecord = report.TrailingPartial,
                unsupportedStreams = report.UnsupportedStreams, unconfirmedForwardBytes = report.UnconfirmedForwardBytes
            },
            investigations = scopes.Select((scope, number) => new
            {
                number, name = scope.Name, firstSequence = scope.FirstSequence, lastSequence = scope.LastSequence,
                finished = scope.Finished, events = scope.Events, rawChunks = scope.RawChunks, rawBytes = scope.RawBytes
            }),
            summary = Summary(scopes[selected])
        });
    }

    private static object Summary(ActivityInterval scope)
    {
        var decoded = scope.Decoded;
        var simulator = scope.SimulatorOutcomes;
        return new
        {
            requestEvents = scope.RequestEvents, sentEvents = scope.SentEvents, otherTerminalEvents = scope.OtherTerminalEvents,
            decoded = decoded is null ? null : new
            {
                requests = decoded.Requests, framed = decoded.Framed, errors = decoded.Errors,
                unresolved = decoded.Unresolved, crossBoundary = decoded.CrossBoundary
            },
            simulatorOutcomes = simulator is null ? null : new
            {
                sent = simulator.Sent, sentWithErrorStatus = simulator.SentWithErrorStatus, failed = simulator.Failed,
                timedOut = simulator.TimedOut, canceled = simulator.Canceled, disconnected = simulator.Disconnected,
                unmatched = simulator.Unmatched, withoutCorrelatedTerminal = simulator.WithoutCorrelatedTerminal,
                acrossBoundary = simulator.AcrossBoundary
            },
            commands = (decoded?.Commands ?? scope.Commands).Select(command => new
            {
                command = command.Command, meaning = command.Meaning, requests = command.Requests,
                firstSequence = command.FirstSequence
            })
        };
    }

    public static void Events(CliContext c, ProxyEventPage page, int take, bool detail)
    {
        var journal = page.Journal;
        var warnings = JournalWarnings(journal);
        Write(c, new
        {
            schema = "xbdmbridge.events.v1", session = journal.Session.ToString(),
            coverage = Coverage(journal, warnings), warnings,
            page = Pagination(page.Skip, take, page.Rows.Count, page.MatchingCount),
            rows = page.Rows.Select(row => new
            {
                sequence = row.Sequence, kind = row.Kind, connection = row.Connection,
                observedAt = row.Entry.At, elapsedMs = row.Entry.Elapsed.TotalMilliseconds,
                marker = row.Marker, markerSequence = row.MarkerSequence,
                direction = row.Entry.Traffic is { } traffic ? Direction(traffic.Direction) : null,
                offset = row.Entry.Traffic?.Offset, bytes = row.Bytes, summary = row.Summary,
                detail = detail ? row.Entry.Detail : null, hex = detail ? row.Entry.Hex : null,
                actionId = row.Entry.Action?.ToString(), requestId = row.Entry.Request?.ToString()
            })
        });
    }

    public static void Range(CliContext c, ProxyByteRange range, Guid connection, TrafficDirection direction, long offset)
    {
        var journal = range.Journal;
        var warnings = JournalWarnings(journal);
        Write(c, new
        {
            schema = "xbdmbridge.event-range.v1", session = journal.Session.ToString(),
            coverage = Coverage(journal, warnings), warnings, connection, direction = Direction(direction),
            offset, length = range.Hex.Length / 2, hex = range.Hex,
            sources = range.Sources.Select(source => new
            {
                sequence = source.Sequence, offset = source.Offset, length = source.Length
            })
        });
    }

    private static string Direction(TrafficDirection direction) =>
        direction == TrafficDirection.ClientToSimulator ? "client-to-console" : "console-to-client";

    internal static object Pagination(long skip, int take, int returned, long matchingCount)
    {
        long next = skip + returned;
        return new { skip, take, returned, matchingCount, nextSkip = next < matchingCount ? next : (long?)null };
    }

    private static object Coverage(ProxyJournalSummary journal, List<string> warnings) => new
    {
        complete = warnings.Count == 0, finalized = journal.Finalized, lostEvents = journal.LostEvents,
        storageError = journal.StorageError is not null, trailingPartialRecord = journal.TrailingPartialRecord
    };

    internal static List<string> JournalWarnings(ProxyJournalSummary journal) =>
        JournalWarnings(journal.Finalized, journal.LostEvents, journal.StorageError is not null, journal.TrailingPartialRecord);

    private static List<string> JournalWarnings(bool finalized, long? lost, bool fault, bool partial)
    {
        var warnings = new List<string>();
        if (!finalized) warnings.Add("no_final_footer");
        if (lost is null) warnings.Add("unknown_gap_count");
        if (lost > 0) warnings.Add("recording_gaps");
        if (fault) warnings.Add("storage_error");
        if (partial) warnings.Add("partial_last_record");
        return warnings;
    }
}
