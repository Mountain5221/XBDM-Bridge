using System.Globalization;
using XbdmBridge.Core;
using XbdmBridge.Server;

namespace XbdmBridge.Cli;

/// <summary>State shared by one command run. Output from recordings is untrusted and is written
/// through <see cref="Line"/> or <see cref="Block"/>, which neutralize terminal control characters.</summary>
internal sealed record CliContext(TextWriter Output, TextWriter Error, ResearchPaths Paths,
    string CurrentDirectory, string LocalApplicationData, CancellationToken Cancellation, Func<string?> StorageNotice,
    TextReader Input)
{
    public string FullPath(string path) => Path.GetFullPath(path, CurrentDirectory);
    public string RetainedDirectory => Path.Combine(Paths.Captures, "retained-downloads");
    public string AnnotationsDirectory => Path.Combine(Paths.Data, "session-annotations");

    public void Line(FormattableString text) => Output.WriteLine(Safe(FormattableString.Invariant(text)));

    public void Line(string text) => Output.WriteLine(Safe(text));

    public void Block(string text, string indent = "")
    {
        foreach (var line in text.Replace("\r\n", "\n").Split('\n'))
            Output.WriteLine(indent + Safe(line));
    }

    public void Fail(string text) => Error.WriteLine(Safe(text));

    /// <summary>Replace control and bidirectional formatting characters so recorded text cannot drive the terminal.</summary>
    public static string Safe(string text)
    {
        if (!text.Any(IsUnsafe)) return text;
        var chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
            if (IsUnsafe(chars[i])) chars[i] = '?';
        return new string(chars);
    }

    private static bool IsUnsafe(char ch) =>
        char.IsControl(ch) || ch is (>= '‪' and <= '‮') or (>= '⁦' and <= '⁩');
}

internal sealed record CliCommand(string Name, string Usage, string Summary, string Failure,
    Func<CliContext, IReadOnlyList<string>, int> Run);

/// <summary>CLI entry points use the same relay and recording readers as the desktop.</summary>
internal static class CliCommands
{
    private const string PrivateExportWarning = "Export writes private raw bytes without redaction. The payload may contain sensitive data. Partial bytes are not a complete file. Do not execute exported data.";
    private const string PrivateArchiveWarning = "This raw export may contain console keys, identifiers and private memory. It is not redacted. Keep it private and review it before sharing.";

    public static IReadOnlyList<CliCommand> All { get; } =
    [
        new("capture", "capture --target IPV4 [--target-port N] [--port N] [--connections N] [--json]",
            "Start a loopback relay. Send begin NAME, finish or stop on stdin. EOF, Ctrl+C or Linux SIGTERM stops capture.",
            "Cannot capture", CaptureCommand.Run),
        new("recordings", "recordings [--search TEXT] [--json]",
            "List recordings in the research root's captures-local and sessions-local folders.", "Cannot list recordings", Recordings),
        new("overview", "overview RECORDING",
            "Show a recording's source, completeness, gaps and counts.", "Cannot open recording", Overview),
        new("activity", "activity RECORDING [--investigation NUMBER] [--json]",
            "Summarize activity for the whole recording or one named investigation.", "Cannot summarize recording", Activity),
        new("analyze", "analyze RECORDING [--coverage FILE.json]",
            "Analyze proxy commands offline; optionally export aggregate command coverage.", "Command analysis failed", Analyze),
        new("transactions", "transactions RECORDING [--command TEXT] [--marker TEXT] [--connection GUID] [--investigation N]\n" +
            "    [--status N] [--argument NAME[=VALUE]] [--address ADDRESS] [--path TEXT] [--skip N] [--take N] [--json]",
            "Search decoded proxy requests and replies. Filters combine before paging. JSON includes private previews.", "Cannot browse transactions", Transactions),
        new("events", "events RECORDING [--kind KIND] [--connection GUID] [--marker TEXT] [--from N] [--to N] [--skip N] [--take N] [--detail] [--json]\n" +
            "events RECORDING --connection GUID --direction client-to-console|console-to-client --offset N --length N [--json]",
            "Browse original events or read exactly 1–65536 bytes from one stream. --detail includes private event bytes.", "Cannot browse events", Events),
        new("timeline", "timeline ARCHIVE [--transactions] [--search TEXT] [--connection PREFIX] [--skip N] [--take N]",
            "Browse a portable archive's events or transactions, including local notes.", "Cannot open archive", Timeline),
        new("commands", "commands [QUERY]",
            "Search the XBDM and RPC extension reference.", "Cannot search commands", Commands),
        new("explain", "explain REQUEST_LINE",
            "Explain one XBDM request line from the command reference.", "Cannot explain request", Explain),
        new("file-requests", "file-requests RECORDING [--skip N] [--search TEXT]",
            "List file requests in a stopped recording and whether a saved copy exists.", "Cannot browse file requests", FileRequests),
        new("save-file", "save-file RECORDING REQUEST_SEQUENCE [REQUEST_OFFSET]",
            "Save one download or upload privately, unless a saved copy already exists.", "Cannot save file", SaveFile),
        new("retain-all", "retain-all RECORDING",
            "Scan a stopped recording for unsaved transfers. Failed, canceled or limited scans exit 1.", "Cannot save files", RetainAll),
        new("retained-files", "retained-files [--detail]",
            "List saved file copies in captures-local/retained-downloads.", "Cannot list saved files", RetainedFiles),
        new("export-retained", "export-retained ARTIFACT_ID DESTINATION.bin --confirm-private",
            "Export one saved file copy to a new local file.", "Cannot export saved file", ExportRetained),
        new("export-archive", "export-archive ARCHIVE DESTINATION.json [--confirm-private]",
            "Copy a portable archive to a new file; proxy archives need --confirm-private.", "Cannot export archive", ExportArchive),
        new("practice", "practice",
            "Create a scripted offline practice recording in sessions-local.", "Cannot create practice recording", Practice),
        new("notes", "notes ARCHIVE",
            "List local notes for a portable archive.", "Cannot read notes", Notes),
        new("note", "note ARCHIVE SEQUENCE TEXT",
            "Save a local note on one archive event; empty TEXT clears it.", "Cannot save note", Note),
        new("storage", "storage show APP_FOLDER | storage set APP_FOLDER default|portable|custom [FOLDER]",
            "Show or change the research storage choice for a program folder.", "Cannot use storage setting", Storage),
    ];

