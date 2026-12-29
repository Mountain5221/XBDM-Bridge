using System.Text.Json;
using XbdmBridge.Server;

namespace XbdmBridge.Cli;

internal static class TransactionJson
{
    // Keep the versioned output independent of the internal decoder and journal types.
    public static void Write(CliContext c, ProxyTransactionPage page, int investigation, int take)
    {
        var report = page.Report;
        var journal = report.Journal;
        long unresolved = report.Commands.Sum(command => command.Unresolved);
        var warnings = RecordingJson.JournalWarnings(journal);
        if (report.UnsupportedStreams > 0) warnings.Add("decoder_stopped");
        if (unresolved > 0) warnings.Add("unresolved_requests");
        if (page.UnparsedRequests > 0) warnings.Add("unparsed_requests");
        if (page.Scope is { Finished: false }) warnings.Add("unfinished_investigation");
        if (report.UnconfirmedForwardBytes > 0) warnings.Add("unconfirmed_forwarding");

        var result = new
        {
            schema = "xbdmbridge.transactions.v1",
            session = journal.Session.ToString(),
            investigation = page.Scope is { } scope ? new
            {
                number = investigation, name = scope.Name, firstSequence = scope.FirstSequence,
                lastSequence = scope.LastSequence, finished = scope.Finished
            } : null,
            page = RecordingJson.Pagination(page.Skip, take, page.Rows.Count, page.MatchingCount),
            coverage = new
            {
                complete = warnings.Count == 0,
                finalized = journal.Finalized, lostEvents = journal.LostEvents,
                storageError = journal.StorageError is not null, trailingPartialRecord = journal.TrailingPartialRecord,
                unsupportedStreams = report.UnsupportedStreams, unresolvedRequests = unresolved,
                unparsedRequests = page.UnparsedRequests, unconfirmedForwardBytes = report.UnconfirmedForwardBytes,
                decoderStops = report.DecoderStops.Select(stop => new
                {
                    connection = stop.Connection.ToString(), sequence = stop.SourceSequence
                })
            },
            warnings,
            rows = page.Rows.Select(row => new
            {
                command = row.Command, connection = row.Connection.ToString(),
                marker = row.Marker, markerSequence = row.MarkerSequence,
                status = row.Status, outcome = row.Outcome, durationMs = row.DurationMs,
                request = new
                {
                    sequence = row.RequestSequence, endSequence = row.RequestEndSequence,
                    offset = row.RequestOffset, bytes = row.RequestBytes, elapsedMs = row.RequestElapsed.TotalMilliseconds,
                    preview = row.RequestPreview, previewTruncated = row.RequestBytes > row.RequestPreview.Length + 2
                },
                response = row.ResponseSequence is null ? null : new
                {
                    sequence = row.ResponseSequence, endSequence = row.ResponseEndSequence,
                    offset = row.ResponseOffset, bytes = row.ResponseBytes, elapsedMs = row.ResponseElapsed?.TotalMilliseconds,
                    preview = row.ResponsePreview, previewTruncated = row.ResponsePreviewTruncated
                },
                payloadBytes = row.PayloadBytes, binaryPreviewHex = row.BinaryPreview,
                binaryPreviewTruncated = row.PayloadBytes > row.BinaryPreview.Length / 2,
                upload = row.Upload is { } upload ? new
                {
                    declaredLength = upload.DeclaredLength, retainedBytes = upload.RetainedBytes,
                    payloadOffset = upload.PayloadOffset, firstPayloadSequence = upload.FirstPayloadSequence,
                    lastPayloadSequence = upload.LastPayloadSequence, payloadComplete = upload.PayloadComplete,
                    terminalStatusObserved = upload.TerminalStatusObserved
                } : null
            })
        };
        c.Cancellation.ThrowIfCancellationRequested();
        // The default encoder escapes terminal controls and bidirectional formatting characters.
        c.Output.WriteLine(JsonSerializer.Serialize(result));
    }
}
