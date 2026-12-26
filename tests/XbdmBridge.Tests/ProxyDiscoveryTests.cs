using System.Text;
using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;
using static XbdmBridge.Tests.ProxyTestJournal;
using Journal = XbdmBridge.Tests.ProxyTestJournal;

namespace XbdmBridge.Tests;

public sealed class ProxyDiscoveryTests
{
    [Fact]
    public void FragmentedAndCoalescedFramesAreDecodedWithoutPayloadConfusion()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "getm"u8);
        mock.Send(true, "emex addr=0x82000000 length=4\r\nmodules\r\n"u8);
        mock.Send(false, "203- binary response follows\r\n"u8);
        mock.Send(false, [4]);
        mock.Send(false, [128, 13, 10, 46, 255]);
        mock.Send(false, "202- multiline response follows\r\nname=\"demo\"\r\n.\r\n"u8);
        var report = mock.Finish();
        Assert.True(report.Journal.Finalized);
        Assert.Equal(0L, report.Journal.LostEvents);
        Assert.Equal(0L, report.UnconfirmedForwardBytes);
        Assert.Equal(0, report.UnsupportedStreams);
        Assert.Equal(new ProxyCommandSummary("getmemex", 1, 1, 0, 0, 4), report.Commands.Single(c => c.Command == "getmemex"));
        Assert.Equal(1L, report.Commands.Single(c => c.Command == "modules").Complete);
    }

    [Fact]
    public void EmptyMemoryReadFileDownloadErrorAndNotificationsRemainDistinct()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "getmemex addr=0 length=4\r\n"u8);
        mock.Send(false, "203- binary response follows\r\n"u8);
        mock.Send(false, [0, 128]);
        mock.Send(true, "getfile name=Hdd:\\demo\r\n"u8);
        mock.Send(false, "203- binary response follows\r\n"u8);
        mock.Send(false, [3, 0, 0, 0, 0, 13, 10]);
        mock.Send(true, "xexfield module=demo field=0x10100\r\n"u8);
        mock.Send(false, "437- \r\n"u8);
        mock.Send(true, "notify reverse\r\n"u8);
        mock.Send(false, "205- now a notification channel\r\nexecution start\r\n"u8);
        var report = mock.Finish();
        Assert.Equal(0, report.UnsupportedStreams);
        Assert.Equal(1L, report.Notifications);
        Assert.Equal(0L, report.Commands.Single(c => c.Command == "getmemex").PayloadBytes);
        Assert.Equal(3L, report.Commands.Single(c => c.Command == "getfile").PayloadBytes);
        Assert.Equal(1L, report.Commands.Single(c => c.Command == "xexfield").Errors);
        Assert.Equal(1L, report.Commands.Single(c => c.Command == "notify").Complete);
    }

    // Synthetic exchange in the documented shape; not a recording from a development kit.
    [Fact]
    public void DevelopmentKitStyleSessionDecodes()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "consoletype\r\n"u8);
        mock.Send(false, "200- devkit\r\n"u8);
        mock.Send(true, "altaddr\r\n"u8);
        mock.Send(false, "200- addr=0xc0a80115\r\n"u8);
        mock.Send(true, "debugger connect port=0x1234 name=\"PC\" user=\"dev\"\r\n"u8);
        mock.Send(false, "200- OK\r\n"u8);
        mock.Send(true, "notify reconnectport=4660 reverse\r\n"u8);
        mock.Send(false, "205- now a notification channel\r\nexecution started\r\n"u8);
        var report = mock.Finish();
        Assert.Equal(0, report.UnsupportedStreams);
        Assert.Equal(1L, report.Notifications);
        Assert.All(report.Commands, c => Assert.Equal((1L, 0L), (c.Complete, c.Errors)));
        Assert.Equal(4, report.Commands.Count);
        Assert.Contains("kind of console", CommandReference.Meaning("consoletype"));
        Assert.Contains("title", CommandReference.Meaning("altaddr"));
    }

    [Fact]
    public void UnfinishedRequestLinksToTheFirstFragmentWithoutInventingACommand()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "dbgname\r\n"u8);
        mock.Send(false, "200- hello\r\n"u8);
        mock.Send(true, "dbg"u8);
        mock.Send(true, "na"u8);
        var report = mock.Finish();
        Assert.Equal(1, report.UnsupportedStreams);
        var stop = Assert.Single(report.DecoderStops);
        var fragment = Assert.Single(ProxyRawEvents.Browse(mock.Path, new(FirstSequence: stop.SourceSequence,
            LastSequence: stop.SourceSequence)).Rows).Entry;
        Assert.Equal(Convert.ToHexString("dbg"u8), fragment.Hex);
        Assert.Equal(stop.Connection, fragment.Connection);
        Assert.Equal(new ProxyCommandSummary("dbgname", 1, 1, 0, 0, 0), Assert.Single(report.Commands));
        Assert.Single(ProxyDiscovery.Inspect(mock.Path).Rows);
    }

    [Fact]
    public void UnfinishedResponseLinksToTheFirstFragmentAndKeepsThePendingRequest()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "dbgname\r\n"u8);
        mock.Send(false, "200-"u8);
        mock.Send(false, " hello"u8);
        mock.Close();
        var page = ProxyDiscovery.Inspect(mock.Path);
        var row = Assert.Single(page.Rows);
        Assert.Equal("Unresolved: stream ended", row.Outcome);
        Assert.Equal(row.ResponseSequence, Assert.Single(page.Report.DecoderStops).SourceSequence);
    }

    [Fact]
    public void RpcReferenceDoesNotTurnAnUnknownBinaryExchangeIntoAParsedCall()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "rpc version=4\r\n"u8);
        mock.Send(false, "204- send binary data\r\n"u8);
        mock.Send(true, [0, 1, 2, 3]);
        var report = mock.Finish();
        Assert.Equal(1, report.UnsupportedStreams);
        var row = Assert.Single(ProxyDiscovery.Inspect(mock.Path).Rows);
        Assert.Equal("Unresolved: unsupported framing", row.Outcome);
        Assert.Contains("XDRPC", CommandReference.FindForProxyRequest(row.Command, row.RequestPreview, row.RequestBytes)!.Meaning);
    }

    [Fact]
    public void UnknownBinaryDoesNotResynchronizeOnFakeStatusInPayload()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "screenshot\r\n"u8);
        mock.Send(false, "203- binary response follows\r\n"u8);
        mock.Send(false, "200- fake\r\n"u8);
        mock.Send(true, "modules\r\n"u8);
        var report = mock.Finish();
        Assert.Equal(1, report.UnsupportedStreams);
        Assert.Equal(new ProxyCommandSummary("screenshot", 1, 0, 0, 1, 0), Assert.Single(report.Commands));

        var stop = Assert.Single(report.DecoderStops);
        string legacy = Path.Combine(mock.DirectoryPath, "legacy.json");
        mock.SaveLegacy(legacy);
        Assert.Equal(stop, Assert.Single(ProxyDiscovery.Analyze(legacy).DecoderStops));
        foreach (var path in new[] { mock.Path, legacy })
        {
            byte[] before = File.ReadAllBytes(path);
            var page = ProxyRawEvents.Browse(path, new(Connection: stop.Connection.ToString(),
                FirstSequence: stop.SourceSequence, LastSequence: stop.SourceSequence));
            var source = Assert.Single(page.Rows).Entry;
            Assert.Equal(stop.Connection, source.Connection);
            Assert.Equal(stop.SourceSequence, source.Sequence);
            Assert.Equal("raw", source.Kind);
            Assert.Equal(Convert.ToHexString("200- fake\r\n"u8), source.Hex);
            Assert.Equal(before, File.ReadAllBytes(path));
        }
    }

    [Fact]
    public void DecoderStopsWithoutTransactionsAreBoundedAndCounted()
    {
        var directory = Directory.CreateTempSubdirectory("xbdmbridge-decoder-stops-");
        var capture = new ResearchCapture(new TransportLimits(), directory.FullName);
        var expected = new List<ProxyDecoderStop>();
        try
        {
            Assert.True(capture.Event(default, "proxy-session"));
            for (int i = 0; i < ProxyDiscovery.MaxDecoderStops + 2; i++)
            {
                var connection = ConnectionId.New();
                Assert.True(capture.Event(connection, "connected"));
                long sequence = capture.Usage.Events;
                Assert.True(capture.Raw(connection, TrafficDirection.SimulatorToClient, 0, "bad greeting\r\n"u8));
                if (i < ProxyDiscovery.MaxDecoderStops)
                    expected.Add(new(connection, sequence));
                Assert.True(capture.Event(connection, "closed"));
            }
            capture.CompleteJournal();
            var report = ProxyDiscovery.Analyze(capture.Usage.JournalPath!);
            Assert.Empty(report.Commands);
            Assert.Equal(ProxyDiscovery.MaxDecoderStops + 2, report.UnsupportedStreams);
            Assert.Equal(expected.ToArray(), report.DecoderStops.ToArray());
        }
        finally
        {
            capture.CompleteJournal();
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void MissingFooterAndTrailingPartialRecordAreReported()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "getmemex addr=0 length=4\r\n"u8);
        mock.Send(false, "203- binary response follows\r\n"u8);
        mock.Send(false, [4, 128, 1]);
        mock.Close();
        string truncated = Path.Combine(mock.DirectoryPath, "truncated.jsonl");
        File.WriteAllLines(truncated, File.ReadLines(mock.Path).SkipLast(1));
        File.AppendAllText(truncated, "{\"Sequence\":");
        var report = ProxyDiscovery.Analyze(truncated);
        Assert.False(report.Journal.Finalized);
        Assert.Null(report.Journal.LostEvents);
        Assert.True(report.Journal.TrailingPartialRecord);
        Assert.Equal(1L, Assert.Single(report.Commands).Unresolved);
    }

    [Fact]
    public void ReaderRejectsTamperedFooterAndOversizedLine()
    {
        using var mock = new Journal();
        mock.Close();
        string bad = Path.Combine(mock.DirectoryPath, "bad.jsonl");
        var lines = File.ReadAllLines(mock.Path);
        lines[^1] = lines[^1].Replace("\"rawBytes\":0", "\"rawBytes\":99", StringComparison.Ordinal);
        File.WriteAllLines(bad, lines);
        Assert.Throws<InvalidDataException>(() => ProxyJournalReader.Read(bad));
        File.WriteAllText(bad, new string('a', 131073));
        Assert.Throws<InvalidDataException>(() => ProxyJournalReader.Read(bad));
    }

    [Fact]
    public void ReaderRejectsDiscontinuousRawOffsets()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Close();
        string bad = Path.Combine(mock.DirectoryPath, "bad.jsonl");
        File.WriteAllText(bad, File.ReadAllText(mock.Path).Replace("\"Offset\":0", "\"Offset\":1", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => ProxyJournalReader.Read(bad));
    }

    [Fact]
    public void DiscoveryRejectsForwardRecordsBeyondObservedBytes()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Close();
        string bad = Path.Combine(mock.DirectoryPath, "bad-forward.jsonl");
        File.WriteAllText(bad, File.ReadAllText(mock.Path).Replace("offset=0; length=16", "offset=0; length=17", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => ProxyDiscovery.Analyze(bad));
    }

    [Fact]
    public void InspectionPreservesOffsetsAcrossFragmentsAndMarkerChanges()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Mark("Module Explorer");
        mock.Send(true, "mod"u8);
        mock.Mark("Next action");
        mock.Send(true, "ules\r\ndbgname\r\n"u8);
        mock.Send(false, "202- multiline response follows\r\nname=\"demo\"\r\n.\r\n200- demo\r\n"u8);
        mock.Close();
        var page = ProxyDiscovery.Inspect(mock.Path, marker: "Module Explorer");
        var row = Assert.Single(page.Rows);
        Assert.Equal("modules", row.Command);
        Assert.Equal("Module Explorer", row.Marker);
        Assert.Equal(0L, row.RequestOffset);
        Assert.Equal(9, row.RequestBytes);
        Assert.True(row.RequestEndSequence > row.RequestSequence);
        Assert.Equal(16L, row.ResponseOffset);
        Assert.Equal("202- multiline response follows\r\nname=\"demo\"\r\n.\r\n".Length, row.ResponseBytes);
        Assert.Equal(202, row.Status);
        Assert.Contains("name=\"demo\"", row.ResponsePreview);
        Assert.Equal(1L, page.MatchingCount);
        var next = Assert.Single(ProxyDiscovery.Inspect(mock.Path, skip: 1, take: 1).Rows);
        Assert.Equal("dbgname", next.Command);
        Assert.Equal(9L, next.RequestOffset);
        Assert.Equal("Next action", next.Marker);
        Assert.Equal(1L, ProxyDiscovery.Inspect(mock.Path, marker: "#" + row.MarkerSequence).MatchingCount);
    }

    [Fact]
    public void InspectionKeepsOnlyPageAndReportsIncompleteBinaryPrefix()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        for (int i = 0; i < 210; i++)
        {
            mock.Send(true, "dbgname\r\n"u8);
            mock.Send(false, "200- demo\r\n"u8);
        }
        mock.Send(true, "getmemex addr=0 length=4\r\n"u8);
        mock.Send(false, "203- binary response follows\r\n"u8);
        mock.Send(false, [4, 128, 1, 2]);
        mock.Close();
        var page = ProxyDiscovery.Inspect(mock.Path, skip: 200);
        Assert.Equal(211L, page.MatchingCount);
        Assert.Equal(11, page.Rows.Count);
        var row = page.Rows[^1];
        Assert.Equal("getmemex", row.Command);
        Assert.Equal("Unresolved: stream ended", row.Outcome);
        Assert.Equal(203, row.Status);
        Assert.Equal(2L, row.PayloadBytes);
        Assert.Equal("0102", row.BinaryPreview);
        Assert.Equal(34L, row.ResponseBytes);
    }

    [Fact]
    public void UnknownResponseDoesNotAttachBytesToLaterPendingRequest()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "screenshot\r\nmodules\r\n"u8);
        mock.Send(false, "203- binary response follows\r\n"u8);
        mock.Close();
        var rows = ProxyDiscovery.Inspect(mock.Path).Rows;
        Assert.Equal(2, rows.Count);
        Assert.Equal(203, rows[0].Status);
        Assert.Null(rows[1].Status);
        Assert.Null(rows[1].ResponseOffset);
        Assert.Equal(0L, rows[1].ResponseBytes);
    }

    [Fact]
    public void LegacyProxyArchiveProducesSameTransactionsAndCounts()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Mark("Module Explorer");
        mock.Send(true, "modules\r\n"u8);
        mock.Send(false, "202- multiline response follows\r\nname=\"demo\"\r\n.\r\n"u8);
        mock.Send(true, "getmemex addr=0 length=2\r\n"u8);
        mock.Send(false, "203- binary response follows\r\n"u8);
        mock.Send(false, [2, 128, 1, 2]);
        mock.Close();
        string legacy = Path.Combine(mock.DirectoryPath, "legacy.json");
        mock.SaveLegacy(legacy);
        var expected = ProxyDiscovery.Inspect(mock.Path);
        var actual = ProxyDiscovery.Inspect(legacy);
        Assert.Equal(expected.Rows.ToArray(), actual.Rows.ToArray());
        Assert.Equal(expected.Report.Commands.ToArray(), actual.Report.Commands.ToArray());
        Assert.Equal(expected.Report.Journal.RawBytes, actual.Report.Journal.RawBytes);
        Assert.Equal(expected.Report.UnconfirmedForwardBytes, actual.Report.UnconfirmedForwardBytes);
        Assert.Equal(0L, actual.Report.Journal.LostEvents);
        Assert.False(actual.Report.Journal.Finalized);
    }

    [Fact]
    public void LegacySnapshotPreservesKnownLossAndUnresolvedRequest()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "modules\r\n"u8);
        mock.Close();
        string legacy = Path.Combine(mock.DirectoryPath, "legacy.json");
        mock.SaveLegacy(legacy);
        File.WriteAllText(legacy, File.ReadAllText(legacy).Replace("\"lostEvents\":0", "\"lostEvents\":12", StringComparison.Ordinal));
        var report = ProxyDiscovery.Analyze(legacy);
        Assert.Equal(12L, report.Journal.LostEvents);
        Assert.False(report.Journal.Finalized);
        Assert.Equal(1L, Assert.Single(report.Commands).Unresolved);
    }

    [Fact]
    public void LegacySimulatorArchiveIsRejected()
    {
        using var mock = new Journal();
        mock.Close();
        string legacy = Path.Combine(mock.DirectoryPath, "legacy.json");
        mock.SaveLegacy(legacy);
        File.WriteAllText(legacy, File.ReadAllText(legacy).Replace("\"proxy-session\"", "\"simulator-session\"", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => ProxyDiscovery.Analyze(legacy));
    }

    [Fact]
    public void LegacyDiscontinuousOffsetsAreRejected()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Close();
        string legacy = Path.Combine(mock.DirectoryPath, "legacy.json");
        mock.SaveLegacy(legacy);
        File.WriteAllText(legacy, File.ReadAllText(legacy).Replace("\"Offset\":0", "\"Offset\":1", StringComparison.Ordinal));
        Assert.Throws<InvalidDataException>(() => ProxyDiscovery.Analyze(legacy));
    }

    [Fact]
    public void ScreenshotMetadataAndPayloadCanSpanReceivesAndShareNextResponse()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "screenshot\r\nmodules\r\n"u8);
        mock.Send(false, "203- binary response follows\r\npitch=0x4 width=1 height=1 format=0x98280186 offsetx=0 offsety=0, "u8);
        mock.Send(false, "framebuffersize=4 sw=1 sh=1 colorspace=0\r\n"u8);
        mock.Send(false, [13, 10]);
        mock.Send(false, new byte[] { 255, 0 }.Concat("202- multiline response follows\r\n.\r\n"u8.ToArray()).ToArray());
        mock.Close();
        var page = ProxyDiscovery.Inspect(mock.Path);
        Assert.Equal(0, page.Report.UnsupportedStreams);
        Assert.Equal(2, page.Rows.Count);
        Assert.Equal(4L, page.Rows[0].PayloadBytes);
        Assert.Equal("0D0AFF00", page.Rows[0].BinaryPreview);
        Assert.Contains("framebuffersize=4", page.Rows[0].ResponsePreview);
        Assert.Equal("modules", page.Rows[1].Command);
        Assert.Equal(page.Rows[0].ResponseOffset + page.Rows[0].ResponseBytes, page.Rows[1].ResponseOffset);
    }

    [Theory]
    [InlineData("pitch=4 width=1 height=1 format=1")]
    [InlineData("pitch=4 width=1 height=1 format=1 framebuffersize=0")]
    [InlineData("pitch=4 width=1 height=1 format=1 framebuffersize=0xffffffff")]
    [InlineData("pitch=4 width=1 height=1 format=1 framebuffersize=4 framebuffersize=8")]
    public void MalformedScreenshotMetadataDoesNotGuessPayloadBoundary(string metadata)
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "screenshot\r\n"u8);
        mock.Send(false, Encoding.ASCII.GetBytes("203- binary response follows\r\n" + metadata + "\r\n"));
        var report = mock.Finish();
        Assert.Equal(1, report.UnsupportedStreams);
        Assert.Equal(1L, Assert.Single(report.Commands).Unresolved);
    }

    [Fact]
    public void ScreenshotTruncationRetainsOnlyObservedPayload()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "screenshot\r\n"u8);
        mock.Send(false, "203- binary response follows\r\npitch=4 width=1 height=1 format=1 framebuffersize=4\r\n"u8);
        mock.Send(false, [1, 2]);
        mock.Close();
        var row = Assert.Single(ProxyDiscovery.Inspect(mock.Path).Rows);
        Assert.Equal("Unresolved: stream ended", row.Outcome);
        Assert.Equal(2L, row.PayloadBytes);
    }

    [Fact]
    public void CoverageExportOmitsPrivateStringsAndDoesNotOverwrite()
    {
        using var mock = new Journal();
        mock.Mark("private-marker");
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "dbgname secret=private-argument\r\n"u8);
        mock.Send(false, "200- private-response\r\n"u8);
        mock.Send(true, "privateverb123\r\n"u8);
        mock.Send(false, "203- unknown framing\r\n"u8);
        var report = mock.Finish();
        var stop = Assert.Single(report.DecoderStops);
        string file = Path.Combine(mock.DirectoryPath, "coverage.json");
        ProxyCoverageExport.SaveNew(file, report);
        string content = File.ReadAllText(file);
        Assert.Contains("\"dbgname\"", content);
        Assert.Contains("(other verbs)", content);
        Assert.DoesNotContain("private", content);
        Assert.DoesNotContain(report.Journal.Session.Value.ToString(), content);
        Assert.DoesNotContain(stop.Connection.Value.ToString(), content);
        Assert.DoesNotContain("decoderStops", content, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("sourceSequence", content, StringComparison.OrdinalIgnoreCase);
        Assert.Throws<IOException>(() => ProxyCoverageExport.SaveNew(file, report));
        Assert.Equal(content, File.ReadAllText(file));
    }

    [Fact]
    public void RawBrowserPreservesUnknownFramingAndFullRetainedBytes()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Mark("Unknown plugin");
        mock.Send(true, "privateverb\r\n"u8);
        mock.Send(false, "203- binary response follows\r\n"u8);
        byte[] payload = Enumerable.Range(0, 16384).Select(i => (byte)i).ToArray();
        mock.Send(false, payload);
        mock.Close();
        var page = ProxyRawEvents.Browse(mock.Path, new(Kind: "raw", Marker: "Unknown plugin"));
        Assert.Equal(3L, page.MatchingCount);
        var row = page.Rows[^1];
        Assert.Equal(Convert.ToHexString(payload), row.Entry.Hex);
        Assert.Equal("Console → client", row.Direction);
        Assert.Equal(16384, row.Bytes);
        string dump = ProxyRawEvents.HexDump(row.Entry);
        Assert.Equal(1024, dump.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.StartsWith("0000002E  00 01 02", dump);
        Assert.Equal(1, ProxyDiscovery.Analyze(mock.Path).UnsupportedStreams);
    }

    [Fact]
    public void RawBrowserFiltersAndPagesInSourceOrderWithLegacyParity()
    {
        using var mock = new Journal();
        mock.Mark("Repeated");
        for (int i = 0; i < 105; i++) mock.Send(true, "modules\r\n"u8);
        mock.Mark("Repeated");
        mock.Send(true, "dbgname\r\n"u8);
        mock.Close();
        var first = ProxyRawEvents.Browse(mock.Path, new(Kind: "raw", Marker: "Repeated"));
        Assert.Equal(106L, first.MatchingCount);
        Assert.Equal(100, first.Rows.Count);
        var filter = new ProxyEventFilter(Kind: "raw", Connection: first.Rows[0].Connection,
            Marker: "#" + first.Rows[0].MarkerSequence);
        var page = ProxyRawEvents.Browse(mock.Path, filter, skip: 100);
        Assert.Equal(105L, page.MatchingCount);
        Assert.Equal(5, page.Rows.Count);
        var range = new ProxyEventFilter(FirstSequence: page.Rows[0].Sequence,
            LastSequence: page.Rows[0].Sequence);
        Assert.Equal(page.Rows[0], Assert.Single(ProxyRawEvents.Browse(mock.Path, range).Rows));
        string legacy = Path.Combine(mock.DirectoryPath, "legacy.json");
        mock.SaveLegacy(legacy);
        Assert.Equal(page.Rows.ToArray(), ProxyRawEvents.Browse(legacy, filter, skip: 100).Rows.ToArray());
    }

    [Fact]
    public void RawBrowserRejectsInvalidFiltersAndSupportsCancellation()
    {
        using var mock = new Journal();
        mock.Close();
        Assert.Throws<ArgumentException>(() => ProxyRawEvents.Browse(mock.Path, new(Connection: "not-guid")));
        Assert.Throws<ArgumentException>(() => ProxyRawEvents.Browse(mock.Path, new(FirstSequence: 8, LastSequence: 3)));
        Assert.Throws<ArgumentException>(() => ProxyRawEvents.Browse(mock.Path, new(), take: 101));
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => ProxyRawEvents.Browse(mock.Path, new(), cancellation: cancel.Token));
    }

    [Fact]
    public void RawBrowserRetainsPrefixOfUnfinalizedJournal()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Close();
        string partial = Path.Combine(mock.DirectoryPath, "partial.jsonl");
        File.WriteAllLines(partial, File.ReadLines(mock.Path).SkipLast(1));
        File.AppendAllText(partial, "{\"Sequence\":");
        var page = ProxyRawEvents.Browse(partial, new(Kind: "raw"));
        Assert.False(page.Journal.Finalized);
        Assert.True(page.Journal.TrailingPartialRecord);
        Assert.Null(page.Journal.LostEvents);
        Assert.Equal("201- connected\r\n", Encoding.ASCII.GetString(Convert.FromHexString(Assert.Single(page.Rows).Entry.Hex!)));
    }

    [Fact]
    public void CancelledAnalysisDoesNotReadJournal()
    {
        using var mock = new Journal();
        mock.Close();
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() => ProxyDiscovery.Analyze(mock.Path, cancel.Token));
    }

    [Fact]
    public void RetentionSlicesCoalescedDownloadsAndPreservesDistinctVersions()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        const string command = "getfile name=\"Hdd:\\demo.bin\"\r\n";
        mock.Send(true, Encoding.ASCII.GetBytes(command + command));
        byte[] first = [0, 13, 10, 255];
        byte[] second = [1, 2, 3];
        byte[] firstWire = FileDownloadFrame(first);
        byte[] secondWire = FileDownloadFrame(second);
        mock.Send(false, firstWire.AsSpan(0, 7));
        mock.Send(false, firstWire[7..].Concat(secondWire).ToArray());
        mock.Close();
        var rows = ProxyDiscovery.Inspect(mock.Path, "getfile").Rows;
        Assert.Equal(2, rows.Count);
        Assert.Equal(rows[0].RequestSequence, rows[1].RequestSequence);
        string store = System.IO.Path.Combine(mock.DirectoryPath, "retained");
        Assert.Throws<InvalidDataException>(() =>
            DownloadRetention.Retain(mock.Path, rows[0].RequestSequence, store));
        var a = DownloadRetention.Retain(mock.Path, rows[0].RequestSequence, store, rows[0].RequestOffset);
        var b = DownloadRetention.Retain(mock.Path, rows[1].RequestSequence, store, rows[1].RequestOffset);
        Assert.NotEqual(a.Path, b.Path);
        Assert.NotEqual(a.Metadata.ArtifactId, b.Metadata.ArtifactId);
        Assert.Equal(a.Metadata.RemotePath, b.Metadata.RemotePath);
        Assert.Equal("Hdd:\\demo.bin", a.Metadata.RemotePath);
        Assert.Equal("proxy", a.Metadata.Mode);
        Assert.True(a.Metadata.FrameComplete);
        Assert.Equal(0L, a.Metadata.CaptureWideUnconfirmedForwardBytes);
        Assert.Equal(firstWire.Length, a.Metadata.ResponseBytes);
        Assert.Equal(rows[0].ResponseOffset!.Value + firstWire.Length - first.Length, a.Metadata.PayloadOffset);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(first)), a.Metadata.Sha256);
        using var storedA = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(a.Path));
        using var storedB = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(b.Path));
        Assert.Equal(first, storedA.RootElement.GetProperty("Payload").GetBytesFromBase64());
        Assert.Equal(second, storedB.RootElement.GetProperty("Payload").GetBytesFromBase64());
    }

    [Fact]
    public void RetentionPreservesPartialPayloadWithoutClaimingCompleteFrame()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "getfile name=Hdd:\\demo\r\n"u8);
        mock.Send(false, "203- binary response follows\r\n"u8);
        mock.Send(false, [5, 0, 0, 0, 13, 10]);
        mock.Close();
        var row = Assert.Single(ProxyDiscovery.Inspect(mock.Path).Rows);
        var result = DownloadRetention.Retain(mock.Path, row.RequestSequence,
            System.IO.Path.Combine(mock.DirectoryPath, "retained"));
        Assert.False(result.Metadata.FrameComplete);
        Assert.Equal(5u, result.Metadata.DeclaredLength);
        Assert.Equal(2, result.Metadata.RetainedLength);
        Assert.Contains("Unresolved", result.Metadata.DeliveryOutcome);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(result.Path));
        Assert.Equal(new byte[] { 13, 10 }, doc.RootElement.GetProperty("Payload").GetBytesFromBase64());
    }

    [Theory]
    [InlineData("030000")]
    [InlineData("01000001")]
    public void RetentionRejectsIncompleteLengthAndOversizedDeclaration(string hex)
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "getfile name=Hdd:\\demo\r\n"u8);
        mock.Send(false, "203- binary response follows\r\n"u8);
        mock.Send(false, Convert.FromHexString(hex));
        mock.Close();
        var row = Assert.Single(ProxyDiscovery.Inspect(mock.Path).Rows);
        string store = System.IO.Path.Combine(mock.DirectoryPath, "retained");
        Assert.Throws<InvalidDataException>(() => DownloadRetention.Retain(mock.Path, row.RequestSequence, store));
        Assert.False(Directory.Exists(store));
    }

    [Fact]
    public void RetentionAcceptsZeroLengthAndRejectsCanceledExtraction()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "getfile name=Hdd:\\empty\r\n"u8);
        mock.Send(false, FileDownloadFrame([]));
        mock.Close();
        var row = Assert.Single(ProxyDiscovery.Inspect(mock.Path).Rows);
        string store = System.IO.Path.Combine(mock.DirectoryPath, "retained");
        using var cancel = new CancellationTokenSource();
        cancel.Cancel();
        Assert.Throws<OperationCanceledException>(() =>
            DownloadRetention.Retain(mock.Path, row.RequestSequence, store, cancellation: cancel.Token));
        Assert.False(Directory.Exists(store));
        var result = DownloadRetention.Retain(mock.Path, row.RequestSequence, store);
        Assert.True(result.Metadata.FrameComplete);
        Assert.Equal(0, result.Metadata.RetainedLength);
    }

    [Fact]
    public void FolderDeletionShowsTheRecordedPathInFileRequestsOnly()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "delete name=\"Hdd:\\Test Folder\" dir\r\n"u8);
        mock.Send(false, "200- OK\r\n"u8);
        mock.Send(true, "DELETE DIR name=Hdd:\\Demo\r\n"u8);
        mock.Send(false, "402- not found\r\n"u8);
        mock.Close();

        var page = FileTransferExplorer.BrowseLifecycle(mock.Path);
        Assert.Collection(page.Rows,
            row =>
            {
                Assert.Equal("Hdd:\\Test Folder", row.RemotePath);
                Assert.Equal(row.RemotePath, row.PathLabel);
                Assert.Equal(200, row.Status);
            },
            row =>
            {
                Assert.Equal("Hdd:\\Demo", row.PathLabel);
                Assert.Equal(402, row.Status);
            });
        Assert.All(page.Rows, row => Assert.False(row.CanRetain));
        Assert.Empty(FileTransferExplorer.Browse(mock.Path).Rows);
    }

    [Theory]
    [InlineData("dir=1")]
    [InlineData("dir dir")]
    [InlineData("dir extra")]
    [InlineData("other")]
    public void AmbiguousDeleteArgumentsDoNotSupplyAPath(string arguments)
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, Encoding.ASCII.GetBytes($"delete name=Hdd:\\Demo {arguments}\r\n"));
        mock.Send(false, "400- error\r\n"u8);
        mock.Close();

        var row = Assert.Single(FileTransferExplorer.BrowseLifecycle(mock.Path).Rows);
        Assert.Null(row.RemotePath);
        Assert.False(row.CanRetain);
    }

    [Fact]
    public void UploadRetentionPreservesPayloadAfterObservedDeleteAndResumesDecoding()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "sendfile name=\"Hdd:\\temporary.bin\" len"u8);
        mock.Send(true, "gth=0x6\r\n"u8);
        mock.Send(false, "204- send "u8);
        mock.Send(false, "binary data\r\n"u8);
        byte[] payload = [0, 13, 10, 46, 255, 65];
        mock.Send(true, payload.AsSpan(0, 2));
        mock.Send(true, payload.AsSpan(2));
        mock.Send(false, "200- OK\r\n"u8);
        mock.Send(true, "delete name=\"Hdd:\\temporary.bin\"\r\n"u8);
        mock.Send(false, "200- OK\r\n"u8);
        mock.Send(true, "modules\r\n"u8);
        mock.Send(false, "202- multiline response follows\r\n.\r\n"u8);
        mock.Close();

        var page = ProxyDiscovery.Inspect(mock.Path);
        Assert.Equal(0, page.Report.UnsupportedStreams);
        Assert.Equal(new[] { "sendfile", "delete", "modules" }, page.Rows.Select(r => r.Command).ToArray());
        var lifecycle = FileTransferExplorer.BrowseLifecycle(mock.Path);
        Assert.Equal(new[] { "sendfile", "delete" }, lifecycle.Rows.Select(row => row.Command).ToArray());
        var deletion = lifecycle.Rows[1];
        Assert.Equal(200, deletion.Status);
        Assert.False(deletion.CanRetain);
        Assert.Equal("Hdd:\\temporary.bin", deletion.RemotePath);
        Assert.Single(FileTransferExplorer.Browse(mock.Path).Rows);
        Assert.All(page.Rows, row => Assert.Equal("Framed response", row.Outcome));
        var uploadRow = page.Rows[0];
        Assert.Equal(200, uploadRow.Status);
        Assert.Equal(6L, uploadRow.PayloadBytes);
        var range = Assert.IsType<ProxyUploadRange>(uploadRow.Upload);
        Assert.True(range.PayloadComplete);
        Assert.True(range.TerminalStatusObserved);
        Assert.Equal(uploadRow.RequestOffset + uploadRow.RequestBytes, range.PayloadOffset);

        string store = System.IO.Path.Combine(mock.DirectoryPath, "retained");
        var result = UploadRetention.Retain(mock.Path, uploadRow.RequestSequence, store);
        Assert.Equal("Hdd:\\temporary.bin", result.Metadata.RemotePath);
        Assert.Equal(200, result.Metadata.TerminalStatus);
        Assert.Equal(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(payload)), result.Metadata.Sha256);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(result.Path));
        Assert.Equal(payload, doc.RootElement.GetProperty("Payload").GetBytesFromBase64());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void UploadRetentionSeparatesPayloadCompletionFromTerminalStatus(bool allBytes)
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "sendfile name=Hdd:\\demo length=3\r\n"u8);
        mock.Send(false, "204- send binary data\r\n"u8);
        mock.Send(true, allBytes ? new byte[] { 0, 13, 10 } : new byte[] { 0 });
        mock.Close();
        var row = Assert.Single(ProxyDiscovery.Inspect(mock.Path).Rows);
        Assert.Equal("Unresolved: stream ended", row.Outcome);
        var result = UploadRetention.Retain(mock.Path, row.RequestSequence,
            System.IO.Path.Combine(mock.DirectoryPath, "retained"));
        Assert.Equal(allBytes, result.Metadata.PayloadComplete);
        Assert.Equal(allBytes ? 3 : 1, result.Metadata.RetainedLength);
        Assert.Null(result.Metadata.TerminalStatus);
    }

    [Fact]
    public void UploadTerminalErrorDoesNotEraseCompletePayload()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "sendfile name=Hdd:\\demo length=2\r\n"u8);
        mock.Send(false, "204- send binary data\r\n"u8);
        mock.Send(true, [13, 10]);
        mock.Send(false, "400- failed\r\n"u8);
        mock.Close();
        var row = Assert.Single(ProxyDiscovery.Inspect(mock.Path).Rows);
        Assert.Equal("Error response", row.Outcome);
        var result = UploadRetention.Retain(mock.Path, row.RequestSequence,
            System.IO.Path.Combine(mock.DirectoryPath, "retained"));
        Assert.True(result.Metadata.PayloadComplete);
        Assert.Equal(400, result.Metadata.TerminalStatus);
    }

    [Theory]
    [InlineData("sendfile name=Hdd:\\demo length=0")]
    [InlineData("sendfile name=Hdd:\\demo length=0x40000001")]
    [InlineData("sendfile name=Hdd:\\demo length=broken")]
    [InlineData("sendvfile name=Hdd:\\demo length=3")]
    public void UnsupportedUploadShapesFailWithoutResynchronizing(string command)
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, Encoding.ASCII.GetBytes(command + "\r\n"));
        mock.Send(false, "204- send binary data\r\n"u8);
        mock.Send(true, "modules\r\n"u8);
        mock.Send(false, "200- OK\r\n"u8);
        mock.Close();
        var page = ProxyDiscovery.Inspect(mock.Path);
        Assert.Equal(1, page.Report.UnsupportedStreams);
        var row = Assert.Single(page.Rows);
        Assert.Null(row.Upload);
        Assert.Contains("Unresolved", row.Outcome);
    }

    [Fact]
    public void UploadRejectsPrematureClientBytesBeforeHandshake()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "sendfile name=Hdd:\\demo length=3\r\nabc"u8);
        mock.Send(false, "204- send binary data\r\n"u8);
        mock.Close();
        var page = ProxyDiscovery.Inspect(mock.Path);
        Assert.Equal(1, page.Report.UnsupportedStreams);
        Assert.Null(Assert.Single(page.Rows).Upload);
    }

    [Fact]
    public void FileTransferExplorerPreservesCoalescedRequestCoordinatesAndRejectsStaleSelection()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "getfile name=Hdd:\\one\r\ngetfile name=Hdd:\\two\r\ngetfileattributes name=Hdd:\\two\r\n"u8);
        mock.Send(false, FileDownloadFrame([1]));
        mock.Send(false, FileDownloadFrame([2, 3]));
        mock.Send(false, "400- bad parameter\r\n"u8);
        mock.Close();
        var page = FileTransferExplorer.Browse(mock.Path);
        Assert.Equal("proxy", page.Mode);
        Assert.Equal(2L, page.MatchingCount);
        Assert.Equal(2, page.Rows.Count);
        Assert.Equal(page.Rows[0].RequestSequence, page.Rows[1].RequestSequence);
        Assert.NotEqual(page.Rows[0].RequestOffset, page.Rows[1].RequestOffset);
        Assert.All(page.Rows, row => Assert.True(row.CanRetain));
        string store = System.IO.Path.Combine(mock.DirectoryPath, "retained");
        Assert.False(Directory.Exists(store));
        Assert.Throws<InvalidDataException>(() =>
            FileTransferExplorer.Retain(mock.Path, page, page.Rows[0] with { RequestOffset = 999 }, store));
        Assert.False(Directory.Exists(store));
        var result = FileTransferExplorer.Retain(mock.Path, page, page.Rows[1], store);
        Assert.Equal("Hdd:\\two", result.RemotePath);
        Assert.Equal(2, result.RetainedLength);
        Assert.True(result.PayloadComplete);
        using var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(result.Path));
        Assert.Equal(new byte[] { 2, 3 }, json.RootElement.GetProperty("Payload").GetBytesFromBase64());
        using var different = new Journal();
        different.Send(false, "201- connected\r\n"u8);
        different.Close();
        Assert.Throws<InvalidDataException>(() =>
            FileTransferExplorer.Retain(different.Path, page, page.Rows[1], store));
        Assert.Single(Directory.GetFiles(store, "*.local.json"));
    }

    [Fact]
    public void FileTransferExplorerPaginatesExactVerbsAndExcludesRejectedCandidates()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        for (int i = 0; i < FileTransferExplorer.PageSize + 1; i++)
        {
            mock.Send(true, "getfile name=Hdd:\\missing\r\n"u8);
            mock.Send(false, "402- file not found\r\n"u8);
        }
        mock.Send(true, "getfileattributes name=Hdd:\\missing\r\n"u8);
        mock.Send(false, "402- file not found\r\n"u8);
        mock.Close();
        var first = FileTransferExplorer.Browse(mock.Path);
        var last = FileTransferExplorer.Browse(mock.Path, FileTransferExplorer.PageSize);
        Assert.Equal(FileTransferExplorer.PageSize + 1L, first.MatchingCount);
        Assert.Equal(FileTransferExplorer.PageSize, first.Rows.Count);
        Assert.False(Assert.Single(last.Rows).CanRetain);
        Assert.All(first.Rows, row => Assert.False(row.CanRetain));
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();
        Assert.Throws<OperationCanceledException>(() => FileTransferExplorer.Browse(mock.Path, cancellation: canceled.Token));
    }

    [Fact]
    public void GuidedProxyActivityUsesRequestStartEvenWhenReplyCrossesBoundary()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "dmversion\r\n"u8);
        mock.Send(false, "200- demo\r\n"u8);
        var id = Guid.NewGuid();
        mock.Mark(GuidedActivity.StartMarker(id, "Read name"));
        mock.Send(true, "dbg"u8);
        mock.Mark(GuidedActivity.EndMarker(id));
        mock.Send(true, "name\r\n"u8);
        mock.Send(false, "200- demo\r\n"u8);
        mock.Close();

        var original = File.ReadAllBytes(mock.Path);
        var report = GuidedActivity.Read(mock.Path);
        Assert.True(report.IsProxy);
        Assert.Equal(2L, report.Whole.Decoded!.Requests);
        var scope = Assert.Single(report.Investigations);
        var decoded = Assert.IsType<ProxyActivityCounts>(scope.Decoded);
        Assert.Equal(1L, decoded.Requests);
        Assert.Equal(1L, decoded.Framed);
        Assert.Equal(1L, decoded.CrossBoundary);
        Assert.Equal("dbgname", Assert.Single(decoded.Commands).Command);
        Assert.Equal(original, File.ReadAllBytes(mock.Path));
        var legacy = Path.Combine(mock.DirectoryPath, "legacy.json");
        mock.SaveLegacy(legacy);
        var archived = Assert.Single(GuidedActivity.FromArchive(SessionArchive.Load(legacy)).Investigations);
        Assert.Equal(decoded.Requests, archived.Decoded!.Requests);
        Assert.Equal(decoded.CrossBoundary, archived.Decoded.CrossBoundary);
    }

    [Fact]
    public void GuidedProxyActivityDoesNotPublishPartialDecodeOnInvalidForwardRecord()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Close();
        var bad = Path.Combine(mock.DirectoryPath, "bad-forward-guided.jsonl");
        File.WriteAllText(bad, File.ReadAllText(mock.Path).Replace("offset=0; length=16", "offset=0; length=17", StringComparison.Ordinal));
        var report = GuidedActivity.Read(bad);
        Assert.True(report.IsProxy);
        Assert.Null(report.Whole.Decoded);
        Assert.Contains("Command decoding unavailable", report.ProxyAnalysisNotice!);
        Assert.True(report.Whole.RawBytes > 0);
    }

    [Fact]
    public void OfflineComparisonOmitsArgumentsAndPayloadAndPreservesObservedStatus()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "dbgname\r\n"u8);
        mock.Send(false, "200- private-console-name\r\n"u8);
        mock.Send(true, "systime\r\n"u8);
        mock.Send(false, "406- \r\n"u8);
        mock.Close();

        var capture = new ResearchCapture(new TransportLimits(), mock.DirectoryPath, simulator: true);
        var connection = ConnectionId.New();
        var first = RequestId.New();
        var second = RequestId.New();
        Assert.True(capture.Event(default, "simulator-session"));
        Assert.True(capture.Event(connection, "connected"));
        Assert.True(capture.Event(connection, "request", first, "dbgname"));
        Assert.True(capture.Event(connection, "decision", first, "automatic policy; synthetic fixture"));
        Assert.True(capture.Raw(connection, TrafficDirection.SimulatorToClient, 0,
            "20"u8, first));
        Assert.True(capture.Raw(connection, TrafficDirection.SimulatorToClient, 2,
            "0- private-fixture-value\r\n"u8, first));
        Assert.True(capture.Event(connection, "request-sent", first));
        Assert.True(capture.Event(connection, "request", second, "systime"));
        Assert.True(capture.Event(connection, "request-unmatched", second, "private-detail"));
        Assert.True(capture.Event(connection, "closed"));
        capture.CompleteJournal();
        var before = File.ReadAllBytes(mock.Path);
        var left = RecordedCommandComparison.Read(mock.Path);
        var right = RecordedCommandComparison.Read(capture.Usage.JournalPath!);
        Assert.Equal(2L, left.ObservedRequests);
        Assert.Equal(406, left.Rows[1].InitialStatus);
        Assert.Equal("proxy received", left.Rows[0].Provenance);
        Assert.Equal(200, right.Rows[0].InitialStatus);
        Assert.Equal("synthetic fixture", right.Rows[0].Provenance);
        Assert.Null(right.Rows[1].InitialStatus);
        Assert.Equal("request-unmatched", right.Rows[1].Outcome);
        using var report = new StringWriter();
        RecordedCommandComparison.WriteReport(left, right, report);
        Assert.Contains("position 2", report.ToString());
        Assert.DoesNotContain("private-", report.ToString());
        Assert.Equal(before, File.ReadAllBytes(mock.Path));

        using var cli = new StringWriter();
        using var errors = new StringWriter();
        Assert.Equal(0, XbdmBridge.Cli.CliEntry.Run(["compare-journals", mock.Path, capture.Usage.JournalPath!], cli, errors));
        Assert.Contains("position 2", cli.ToString());
        Assert.Equal("", errors.ToString());
    }

    [Theory]
    [InlineData("200- error=Version mismatch, expected 2 but got 1", 200, "extension version mismatch")]
    [InlineData("400- error=Version is not specified, expecting major version 2", 400, "extension version missing")]
    [InlineData("400- error=The paramaters were not found", 400, "extension parameters missing")]
    [InlineData("200- error=private-value", 200, "unclassified extension error text")]
    [InlineData("200- 12345678", 200, null)]
    [InlineData("202- error=private-value", 202, null)]
    public void ExtensionDiagnosticsClassifyWithoutReturningDynamicText(string line, int status, string? expected)
    {
        Assert.Equal(expected, ExtensionErrorDiagnostics.Classify("consolefeatures", status, line));
        Assert.Null(ExtensionErrorDiagnostics.Classify("dbgname", status, line));
        Assert.Null(ExtensionErrorDiagnostics.Classify("consolefeatures", null, line));
    }

    [Fact]
    public void OfflineComparisonClassifiesCompletedExtensionErrorsWithoutEchoingArguments()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "consolefeatures example=private-request\r\n"u8);
        mock.Send(false, "200- error=Version mismatch, expected 2 but got 1\r\n"u8);
        mock.Close();
        var capture = new ResearchCapture(new TransportLimits(), mock.DirectoryPath, simulator: true);
        var connection = ConnectionId.New();
        var request = RequestId.New();
        Assert.True(capture.Event(default, "simulator-session"));
        Assert.True(capture.Event(connection, "connected"));
        Assert.True(capture.Event(connection, "request", request, "consolefeatures example=private-request"));
        Assert.True(capture.Event(connection, "decision", request, "automatic policy; synthetic fixture"));
        Assert.True(capture.Raw(connection, TrafficDirection.SimulatorToClient, 0,
            "400- error=private-response\r\n"u8, request));
        Assert.True(capture.Event(connection, "request-sent", request));
        Assert.True(capture.Event(connection, "closed"));
        capture.CompleteJournal();
        var left = RecordedCommandComparison.Read(mock.Path);
        var right = RecordedCommandComparison.Read(capture.Usage.JournalPath!);
        Assert.Equal("extension version mismatch", Assert.Single(left.Rows).ExtensionDiagnostic);
        Assert.Equal("unclassified extension error text", Assert.Single(right.Rows).ExtensionDiagnostic);
        using var output = new StringWriter();
        RecordedCommandComparison.WriteReport(left, right, output);
        Assert.Contains("extension version mismatch", output.ToString());
        Assert.Contains("unclassified extension error text", output.ToString());
        Assert.DoesNotContain("private-", output.ToString());
        Assert.DoesNotContain("expected 2 but got 1", output.ToString());
    }

    [Fact]
    public void OfflineComparisonExplainsMemoryErrorWithoutExposingRequestArguments()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "setmem addr=0x850fffff data=abcd\r\n"u8);
        mock.Send(false, "404- set 0 bytes\r\n"u8);
        mock.Close();
        var left = RecordedCommandComparison.Read(mock.Path);
        var right = new RecordedCommandWindow("simulator", 1,
            [new RecordedCommand(2, null, "setmem", 404, "request-sent", "synthetic core")],
            true, 0, false, false, null, null);
        using var output = new StringWriter();
        RecordedCommandComparison.WriteReport(left, right, output);
        string report = output.ToString();
        Assert.Contains("XBDM_MEMUNMAPPED", report);
        Assert.Contains("0x82DA0004", report);
        Assert.Contains("does not identify which limit", report);
        Assert.DoesNotContain("850fffff", report);
        Assert.DoesNotContain("abcd", report);
    }

    [Fact]
    public void OfflineComparisonReportsUploadReadinessNotTerminalStatus()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        mock.Send(true, "sendfile name=Hdd:\\demo.bin length=3\r\n"u8);
        mock.Send(false, "204- send binary data\r\n"u8);
        mock.Send(true, [1, 2, 3]);
        mock.Send(false, "200- OK\r\n"u8);
        mock.Close();
        var row = Assert.Single(RecordedCommandComparison.Read(mock.Path).Rows);
        Assert.Equal("sendfile", row.Command);
        Assert.Equal(204, row.InitialStatus);
        Assert.Equal("framed response", row.Outcome);
    }

    [Fact]
    public void OfflineComparisonBoundsWindowAndDoesNotClaimAlignment()
    {
        using var mock = new Journal();
        mock.Send(false, "201- connected\r\n"u8);
        for (int i = 0; i <= RecordedCommandComparison.MaxRows; i++)
        {
            mock.Send(true, "dbgname\r\n"u8);
            mock.Send(false, "200- demo\r\n"u8);
        }
        mock.Close();
        var window = RecordedCommandComparison.Read(mock.Path);
        Assert.True(window.Limited);
        Assert.Equal(RecordedCommandComparison.MaxRows, window.Rows.Count);
        Assert.Equal(RecordedCommandComparison.MaxRows + 1L, window.ObservedRequests);
        Assert.Equal(9L, window.Rows[0].Offset);
        using var report = new StringWriter();
        RecordedCommandComparison.WriteReport(window, window, report);
        Assert.Contains("truncated", report.ToString());
        Assert.DoesNotContain("No ordinal command/initial-status differences", report.ToString());
    }
}