    private static int Recordings(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 0, 0, ["search"], ["json"]);
        string search = a.Text("search").Trim();
        var catalog = CaptureCatalog.Discover(c.Paths, c.Cancellation);
        var rows = catalog.Entries.Where(entry => search.Length == 0 || entry.Matches(search)).ToArray();
        if (a.Flag("json"))
        {
            RecordingJson.Recordings(c, rows, catalog.Truncated);
            return 0;
        }
        c.Line($"Research root: {c.Paths.Root}");
        if (c.StorageNotice() is { } notice) c.Line(notice);
        if (rows.Length == 0)
            c.Line(search.Length == 0 ? "No recordings in captures-local or sessions-local." : "No matching recordings.");
        foreach (var entry in rows)
        {
            c.Line($"{entry.ListedUtc:yyyy-MM-dd HH:mm:ss} UTC · " + (entry.DisplayName == entry.SourceHint ? entry.SourceHint : $"{entry.DisplayName} · {entry.SourceHint}") + $" · {entry.TimeBasis}");
            c.Line($"    {entry.FullPath}");
        }
        if (catalog.Truncated)
            c.Line($"Listing limited to {CaptureCatalog.LimitPerDirectory} files per folder.");
        return 0;
    }

    private static int Overview(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 1, 1);
        string path = c.FullPath(a.Positional[0]);
        var overview = CaptureOverview.Read(path, c.Cancellation);
        c.Line($"Recording: {path}");
        c.Block(overview.Describe());
        return 0;
    }

    private static int Activity(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 1, 1, ["investigation"], ["json"]);
        var report = GuidedActivity.Read(c.FullPath(a.Positional[0]), c.Cancellation);
        var scopes = new[] { report.Whole }.Concat(report.Investigations).ToArray();
        int selected = (int)a.Number("investigation", 0, 0, scopes.Length - 1);
        if (a.Flag("json"))
        {
            RecordingJson.Activity(c, report, scopes, selected);
            return 0;
        }
        c.Line(report.Truncated
            ? $"Showing the first {GuidedActivity.MaxInvestigations - 1} investigations and the latest. Intermediate entries omitted."
            : $"{report.Investigations.Count:N0} named investigation{(report.Investigations.Count == 1 ? "" : "s")}");
        if (report.ProxyAnalysisNotice is { } proxyNotice) c.Line(proxyNotice);
        if (report.SimulatorAnalysisNotice is { } simulatorNotice) c.Line(simulatorNotice);
        for (int i = 0; i < scopes.Length; i++)
            c.Line($"{(i == selected ? "*" : " ")}[{i}] {(i == 0 ? "Whole recording · " : "")}{scopes[i].Label}");
        var scope = scopes[selected];
        c.Line("");
        c.Line($"{scope.Name}");
        if (report.StorageFault) c.Line("Recording has a storage fault.");
        if (report.TrailingPartial) c.Line("Partial trailing record excluded.");
        if (report.RecordedGaps is > 0) c.Line("Recording-wide capture gaps reported; interval may be incomplete.");
        if (report.RecordedGaps is null) c.Line("Recording-wide gap count unknown.");
        c.Block(scope.Describe(report.IsProxy));
        return 0;
    }

    private static int Analyze(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 1, 1, ["coverage"]);
        string? coverage = a.Optional("coverage") is { } requested ? c.FullPath(requested) : null;
        if (coverage is not null && !coverage.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            throw new CliUsageException("The coverage file must end in .json.");
        var report = ProxyDiscovery.Analyze(c.FullPath(a.Positional[0]), c.Cancellation);
        WriteJournal(c, report.Journal);
        c.Line($"Connections {report.Connections:N0} · action markers {report.Markers:N0} · unsupported streams {report.UnsupportedStreams:N0} · notifications {report.Notifications:N0} · bytes without recorded forwarding {report.UnconfirmedForwardBytes:N0}");
        c.Line("");
        c.Line($"{"Command",-24} {"Requests",10} {"Complete",10} {"Errors",8} {"Unresolved",11} {"Payload bytes",15}");
        foreach (var row in report.Commands)
            c.Line($"{row.Command,-24} {row.Requests,10:N0} {row.Complete,10:N0} {row.Errors,8:N0} {row.Unresolved,11:N0} {row.PayloadBytes,15:N0}");
        if (report.Commands.Count == 0) c.Line("No decoded requests.");
        if (report.DecoderStops.Count > 0)
        {
            c.Line("");
            c.Line($"Decoder stops · {report.DecoderStops.Count:N0} of {report.UnsupportedStreams:N0} shown");
            foreach (var stop in report.DecoderStops)
                c.Line($"    Connection {stop.Connection} at event #{stop.SourceSequence}");
        }
        c.Line(report.Journal.TrailingPartialRecord
            ? "The last record was incomplete and is left out of the analysis."
            : "Counts come from the recording; they don't confirm the console changed.");
        if (coverage is not null)
        {
            ProxyCoverageExport.SaveNew(coverage, report);
            c.Line($"Aggregate coverage exported to {coverage}. Review counts before sharing; original capture unchanged.");
        }
        return 0;
    }

    private static int Transactions(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 1, 1,
            ["command", "marker", "connection", "investigation", "status", "argument", "address", "path", "skip", "take"],
            ["json"]);
        long skip = a.Number("skip", 0, 0, long.MaxValue);
        int take = (int)a.Number("take", 100, 1, 200);
        Guid? connection = null;
        if (a.Optional("connection") is { } id)
        {
            if (!Guid.TryParse(id, out var parsed)) throw new CliUsageException("Enter a full connection GUID.");
            connection = parsed;
        }
        var filter = new ProxyTransactionFilter(a.Text("command"), a.Text("marker"), connection,
            (int?)a.OptionalNumber("status", 0, 999),
            (int)a.Number("investigation", 0, 0, GuidedActivity.MaxInvestigations),
            a.Optional("argument"), ParseAddress(a.Optional("address")), a.Optional("path"));
        var page = ProxyDiscovery.Query(c.FullPath(a.Positional[0]), filter, skip, take, c.Cancellation);
        if (a.Flag("json"))
        {
            TransactionJson.Write(c, page, filter.Investigation, take);
            return 0;
        }
        WriteJournal(c, page.Report.Journal);
        if (page.Scope is { } scope) c.Line(scope.Label);
        if (page.Report.UnsupportedStreams > 0)
            c.Line($"Decoding stopped on {page.Report.UnsupportedStreams} streams. Check raw events for missing requests.");
        if (page.UnparsedRequests > 0)
            c.Line($"Skipped {page.UnparsedRequests} requests with unreadable arguments or invalid memory ranges.");
        c.Line(page.Rows.Count == 0
            ? $"No transactions on this page; {page.MatchingCount:N0} match."
            : $"Transactions {skip + 1:N0}–{skip + page.Rows.Count:N0} of {page.MatchingCount:N0}");
        foreach (var row in page.Rows)
        {
            string meaning = CommandReference.FindForProxyRequest(row.Command, row.RequestPreview, row.RequestBytes)?.Meaning ??
                "Unknown command; see raw-events for the original bytes";
            string duration = row.DurationMs is { } ms ? ms.ToString("0.###", CultureInfo.InvariantCulture) + " ms" : "no response";
            c.Line($"#{row.RequestSequence} · {Elapsed(row.RequestElapsed)} · {row.Command} · {OutcomeText.Plain(row.Outcome)} · status {row.Status?.ToString(CultureInfo.InvariantCulture) ?? "—"} · {duration} · payload {row.PayloadBytes:N0} bytes");
            c.Line($"    {meaning}");
            c.Line($"    Connection {row.Connection} · marker {(row.MarkerSequence is { } marker ? "#" + marker.ToString(CultureInfo.InvariantCulture) + " " : "")}{row.Marker}");
            c.Line($"    Request: {row.RequestPreview}");
            if (row.ResponsePreview.Length > 0) c.Line($"    Response: {row.ResponsePreview}");
            if (row.Upload is { } upload)
                c.Line($"    Upload {upload.RemotePath}: {upload.RetainedBytes:N0} of {upload.DeclaredLength:N0} bytes retained; payload {(upload.PayloadComplete ? "complete" : "partial")}");
        }
        return 0;
    }

    private static uint? ParseAddress(string? text)
    {
        if (text is null) return null;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase))
        {
            if (uint.TryParse(text.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint hex))
                return hex;
        }
        else if (uint.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out uint number))
            return number;
        throw new CliUsageException("Enter a 32-bit address in decimal or 0x-prefixed hexadecimal.");
    }

    private static int Events(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 1, 1,
            ["kind", "connection", "marker", "from", "to", "skip", "take", "direction", "offset", "length"],
            ["detail", "json"]);
        if (a.Optional("direction") is not null || a.Optional("offset") is not null || a.Optional("length") is not null)
            return EventRange(c, a);
        var filter = new ProxyEventFilter(a.Text("kind"), a.Text("connection"), a.Text("marker"),
            a.OptionalNumber("from", 0, long.MaxValue), a.OptionalNumber("to", 0, long.MaxValue));
        long skip = a.Number("skip", 0, 0, long.MaxValue);
        int take = (int)a.Number("take", ProxyRawEvents.MaxPageSize, 1, ProxyRawEvents.MaxPageSize);
        var page = ProxyRawEvents.Browse(c.FullPath(a.Positional[0]), filter, skip, take, c.Cancellation);
        if (a.Flag("json"))
        {
            RecordingJson.Events(c, page, take, a.Flag("detail"));
            return 0;
        }
        WriteJournal(c, page.Journal);
        c.Line(page.Rows.Count == 0
            ? $"No events on this page; {page.MatchingCount:N0} match."
            : $"Events {skip + 1:N0}–{skip + page.Rows.Count:N0} of {page.MatchingCount:N0}");
        foreach (var row in page.Rows)
        {
            c.Line($"#{row.Sequence} · {row.Elapsed} · {row.Kind}{(row.Direction.Length == 0 ? "" : " · " + row.Direction)}{(row.Bytes is { } bytes ? $" · {bytes:N0} bytes" : "")} · marker {row.Marker}{(row.Summary.Length == 0 ? "" : " · " + row.Summary)}");
            if (!a.Flag("detail")) continue;
            var entry = row.Entry;
            if (entry.Kind == "request") c.Block(CommandReference.Explain(entry.Detail), "    ");
            c.Line($"    Observed {entry.At:O} · elapsed {entry.Elapsed} · connection {(row.Connection.Length == 0 ? "none" : row.Connection)}");
            c.Line($"    Marker #{row.MarkerSequence?.ToString(CultureInfo.InvariantCulture) ?? "none"}: {row.Marker}");
            c.Line($"    Action ID {entry.Action?.ToString() ?? "none"} · request ID {entry.Request?.ToString() ?? "none"}");
            c.Line($"    Detail: {entry.Detail ?? ""}");
            if (entry.Traffic is { } traffic)
            {
                c.Line($"    {row.Direction} · stream offset {traffic.Offset} · {traffic.Length} retained bytes");
                c.Block(ProxyRawEvents.HexDump(entry).TrimEnd(), "    ");
            }
            else c.Line("    No raw bytes in this event.");
        }
        return 0;
    }

    private static int EventRange(CliContext c, CliArguments a)
    {
        if (a.Flag("detail") || a.Optional("kind") is not null || a.Optional("marker") is not null ||
            a.Optional("from") is not null || a.Optional("to") is not null ||
            a.Optional("skip") is not null || a.Optional("take") is not null)
            throw new CliUsageException("Byte ranges cannot be combined with event filters, paging or --detail.");
        if (!Guid.TryParse(a.Text("connection"), out var connection) || connection == Guid.Empty)
            throw new CliUsageException("Give a full connection GUID with --connection.");
        var direction = a.Text("direction") switch
        {
            "client-to-console" => TrafficDirection.ClientToSimulator,
            "console-to-client" => TrafficDirection.SimulatorToClient,
            _ => throw new CliUsageException("Use --direction client-to-console or console-to-client.")
        };
        long offset = a.OptionalNumber("offset", 0, long.MaxValue) ?? throw new CliUsageException("Give --offset.");
        int length = (int)(a.OptionalNumber("length", 1, ProxyRawEvents.MaxRangeBytes) ??
            throw new CliUsageException("Give --length."));
        var range = ProxyRawEvents.ReadRange(c.FullPath(a.Positional[0]), connection, direction, offset, length, c.Cancellation);
        if (a.Flag("json")) RecordingJson.Range(c, range, connection, direction, offset);
        else
        {
            WriteJournal(c, range.Journal);
            c.Line($"{connection} · {a.Text("direction")} · offset {offset} · {length} bytes");
            foreach (var source in range.Sources)
                c.Line($"#{source.Sequence} · offset {source.Offset} · {source.Length} bytes");
            c.Line(range.Hex);
        }
        return 0;
    }

    private static int Timeline(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 1, 1, ["search", "connection", "skip", "take"], ["transactions"]);
        long skip = a.Number("skip", 0, 0, int.MaxValue);
        int take = (int)a.Number("take", 200, 1, 200);
        var session = SessionArchive.Load(c.FullPath(a.Positional[0]), c.Cancellation);
        var timeline = new ArchiveTimeline(session, c.Cancellation);
        IReadOnlyDictionary<EventNoteKey, string>? notes = null;
        try { notes = new SessionAnnotations(c.AnnotationsDirectory).Load(session.Id); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
        { c.Line($"Local notes could not be loaded. {ex.Message}"); }
        bool transactions = a.Flag("transactions");
        var results = timeline.Find(transactions, a.Text("search"), a.Text("connection"), notes, c.Cancellation);
        WriteArchiveSummary(c, session, notes);
        string label = transactions ? "Transactions" : "Events";
        int end = (int)Math.Min(results.Count, skip + take);
        c.Line(skip >= results.Count
            ? $"No {label.ToLowerInvariant()} on this page; {results.Count:N0} match."
            : $"{label} {skip + 1:N0}–{end:N0} of {results.Count:N0}");
        for (int i = (int)skip; i < end; i++)
        {
            var item = results[i];
            if (item.Transaction is { } transaction)
            {
                string duration = transaction.Duration is { } d ? d.TotalMilliseconds.ToString("0.###", CultureInfo.InvariantCulture) + " ms" : "—";
                c.Line($"#{item.Event.Sequence} · {ShortConnection(transaction.Connection)} · {transaction.Command} · {CaptureSearch.OutcomeLabel(transaction)} · {duration} · {CaptureSearch.ResponsePreview(transaction)}");
            }
            else
                c.Line($"#{item.Event.Sequence} · {item.Event.Elapsed.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture)}s · {ShortConnection(item.Event.Connection)} · {EventLabel(item.Event)} · {EventSummary(item.Event)}");
            if (notes?.GetValueOrDefault(item.NoteKey) is { } note) c.Block("Note: " + note, "    ");
        }
        return 0;
    }

    private static int Commands(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 0, 1);
        var matches = CommandReference.Search(a.Positional.Count == 1 ? a.Positional[0] : null);
        foreach (var command in matches)
        {
            var label = command.RequestPattern is null ? $"{command.Family} · {command.Verb}" : command.Key;
            c.Line($"{label} · {command.Meaning}");
        }
        c.Line($"{matches.Count:N0} matching {(matches.Count == 1 ? "entry" : "entries")}. Use explain REQUEST_LINE for details.");
        return 0;
    }

    private static int Explain(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 1, 1);
        c.Block(CommandReference.Explain(a.Positional[0]));
        return 0;
    }

    private static int FileRequests(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 1, 1, ["skip", "search"]);
        long skip = a.Number("skip", 0, 0, long.MaxValue);
        string search = a.Text("search").Trim();
        var page = FileTransferExplorer.BrowseLifecycle(c.FullPath(a.Positional[0]), skip, c.Cancellation);
        RetainedFileCatalogResult? copies = null;
        try { copies = RetainedFileCatalog.Browse(c.RetainedDirectory, c.Cancellation); }
        catch (Exception ex) when (ExpectedFailures.IsLocalData(ex)) { c.Line($"Local copies unavailable. {ex.Message}"); }
        WriteJournal(c, page.Journal);
        if (page.UnsupportedStreams is > 0 and var unsupported)
            c.Line($"{unsupported:N0} unsupported streams. Some transfers may be missing.");
        var rows = page.Rows.Where(row => search.Length == 0 ||
            new[] { row.PathLabel, row.Operation, row.Outcome }.Any(value => value.Contains(search, StringComparison.OrdinalIgnoreCase))).ToArray();
        if (page.MatchingCount == 0)
            c.Line("No decoded file requests. Use events to inspect captured traffic, including transfers the decoder could not interpret.");
        else
            c.Line($"File requests {page.Skip + 1:N0}–{page.Skip + page.Rows.Count:N0} of {page.MatchingCount:N0}" +
                (search.Length == 0 ? "" : $" · {rows.Length:N0} match the search on this page"));
        foreach (var row in rows)
        {
            c.Line($"#{row.RequestSequence}{(row.RequestOffset is { } offset ? " offset " + offset.ToString(CultureInfo.InvariantCulture) : "")} · {row.Operation} · {row.PathLabel}");
            c.Line($"    {OutcomeText.Plain(row.Outcome)} · status {row.Status?.ToString(CultureInfo.InvariantCulture) ?? "—"} · payload {(row.PayloadBytes is { } bytes ? bytes.ToString("N0", CultureInfo.InvariantCulture) + " bytes" : "—")} · local copy: {CopyState(page, row, copies)}{(row.CanRetain ? " · can be saved" : "")}");
        }
        if (copies is not null)
        {
            int count = copies.Rows.Count(copy => copy.Session == page.Journal.Session && copy.Mode == page.Mode);
            c.Line($"{count:N0} saved {(count == 1 ? "copy" : "copies")} in this recording" +
                (copies.Limited ? " · Scan incomplete" : "") + (copies.InvalidArtifacts > 0 ? " · Invalid artifacts excluded" : ""));
        }
        return 0;
    }

    private static int SaveFile(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 2, 3);
        string path = c.FullPath(a.Positional[0]);
        long sequence = CliArguments.ParseNumber(a.Positional[1], "REQUEST_SEQUENCE", 0, long.MaxValue);
        long? offset = a.Positional.Count == 3 ? CliArguments.ParseNumber(a.Positional[2], "REQUEST_OFFSET", 0, long.MaxValue) : null;
        var (page, row) = FindTransfer(path, sequence, offset, c.Cancellation);
        if (!row.CanRetain)
            throw new InvalidDataException($"This request cannot be saved. {OutcomeText.Plain(row.Outcome)}");
        var current = RetainedFileCatalog.Browse(c.RetainedDirectory, c.Cancellation);
        if (current.Limited)
        {
            c.Fail("The scan limit prevented checking whether a copy already exists.");
            return 1;
        }
        if (Copies(page, row, current).Any())
        {
            c.Line("A saved copy already exists.");
            return 0;
        }
        var saved = FileTransferExplorer.Retain(path, page, row, c.RetainedDirectory, c.Cancellation);
        c.Line($"Saved {saved.RetainedLength:N0} of {saved.DeclaredLength:N0} bytes locally; payload {(saved.PayloadComplete ? "complete" : "partial")}.");
        c.Line($"Saved copy: {saved.Path}");
        c.Line($"SHA-256: {saved.Sha256}");
        c.Line($"Outcome: {OutcomeText.Plain(saved.Outcome)}");
        return 0;
    }

    private static int RetainAll(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 1, 1);
        string path = c.FullPath(a.Positional[0]);
        using (var lease = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (lease.Length > AutomaticFileRetention.MaxJournalBytes)
            {
                c.Fail("This recording exceeds the automatic scan limit. Use save-file for an individual request.");
                return 1;
            }
        }
        var report = AutomaticFileRetention.Run(path, c.RetainedDirectory, c.Cancellation);
        c.Line(report.Describe());
        return report.Failed > 0 || report.Canceled || report.Limited ? 1 : 0;
    }

    private static int RetainedFiles(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 0, 0, flagOptions: ["detail"]);
        var catalog = RetainedFileCatalog.Browse(c.RetainedDirectory, c.Cancellation);
        c.Line($"Saved files folder: {c.RetainedDirectory}");
        if (catalog.Rows.Count == 0) c.Line("No saved files.");
        foreach (var row in catalog.Rows.OrderBy(row => row.CaptureFile, StringComparer.OrdinalIgnoreCase)
                     .ThenBy(row => row.RequestSequence).ThenBy(row => row.RequestOffset))
        {
            c.Line($"{row.ArtifactId:N} · {row.Direction} · {row.RemotePath} · {row.Completeness} · {row.RetainedLength:N0} of {row.DeclaredLength:N0} bytes");
            c.Line($"    Recording {row.CaptureFile} ({row.Mode}) · request event #{row.RequestSequence}");
            if (!a.Flag("detail")) continue;
            c.Line($"    Outcome: {OutcomeText.Plain(row.Outcome)}");
            c.Line($"    SHA-256: {row.Sha256}");
            c.Line($"    Session {row.Session} · offset {row.RequestOffset?.ToString(CultureInfo.InvariantCulture) ?? "not applicable"}");
            c.Line($"    Recording stopped normally: {(row.CaptureFinalized ? "yes" : "no")} · gaps {row.CaptureLostEvents?.ToString(CultureInfo.InvariantCulture) ?? "unknown"} · storage error: {(row.CaptureStorageError ? "yes" : "no")}");
            c.Line($"    Local source: {row.LocalPath}");
        }
        if (catalog.InvalidArtifacts > 0) c.Line($"{catalog.InvalidArtifacts:N0} invalid or unreadable artifacts excluded.");
        if (catalog.Limited) c.Line("Scan limit reached. Results are incomplete.");
        if (catalog.Rows.Count > 0 && a.Flag("detail"))
            c.Line("The hash describes local byte consistency. The current console file state is unknown.");
        return 0;
    }

    private static int ExportRetained(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 2, 2, flagOptions: ["confirm-private"]);
        if (!Guid.TryParse(a.Positional[0], out var artifact))
            throw new CliUsageException("ARTIFACT_ID must be a copy ID from retained-files.");
        if (!a.Flag("confirm-private"))
        {
            c.Fail(PrivateExportWarning + " Add --confirm-private to export.");
            return 1;
        }
        string destination = LocalDestination(c, a.Positional[1], ".bin");
        var row = RetainedFileCatalog.Browse(c.RetainedDirectory, c.Cancellation).Rows
            .SingleOrDefault(row => row.ArtifactId == artifact)
            ?? throw new InvalidDataException("No saved file has that copy ID.");
        RetainedFileCatalog.ExportNew(row, destination, c.Cancellation);
        c.Line($"Exported {row.RetainedLength:N0} bytes to {destination}. The saved copy is unchanged.");
        return 0;
    }

    private static int ExportArchive(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 2, 2, flagOptions: ["confirm-private"]);
        string destination = LocalDestination(c, a.Positional[1], ".json");
        var session = SessionArchive.Load(c.FullPath(a.Positional[0]), c.Cancellation);
        if (session.Entries.Any(entry => entry.Kind == "proxy-session") && !a.Flag("confirm-private"))
        {
            c.Fail(PrivateArchiveWarning + " Add --confirm-private to export.");
            return 1;
        }
        SessionArchive.SaveNew(destination, session, c.Cancellation);
        c.Line($"Exported {session.Entries.Count:N0} events to {destination}.");
        return 0;
    }

    private static int Practice(CliContext c, IReadOnlyList<string> args)
    {
        CliArguments.Parse(args, 0, 0);
        var sample = PracticeCapture.Create();
        string path = Path.Combine(c.Paths.Sessions, $"practice-v1-{sample.Id}.json");
        PrivateStorage.CreateDirectory(c.Paths.Sessions);
        SessionArchive.SaveNew(path, sample, c.Cancellation);
        c.Line($"Created practice recording {path}");
        c.Line("It holds made-up data for learning. Try activity --investigation 1 to read console information.");
        return 0;
    }

    private static int Notes(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 1, 1);
        var session = SessionArchive.Load(c.FullPath(a.Positional[0]), c.Cancellation);
        var notes = new SessionAnnotations(c.AnnotationsDirectory).Load(session.Id);
        var current = notes.Where(pair => IsCurrent(session, pair.Key)).OrderBy(pair => pair.Key.Sequence).ToArray();
        if (current.Length == 0) c.Line("No local notes for this archive.");
        foreach (var (key, text) in current)
        {
            c.Line($"#{key.Sequence} · {key.Kind} · {key.CapturedAt:O}");
            c.Block(text, "    ");
        }
        if (notes.Count > current.Length)
            c.Line($"{notes.Count - current.Length:N0} saved notes do not match an event in this archive.");
        return 0;
    }

    private static int Note(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 3, 3);
        var session = SessionArchive.Load(c.FullPath(a.Positional[0]), c.Cancellation);
        if (session.Entries.Count == 0) throw new InvalidDataException("This archive has no events.");
        long sequence = CliArguments.ParseNumber(a.Positional[1], "SEQUENCE", 0, session.Entries.Count - 1);
        var store = new SessionAnnotations(c.AnnotationsDirectory);
        var key = EventNoteKey.From(session.Entries[(int)sequence]);
        var expected = store.Load(session.Id).GetValueOrDefault(key);
        var saved = store.SaveNote(session, sequence, expected, a.Positional[2], c.Cancellation);
        c.Line(saved.ContainsKey(key) ? "Local note saved." : "Local note cleared.");
        return 0;
    }

    private static int Storage(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 2, 4);
        string action = a.Positional[0];
        string appFolder = c.FullPath(a.Positional[1]);
        if (action is not ("show" or "set")) throw new CliUsageException("Use storage show or storage set.");
        if (!Directory.Exists(appFolder))
            throw new DirectoryNotFoundException("Program folder not found: " + appFolder);
        if (action == "show")
        {
            if (a.Positional.Count != 2) throw new CliUsageException("storage show takes only APP_FOLDER.");
            var saved = ResearchStorage.ReadChoice(appFolder);
            c.Line($"Saved choice: {ModeName(saved)}");
            c.Line($"Research root at next start: {ResearchStorage.Resolve(appFolder, c.LocalApplicationData, saved).Root}");
            return 0;
        }
        if (a.Positional.Count < 3) throw new CliUsageException("Choose default, portable or custom.");
        var choice = (a.Positional[2], a.Positional.Count) switch
        {
            ("default", 3) => new ResearchStorageChoice("default"),
            ("portable", 3) => new ResearchStorageChoice("portable"),
            ("custom", 4) => new ResearchStorageChoice("custom", c.FullPath(a.Positional[3])),
            _ => throw new CliUsageException("Use default or portable alone, or custom with a FOLDER.")
        };
        var next = ResearchStorage.Resolve(appFolder, c.LocalApplicationData, choice);
        ResearchStorage.SaveChoice(appFolder, c.LocalApplicationData, choice);
        c.Line($"Saved {ModeName(choice)}. Research root at next start: {next.Root}");
        c.Line("Restart XBDM Bridge to use this location.");
        return 0;
    }

    private static (FileTransferPage Page, FileTransferRow Row) FindTransfer(string path, long sequence, long? offset,
        CancellationToken cancellation)
    {
        (FileTransferPage Page, FileTransferRow Row)? found = null;
        for (long skip = 0; ; skip += FileTransferExplorer.PageSize)
        {
            var page = FileTransferExplorer.BrowseLifecycle(path, skip, cancellation);
            foreach (var row in page.Rows)
            {
                if (row.Command is not ("getfile" or "sendfile") || row.RequestSequence != sequence ||
                    (offset is not null && row.RequestOffset != offset)) continue;
                if (found is not null)
                    throw new CliUsageException($"Several transfers start at event #{sequence}. Add REQUEST_OFFSET from file-requests.");
                found = (page, row);
            }
            if (skip + FileTransferExplorer.PageSize >= page.MatchingCount) break;
        }
        return found ?? throw new InvalidDataException($"No download or upload request at event #{sequence}{(offset is null ? "" : $" offset {offset}")}. Use file-requests to list them.");
    }

    private static IEnumerable<RetainedFileRow> Copies(FileTransferPage page, FileTransferRow row, RetainedFileCatalogResult catalog)
    {
        string? direction = row.Command switch { "getfile" => "Download", "sendfile" => "Upload", _ => null };
        return direction is null ? [] : catalog.Rows.Where(copy => copy.Session == page.Journal.Session &&
            copy.Mode == page.Mode && copy.RequestSequence == row.RequestSequence &&
            copy.RequestOffset == row.RequestOffset && copy.Direction == direction);
    }

    private static string CopyState(FileTransferPage page, FileTransferRow row, RetainedFileCatalogResult? catalog)
    {
        if (row.Command is not ("getfile" or "sendfile")) return "—";
        if (catalog is null) return "Unknown";
        var copies = Copies(page, row, catalog).ToArray();
        return copies.Any(copy => copy.Complete) ? "Saved locally" :
            copies.Length > 0 ? "Partial copy" :
            catalog.Limited ? "Unknown" : "Not saved";
    }

    private static string LocalDestination(CliContext c, string requested, string extension)
    {
        string destination = c.FullPath(requested);
        if ((OperatingSystem.IsWindows() && Path.GetPathRoot(destination) is not { Length: 3 }) ||
            !destination.EndsWith(extension, StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException($"Choose a new local filename ending in {extension}.");
        return destination;
    }

    private static void WriteJournal(CliContext c, ProxyJournalSummary journal)
    {
        if (journal.Finalized && journal.LostEvents == 0 && journal.StorageError is null && !journal.TrailingPartialRecord) return;
        c.Line($"Incomplete recording: stopped normally {(journal.Finalized ? "yes" : "no")} · gaps {journal.LostEvents?.ToString(CultureInfo.InvariantCulture) ?? "unknown"}" +
            (journal.StorageError is null ? "" : " · storage error") +
            (journal.TrailingPartialRecord ? " · last record incomplete" : "") + ". Some data may be missing.");
    }

    private static void WriteArchiveSummary(CliContext c, ResearchSession session, IReadOnlyDictionary<EventNoteKey, string>? notes)
    {
        bool practice = session.Entries.Count > 0 && session.Entries[0].Detail == PracticeCapture.Provenance;
        string source = practice ? "Practice recording" :
            session.Entries.Any(entry => entry.Kind == "proxy-session") ? "XBDM proxy" :
            session.Entries.Any(entry => entry.Kind == "simulator-session") ? "Older simulator recording" : "Archive source unknown";
        int noteCount = notes?.Keys.Count(key => IsCurrent(session, key)) ?? 0;
        c.Line($"{source} · Portable archive · {session.LostEvents:N0} capture gaps · {session.Entries.Count:N0} events · {noteCount:N0} local notes");
        c.Line($"First event {(session.Entries.Count == 0 ? "unknown" : session.Entries[0].At.ToString("u", CultureInfo.InvariantCulture))} · session {session.Id}");
    }

    private static bool IsCurrent(ResearchSession session, EventNoteKey key) =>
        key.Sequence < session.Entries.Count && key == EventNoteKey.From(session.Entries[(int)key.Sequence]);

    private static string ModeName(ResearchStorageChoice choice) => choice.Mode switch
    {
        "default" => "Default",
        "portable" => "Portable",
        "custom" => $"Custom local folder ({choice.Folder})",
        _ => choice.Mode
    };

    private static string Elapsed(TimeSpan elapsed) => elapsed.ToString(@"hh\:mm\:ss\.fff", CultureInfo.InvariantCulture);

    private static string ShortConnection(ConnectionId connection) =>
        connection.Value == Guid.Empty ? "—" : connection.ToString()[..8];

    private static string EventLabel(CaptureEntry entry) =>
        entry.Detail is "proxy client-to-console" or "proxy console-to-client" ? entry.Detail : entry.Traffic?.Direction switch
        {
            TrafficDirection.ClientToSimulator => "Received",
            TrafficDirection.SimulatorToClient => "Sent bytes",
            _ => entry.Kind
        };

    private static string EventSummary(CaptureEntry entry) => entry.Traffic is { } traffic
        ? $"{traffic.Length.ToString("N0", CultureInfo.InvariantCulture)} bytes at offset {traffic.Offset.ToString("N0", CultureInfo.InvariantCulture)}"
        : entry.Kind == "request" ? CommandReference.Meaning(entry.Detail) + " · " +
            (entry.Detail is { Length: > 100 } request ? request[..100] + "…" : entry.Detail ?? "")
        : entry.Detail is { Length: > 160 } detail ? detail[..160] + "…" : entry.Detail ?? "";
}
