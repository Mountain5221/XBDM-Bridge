using System.Text;
using System.Text.Json;
using XbdmBridge.Cli;
using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;
using static XbdmBridge.Tests.ProxyTestJournal;

namespace XbdmBridge.Tests;

/// <summary>Offline CLI commands against synthetic recordings in a temporary research root.
/// The current directory, program folder and per-user data folder are injected, so the owner's data is never read.
/// The program folder's saved storage choice points at the temporary root, which commands use without --root.</summary>
public sealed class CliCommandTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("xbdmbridge-cli-");

    private string Root => _root.FullName;
    private string Captures => Path.Combine(Root, "captures-local");
    private string Sessions => Path.Combine(Root, "sessions-local");
    private string LocalData => Path.Combine(Root, "localappdata");

    private string AppFolder => Path.Combine(Root, "cli-app");

    public CliCommandTests()
    {
        Directory.CreateDirectory(AppFolder);
        ResearchStorage.SaveChoice(AppFolder, LocalData, new("custom", Root));
    }

    public void Dispose() => _root.Delete(recursive: true);

    private (int Code, string Out, string Err) Run(params string[] args) => RunIn(Root, AppFolder, args);

    private (int Code, string Out, string Err) RunIn(string currentDirectory, string appFolder, params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        int code = CliEntry.Run(args, output, error, currentDirectory, appFolder, LocalData);
        return (code, output.ToString(), error.ToString());
    }

    private static string RootLine(string output) =>
        output.Split('\n').Single(line => line.StartsWith("Research root: ", StringComparison.Ordinal))["Research root: ".Length..].TrimEnd('\r');

    [Fact]
    public void DefaultRootFollowsTheSavedDesktopChoiceNotTheCurrentFolder()
    {
        string elsewhere = Directory.CreateDirectory(Path.Combine(Root, "elsewhere")).FullName;
        var result = RunIn(elsewhere, AppFolder, "recordings");
        Assert.Equal(0, result.Code);
        Assert.Equal(Root, RootLine(result.Out));
    }

    [Fact]
    public void DefaultRootWithoutSettingsIsThePerUserFolder()
    {
        string app = Directory.CreateDirectory(Path.Combine(Root, "plain-app")).FullName;
        Assert.Equal(Path.Combine(LocalData, "XbdmBridge"), RootLine(RunIn(Root, app, "recordings").Out));
        Assert.False(Directory.Exists(Path.Combine(LocalData, "XbdmBridge")));
    }

    [Fact]
    public void DefaultRootInsideACheckoutIsThePerUserFolderAndPointsToEarlierRecordings()
    {
        string checkout = Directory.CreateDirectory(Path.Combine(Root, "checkout")).FullName;
        File.WriteAllText(Path.Combine(checkout, "XbdmBridge.slnx"), "");
        string app = Directory.CreateDirectory(Path.Combine(checkout, "src", "bin")).FullName;
        var clean = RunIn(Root, app, "recordings");
        Assert.Equal(Path.Combine(LocalData, "XbdmBridge"), RootLine(clean.Out));
        Assert.DoesNotContain("source checkout", clean.Out);

        string captures = Directory.CreateDirectory(Path.Combine(checkout, "captures-local")).FullName;
        string recording = Path.Combine(captures, "earlier.jsonl");
        File.WriteAllText(recording, "synthetic");
        var found = RunIn(Root, app, "recordings");
        Assert.Equal(0, found.Code);
        Assert.Equal(Path.Combine(LocalData, "XbdmBridge"), RootLine(found.Out));
        Assert.Contains("still in the source checkout: " + checkout, found.Out);
        Assert.DoesNotContain(recording, found.Out);
        Assert.Equal("synthetic", File.ReadAllText(recording));
        Assert.DoesNotContain("source checkout", RunIn(Root, app, "--root", checkout, "recordings").Out);
    }

    [Fact]
    public void ExplicitRootOverridesTheSavedChoiceAndIsRelativeToTheCurrentFolder()
    {
        string elsewhere = Directory.CreateDirectory(Path.Combine(Root, "elsewhere")).FullName;
        Assert.Equal(elsewhere, RootLine(RunIn(elsewhere, AppFolder, "--root", ".", "recordings").Out));
        Assert.Equal(Path.Combine(elsewhere, "sub"), RootLine(RunIn(elsewhere, AppFolder, "--root", "sub", "recordings").Out));
    }

    [Fact]
    public void UnreadableSettingsFailWithoutRootButHelpAndRootStillWork()
    {
        string app = Directory.CreateDirectory(Path.Combine(Root, "broken-app")).FullName;
        File.WriteAllText(Path.Combine(app, ResearchStorage.SettingsName), "{");

        var failed = RunIn(Root, app, "recordings");
        Assert.Equal(1, failed.Code);
        Assert.Contains(Path.Combine(app, ResearchStorage.SettingsName), failed.Err);
        Assert.Contains("--root", failed.Err);
        Assert.Equal(0, RunIn(Root, app, "--help").Code);
        Assert.Equal(0, RunIn(Root, app, "--root", Root, "recordings").Code);
    }

    /// <summary>A finalized proxy journal with one investigation and one 3-byte download, copied into captures-local.</summary>
    private string DownloadJournal()
    {
        using var journal = new ProxyTestJournal();
        var investigation = Guid.NewGuid();
        journal.Send(false, "201- connected\r\n"u8);
        journal.Mark(GuidedActivity.StartMarker(investigation, "Fetch demo file"));
        journal.Send(true, "getfile name=Hdd:\\demo.bin\r\n"u8);
        journal.Send(false, FileDownloadFrame([1, 2, 3]));
        journal.Mark(GuidedActivity.EndMarker(investigation));
        journal.Close();
        Directory.CreateDirectory(Captures);
        string copy = Path.Combine(Captures, Path.GetFileName(journal.Path));
        File.Copy(journal.Path, copy);
        return copy;
    }

    private string ProxyArchive()
    {
        using var journal = new ProxyTestJournal();
        journal.Send(false, "201- connected\r\n"u8);
        journal.Send(true, "dmversion\r\n"u8);
        journal.Send(false, "200- 2.0.21256.3\r\n"u8);
        journal.Close();
        Directory.CreateDirectory(Sessions);
        string path = Path.Combine(Sessions, "proxy-archive.json");
        journal.SaveLegacy(path);
        return path;
    }

    [Fact]
    public void HelpListsEveryCommand()
    {
        var (code, output, error) = Run("--help");
        Assert.Equal(0, code);
        Assert.Empty(error);
        foreach (var command in CliCommands.All) Assert.Contains(command.Usage, output);
        Assert.Contains("--root FOLDER", output);
        Assert.Contains("retain-getfile", output);
    }

    [Fact]
    public void JsonDiscoveryAndEventPagesPreserveScopeNumbersAndKeepRawBytesOptIn()
    {
        string journal = DownloadJournal();
        using var catalog = JsonDocument.Parse(Run("recordings", "--search", "proxy", "--json").Out);
        var recording = Assert.Single(catalog.RootElement.GetProperty("rows").EnumerateArray());
        Assert.Equal(journal, recording.GetProperty("path").GetString());
        using var activity = JsonDocument.Parse(Run("activity", journal, "--investigation", "1", "--json").Out);
        var report = activity.RootElement;
        Assert.Equal(1, report.GetProperty("selected").GetInt32());
        Assert.Equal("Fetch demo file", report.GetProperty("investigations")[1].GetProperty("name").GetString());
        Assert.Equal(1, report.GetProperty("summary").GetProperty("decoded").GetProperty("requests").GetInt32());
        Assert.True(report.GetProperty("coverage").GetProperty("complete").GetBoolean());
        using var events = JsonDocument.Parse(Run("events", journal, "--kind", "raw", "--take", "1", "--json").Out);
        var root = events.RootElement;
        Assert.Equal(report.GetProperty("session").GetString(), root.GetProperty("session").GetString());
        Assert.Equal(1, root.GetProperty("page").GetProperty("nextSkip").GetInt32());
        var first = root.GetProperty("rows")[0];
        Assert.Equal("console-to-client", first.GetProperty("direction").GetString());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("hex").ValueKind);
        using var detailed = JsonDocument.Parse(Run("events", journal, "--kind", "raw", "--take", "1", "--json", "--detail").Out);
        Assert.Equal(Convert.ToHexString("201- connected\r\n"u8),
            detailed.RootElement.GetProperty("rows")[0].GetProperty("hex").GetString());
    }

    [Fact]
    public void EventRangeUsesTransactionCoordinatesAcrossChunksWithoutIncludingAdjacentCommands()
    {
        using var journal = new ProxyTestJournal();
        journal.Send(false, "201- connected\r\n"u8);
        journal.Send(true, "dbgname\r\ndmver"u8);
        journal.Send(true, "sion\r\nbye\r\n"u8);
        journal.Send(false, "200- demo\r\n200- build\r\n200- OK\r\n"u8);
        journal.Close();
        using var transactions = JsonDocument.Parse(Run("transactions", journal.Path, "--command", "dmversion", "--json").Out);
        var row = transactions.RootElement.GetProperty("rows")[0];
        var request = row.GetProperty("request");
        string id = row.GetProperty("connection").GetString()!;
        var result = Run("events", journal.Path, "--json", "--connection", id, "--direction", "client-to-console",
            "--offset", request.GetProperty("offset").GetRawText(), "--length", request.GetProperty("bytes").GetRawText());
        Assert.Equal(0, result.Code);
        using var document = JsonDocument.Parse(result.Out);
        var range = document.RootElement;
        Assert.Equal(Convert.ToHexString("dmversion\r\n"u8), range.GetProperty("hex").GetString());
        var sources = range.GetProperty("sources");
        Assert.Equal(2, sources.GetArrayLength());
        Assert.Equal(request.GetProperty("sequence").GetInt64(), sources[0].GetProperty("sequence").GetInt64());
        Assert.Equal(request.GetProperty("endSequence").GetInt64(), sources[1].GetProperty("sequence").GetInt64());
        var response = row.GetProperty("response");
        using var reply = JsonDocument.Parse(Run("events", journal.Path, "--json", "--connection", id, "--direction", "console-to-client",
            "--offset", response.GetProperty("offset").GetRawText(), "--length", response.GetProperty("bytes").GetRawText()).Out);
        Assert.Equal(Convert.ToHexString("200- build\r\n"u8), reply.RootElement.GetProperty("hex").GetString());
        foreach (var (offset, length) in new[] { ("0", "65537"), ("9223372036854775807", "1"), ("0", "100") })
        {
            var failed = Run("events", journal.Path, "--json", "--connection", id, "--direction", "client-to-console",
                "--offset", offset, "--length", length);
            Assert.Equal(1, failed.Code);
            Assert.Empty(failed.Out);
        }
    }

    [Fact]
    public void TransactionQueryFiltersBeforePagingAndPreservesSharedEventOffsets()
    {
        using var journal = new ProxyTestJournal();
        journal.Send(false, "201- connected\r\n"u8);
        var id = Guid.NewGuid();
        journal.Mark(GuidedActivity.StartMarker(id, "Change value"));
        journal.Send(true, "getmem addr=0x1000 length=4\r\nsetmem addr=0x1000 data=DEADBEEF\r\nsetmem addr=0x1002 data=ABCD\r\n"u8);
        journal.Mark(GuidedActivity.EndMarker(id));
        journal.Send(false, "202- data\r\n01020304\r\n.\r\n200- OK\r\n200- OK\r\n"u8);
        journal.Send(true, "setmem addr=0x1000 data=DEADBEEF\r\n"u8);
        journal.Send(false, "200- OK\r\n"u8);
        journal.Close();
        var source = ProxyDiscovery.Inspect(journal.Path).Rows;
        var result = Run("transactions", journal.Path, "--json", "--investigation", "1",
            "--connection", source[0].Connection.ToString(), "--status", "200", "--argument", "DATA",
            "--address", "0x1003", "--take", "1");
        Assert.Equal(0, result.Code);
        Assert.Empty(result.Err);
        using var document = JsonDocument.Parse(result.Out);
        var root = document.RootElement;
        Assert.Equal("xbdmbridge.transactions.v1", root.GetProperty("schema").GetString());
        Assert.True(root.GetProperty("coverage").GetProperty("complete").GetBoolean());
        var page = root.GetProperty("page");
        Assert.Equal(2, page.GetProperty("matchingCount").GetInt32());
        Assert.Equal(1, page.GetProperty("nextSkip").GetInt32());
        var row = Assert.Single(root.GetProperty("rows").EnumerateArray());
        Assert.Equal(source[1].RequestSequence, row.GetProperty("request").GetProperty("sequence").GetInt64());
        Assert.Equal(source[1].RequestOffset, row.GetProperty("request").GetProperty("offset").GetInt64());
        Assert.Equal(source[1].ResponseOffset, row.GetProperty("response").GetProperty("offset").GetInt64());
        Assert.Contains("0 match", Run("transactions", journal.Path, "--address", "0x1004").Out);
        Assert.Contains("1 of 1", Run("transactions", journal.Path, "--argument", "data=ABCD").Out);
        Assert.Contains("0 match", Run("transactions", journal.Path, "--connection", Guid.NewGuid().ToString()).Out);
    }

    [Fact]
    public void AddressQueryCoversOverlappingReadsAndWritesWithoutWrappingAtTheAddressLimit()
    {
        using var journal = new ProxyTestJournal();
        journal.Send(false, "201- connected\r\n"u8);
        journal.Send(true, "getmem addr=0xfffffffc length=4\r\ngetmemex addr=0xffffffff length=1\r\n"u8);
        journal.Send(true, "setmem addr=0xffffffff data=ABCD\r\nsetmem addr=0xfffffffe data=ABCD\r\n"u8);
        journal.Send(false, "202- data\r\n01020304\r\n.\r\n400- error\r\n400- error\r\n200- OK\r\n"u8);
        journal.Close();
        var result = Run("transactions", journal.Path, "--address", "4294967295", "--skip", "1", "--take", "2", "--json");
        Assert.Equal(0, result.Code);
        using var document = JsonDocument.Parse(result.Out);
        var root = document.RootElement;
        Assert.Equal(3, root.GetProperty("page").GetProperty("matchingCount").GetInt32());
        Assert.Equal(JsonValueKind.Null, root.GetProperty("page").GetProperty("nextSkip").ValueKind);
        Assert.Equal(1, root.GetProperty("coverage").GetProperty("unparsedRequests").GetInt32());
        Assert.Equal(new[] { "getmemex", "setmem" },
            root.GetProperty("rows").EnumerateArray().Select(row => row.GetProperty("command").GetString()));
        Assert.Contains("0 match", Run("transactions", journal.Path, "--address", "0").Out);
    }

    [Fact]
    public void TransactionQuerySearchesBeyondPreviewAndReportsIncompleteEvidence()
    {
        using var journal = new ProxyTestJournal();
        journal.Send(false, "201- connected\r\n"u8);
        string request = "rename name=" + new string('x', 1100) + " newname=\"Hdd:\\New File.bin\"\r\n";
        journal.Send(true, Encoding.ASCII.GetBytes(request));
        journal.Send(false, Encoding.ASCII.GetBytes("200- " + new string('a', 1200) + "\r\n"));
        journal.Send(true, "delete name=one name=two\r\ngetfile name=other\r\n"u8);
        journal.Send(false, "400- error\r\n203- binary\r\n"u8);
        journal.Close();
        var result = Run("transactions", journal.Path, "--path", "new file", "--json");
        Assert.Equal(0, result.Code);
        using var document = JsonDocument.Parse(result.Out);
        var root = document.RootElement;
        var row = Assert.Single(root.GetProperty("rows").EnumerateArray());
        Assert.True(row.GetProperty("request").GetProperty("previewTruncated").GetBoolean());
        Assert.True(row.GetProperty("response").GetProperty("previewTruncated").GetBoolean());
        var coverage = root.GetProperty("coverage");
        Assert.False(coverage.GetProperty("complete").GetBoolean());
        Assert.Equal(1, coverage.GetProperty("unparsedRequests").GetInt32());
        Assert.Equal(1, coverage.GetProperty("unresolvedRequests").GetInt32());
        Assert.Contains("unresolved_requests", root.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()));
    }

    [Fact]
    public void TransactionQueryRejectsInvalidFiltersAndMarksPartialDownloads()
    {
        string path = DownloadJournal();
        foreach (var (option, value) in new[] { ("--address", "0x100000000"), ("--status", "1000"),
            ("--argument", "=value"), ("--investigation", "2"), ("--connection", "bad"), ("--path", "") })
        {
            var failure = Run("transactions", path, "--json", option, value);
            Assert.Equal(1, failure.Code);
            Assert.Empty(failure.Out);
            Assert.NotEmpty(failure.Err);
        }
        using var journal = new ProxyTestJournal();
        journal.Send(false, "201- connected\r\n"u8);
        journal.Send(true, "getfile name=Hdd:\\demo.bin\r\n"u8);
        journal.Send(false, FileDownloadFrame([1, 2, 3])[..^1]);
        journal.Close();
        using var document = JsonDocument.Parse(Run("transactions", journal.Path, "--json").Out);
        var root = document.RootElement;
        Assert.False(root.GetProperty("coverage").GetProperty("complete").GetBoolean());
        var row = Assert.Single(root.GetProperty("rows").EnumerateArray());
        Assert.Equal("0102", row.GetProperty("binaryPreviewHex").GetString());
        Assert.Equal("Unresolved: stream ended", row.GetProperty("outcome").GetString());
    }

    [Fact]
    public void RecordingsListsJournalsAndArchivesAndFilters()
    {
        string journal = DownloadJournal();
        var practice = Run("practice");
        Assert.Equal(0, practice.Code);
        Assert.Contains("practice-v1-", practice.Out);

        var all = Run("recordings");
        Assert.Equal(0, all.Code);
        Assert.Contains(journal, all.Out);
        Assert.Contains("Practice recording", all.Out);

        var filtered = Run("recordings", "--search", "practice");
        Assert.DoesNotContain(journal, filtered.Out);
        Assert.Contains("Practice recording", filtered.Out);

        Assert.Contains("No recordings", Run("--root", Path.Combine(Root, "empty"), "recordings").Out);
    }

    [Fact]
    public void OverviewAndActivityDescribeTheRecording()
    {
        string journal = DownloadJournal();

        var overview = Run("overview", journal);
        Assert.Equal(0, overview.Code);
        Assert.Contains("Proxy recording from a real console", overview.Out);
        Assert.Contains("Complete recording; no gaps", overview.Out);

        var activity = Run("activity", journal);
        Assert.Equal(0, activity.Code);
        Assert.Contains("1 named investigation", activity.Out);
        Assert.Contains("[1] Fetch demo file", activity.Out);

        var investigation = Run("activity", journal, "--investigation", "1");
        Assert.Equal(0, investigation.Code);
        Assert.Contains("*[1] Fetch demo file", investigation.Out);

        var outOfRange = Run("activity", journal, "--investigation", "2");
        Assert.Equal(1, outOfRange.Code);
        Assert.Contains("Usage: activity", outOfRange.Err);
    }

    [Fact]
    public void AnalyzeCountsCommandsAndExportsCoverageOnce()
    {
        string journal = DownloadJournal();
        string coverage = Path.Combine(Root, "coverage.json");

        var analyze = Run("analyze", journal, "--coverage", coverage);
        Assert.Equal(0, analyze.Code);
        Assert.Contains("getfile", analyze.Out);
        Assert.Contains("Aggregate coverage exported", analyze.Out);
        Assert.Contains("xbdmbridge-proxy-coverage", File.ReadAllText(coverage));

        var again = Run("analyze", journal, "--coverage", coverage);
        Assert.Equal(1, again.Code);
        Assert.Contains("Command analysis failed", again.Err);

        Assert.Equal(1, Run("analyze", journal, "--coverage", Path.Combine(Root, "coverage.txt")).Code);
    }

    [Fact]
    public void TransactionsAndEventsPageAndFilter()
    {
        string journal = DownloadJournal();

        var transactions = Run("transactions", journal);
        Assert.Equal(0, transactions.Code);
        Assert.Contains("Transactions 1–1 of 1", transactions.Out);
        Assert.Contains("getfile", transactions.Out);
        Assert.Contains("0 match", Run("transactions", journal, "--command", "dmversion").Out);

        var events = Run("events", journal, "--take", "2");
        Assert.Equal(0, events.Code);
        Assert.Contains("Events 1–2 of", events.Out);

        var detail = Run("events", journal, "--kind", "raw", "--take", "1", "--detail");
        Assert.Equal(0, detail.Code);
        Assert.Contains("00000000", detail.Out);

        var badConnection = Run("events", journal, "--connection", "not-a-guid");
        Assert.Equal(1, badConnection.Code);
        Assert.Contains("Cannot browse events", badConnection.Err);
    }

    [Fact]
    public void TimelineShowsArchiveEventsAndNotesWithoutControlCharacters()
    {
        string archive = ProxyArchive();

        var saved = Run("note", archive, "1", "check\u001b[31m this");
        Assert.Equal(0, saved.Code);
        Assert.Contains("Local note saved.", saved.Out);
        Assert.True(Directory.Exists(Path.Combine(Root, "data", "session-annotations")));

        var notes = Run("notes", archive);
        Assert.Contains("check?[31m this", notes.Out);
        Assert.DoesNotContain('\u001b', notes.Out);

        var timeline = Run("timeline", archive, "--search", "check");
        Assert.Equal(0, timeline.Code);
        Assert.Contains("XBDM proxy · Portable archive", timeline.Out);
        Assert.Contains("1 local notes", timeline.Out);
        Assert.Contains("Events 1–1 of 1", timeline.Out);

        // Proxy archives have no logical transactions in this view; the transactions command decodes them.
        Assert.Contains("No transactions on this page; 0 match.", Run("timeline", archive, "--transactions").Out);
        Run("practice");
        string practice = Assert.Single(Directory.GetFiles(Sessions, "practice-v1-*.json"));
        var transactions = Run("timeline", practice, "--transactions");
        Assert.Equal(0, transactions.Code);
        Assert.Contains("Practice recording", transactions.Out);
        Assert.Matches(@"Transactions 1–\d+ of \d+", transactions.Out);

        Assert.Contains("Local note cleared.", Run("note", archive, "1", "").Out);
        Assert.Contains("No local notes", Run("notes", archive).Out);
        Assert.Equal(1, Run("note", archive, "999", "x").Code);
    }

    [Fact]
    public void CommandReferenceSearchesAndExplains()
    {
        var commands = Run("commands", "dmversion");
        Assert.Equal(0, commands.Code);
        Assert.Contains("dmversion", commands.Out);

        var explain = Run("explain", "dmversion");
        Assert.Equal(0, explain.Code);
        Assert.Contains("Reply:", explain.Out);
        Assert.Contains("Sources: XBDM · HrGetDebuggerVersion", explain.Out);
        Assert.DoesNotContain("E-025", explain.Out);
        Assert.Contains("XDRPC", Run("commands", "rpc").Out);
        Assert.Contains("Reviewed request shape: JRPC2 ver=2 type=13",
            Run("explain", "consolefeatures ver=2 type=13 params=\"A\\0\\A\\4\\\"").Out);
        Assert.Contains("DEBUGGING", Run("explain", "consolefeatures").Out);
    }

    [Fact]
    public void FileRequestsSaveOnceAndExportAfterConfirmation()
    {
        string journal = DownloadJournal();
        long sequence = Assert.Single(FileTransferExplorer.BrowseLifecycle(journal).Rows).RequestSequence;
        string seq = sequence.ToString(System.Globalization.CultureInfo.InvariantCulture);

        var before = Run("file-requests", journal);
        Assert.Equal(0, before.Code);
        Assert.Contains("Hdd:\\demo.bin", before.Out);
        Assert.Contains("Not saved · can be saved", before.Out);

        var save = Run("save-file", journal, seq);
        Assert.Equal(0, save.Code);
        Assert.Contains("Saved 3 of 3 bytes locally", save.Out);
        Assert.Contains("A saved copy already exists.", Run("save-file", journal, seq).Out);
        Assert.Contains("Saved locally", Run("file-requests", journal).Out);
        Assert.Equal(1, Run("save-file", journal, "0").Code);

        var retained = Run("retained-files", "--detail");
        Assert.Equal(0, retained.Code);
        var row = Assert.Single(RetainedFileCatalog.Browse(Path.Combine(Captures, "retained-downloads")).Rows);
        Assert.Contains(row.ArtifactId.ToString("N"), retained.Out);
        Assert.Contains(row.Sha256, retained.Out);

        string destination = Path.Combine(Root, "export.bin");
        var refused = Run("export-retained", row.ArtifactId.ToString("N"), destination);
        Assert.Equal(1, refused.Code);
        Assert.Contains("--confirm-private", refused.Err);
        Assert.False(File.Exists(destination));

        Assert.Equal(0, Run("export-retained", row.ArtifactId.ToString("N"), destination, "--confirm-private").Code);
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(destination));
        Assert.Equal(1, Run("export-retained", row.ArtifactId.ToString("N"), destination, "--confirm-private").Code);
    }

    [Fact]
    public void RetainAllRunsTheAutomaticPass()
    {
        string journal = DownloadJournal();
        var first = Run("retain-all", journal);
        Assert.Equal(0, first.Code);
        Assert.Contains("1 new, 0 already saved", first.Out);
        Assert.Contains("0 new, 1 already saved", Run("retain-all", journal).Out);
    }

    [Fact]
    public void RetainAllReturnsFailureForAnUnreadableJournal()
    {
        string journal = Path.Combine(Root, "invalid.jsonl");
        File.WriteAllText(journal, "{}\n");
        var result = Run("retain-all", journal);
        Assert.Equal(1, result.Code);
        Assert.Contains("1 failed", result.Out);
    }

    [Fact]
    public void RetainAllReportsAnIncompleteScanWhenTheFooterIsMissing()
    {
        string journal = DownloadJournal();
        File.WriteAllLines(journal, File.ReadAllLines(journal)[..^1]);
        var result = Run("retain-all", journal);
        Assert.Equal(1, result.Code);
        Assert.Contains("Journal is not finalized", result.Out);
    }

    [Fact]
    public void ExportArchiveNeedsConfirmationOnlyForProxyEvidence()
    {
        string archive = ProxyArchive();
        string destination = Path.Combine(Root, "copy.json");

        var refused = Run("export-archive", archive, destination);
        Assert.Equal(1, refused.Code);
        Assert.Contains("not redacted", refused.Err);
        Assert.False(File.Exists(destination));

        Assert.Equal(0, Run("export-archive", archive, destination, "--confirm-private").Code);
        Assert.Equal(SessionArchive.Load(archive).Entries.Count, SessionArchive.Load(destination).Entries.Count);
        Assert.Equal(1, Run("export-archive", archive, destination, "--confirm-private").Code);

        Run("practice");
        string practice = Assert.Single(Directory.GetFiles(Sessions, "practice-v1-*.json"));
        Assert.Equal(0, Run("export-archive", practice, Path.Combine(Root, "practice-copy.json")).Code);
    }

    [Fact]
    public void LinuxCreatesPrivateDataAndExportsUnderANewRoot()
    {
        if (!OperatingSystem.IsLinux()) return;

        string folder = Path.Combine(Root, "private");
        Assert.Equal(0, Run("storage", "set", AppFolder, "custom", folder).Code);
        Assert.Equal(0, Run("practice").Code);
        string archive = Assert.Single(Directory.GetFiles(Path.Combine(folder, "sessions-local")));
        Assert.Equal(0, Run("note", archive, "0", "Synthetic note").Code);
        Assert.Equal(0, Run("export-archive", archive, "copy.json").Code);
        var journal = DownloadJournal();
        Assert.Equal(0, Run("retain-all", journal).Code);
        var row = Assert.Single(RetainedFileCatalog.Browse(Path.Combine(folder, "captures-local", "retained-downloads")).Rows);
        Assert.Equal(0, Run("export-retained", row.ArtifactId.ToString("N"), "copy.bin", "--confirm-private").Code);
        Assert.Equal(0, Run("analyze", journal, "--coverage", "coverage.json").Code);

        const UnixFileMode fileMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        const UnixFileMode directoryMode = fileMode | UnixFileMode.UserExecute;
        Assert.Equal(directoryMode, File.GetUnixFileMode(folder));
        foreach (string directory in Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories))
            Assert.Equal(directoryMode, File.GetUnixFileMode(directory));
        foreach (string file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            Assert.Equal(fileMode, File.GetUnixFileMode(file));
        Assert.Equal(fileMode, File.GetUnixFileMode(Path.Combine(AppFolder, ResearchStorage.SettingsName)));
        foreach (string file in new[] { "copy.json", "copy.bin", "coverage.json" })
            Assert.Equal(fileMode, File.GetUnixFileMode(Path.Combine(Root, file)));
    }

    [Fact]
    public void StorageShowsAndSavesTheDesktopChoice()
    {
        string app = Directory.CreateDirectory(Path.Combine(Root, "app")).FullName;

        var show = Run("storage", "show", app);
        Assert.Equal(0, show.Code);
        Assert.Contains("Saved choice: Default", show.Out);
        Assert.Contains(Path.Combine(LocalData, "XbdmBridge"), show.Out);

        Assert.Contains(Path.Combine(app, "research-data"), Run("storage", "set", app, "portable").Out);
        Assert.Contains("Saved choice: Portable", Run("storage", "show", app).Out);

        string custom = Path.Combine(Root, "custom");
        Assert.Equal(0, Run("storage", "set", app, "custom", custom).Code);
        Assert.Contains(custom, Run("storage", "show", app).Out);

        Assert.Equal(1, Run("storage", "set", app, "custom").Code);
        Assert.Equal(1, Run("storage", "show", Path.Combine(Root, "missing")).Code);
    }

    [Fact]
    public void ArgumentsAndFailuresAreReported()
    {
        var unknown = Run("overview", "x.jsonl", "--bogus");
        Assert.Equal(1, unknown.Code);
        Assert.Contains("Unknown option --bogus", unknown.Err);
        Assert.Contains("Usage: overview RECORDING", unknown.Err);

        Assert.Contains("Invalid --root", Run("--root", "a", "--root", "b", "recordings").Err);

        var missing = Run("overview", Path.Combine(Root, "missing.jsonl"));
        Assert.Equal(1, missing.Code);
        Assert.Contains("Cannot open recording", missing.Err);
        Assert.Empty(missing.Out);
    }

    [Fact]
    public void RootOptionSelectsAnotherResearchFolder()
    {
        string journal = DownloadJournal();
        string other = Directory.CreateDirectory(Path.Combine(Root, "elsewhere")).FullName;
        string plainApp = Directory.CreateDirectory(Path.Combine(Root, "plain-app")).FullName;

        var result = RunIn(other, plainApp, "recordings", "--root", Root);
        Assert.Equal(0, result.Code);
        Assert.Contains(journal, result.Out);
    }

    [Theory]
    [InlineData("plain text", "plain text")]
    [InlineData("a\u001bb\u0007c", "a?b?c")]
    [InlineData("x‮y⁦z", "x?y?z")]
    public void SafeReplacesControlAndDirectionCharacters(string input, string expected) =>
        Assert.Equal(expected, CliContext.Safe(input));
}
