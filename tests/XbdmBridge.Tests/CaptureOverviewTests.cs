using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class CaptureOverviewTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void ReadsStructuralSummaryWithoutProtocolInterpretation(bool simulator)
    {
        var directory = Directory.CreateTempSubdirectory("XbdmBridge-overview-");
        var capture = new ResearchCapture(new TransportLimits(), directory.FullName, simulator);
        try
        {
            Assert.True(capture.Event(default, simulator ? "simulator-session" : "proxy-session"));
            Assert.True(capture.Mark("Inert example"));
            capture.CompleteJournal();
            var path = capture.Usage.JournalPath!;
            var bytes = File.ReadAllBytes(path);
            var overview = CaptureOverview.Read(path);
            Assert.Equal(!simulator, overview.IsProxy);
            Assert.True(overview.IsJournal);
            Assert.True(overview.Journal.Finalized);
            Assert.Equal(1L, overview.MarkerCount);
            Assert.Equal(2, overview.Journal.Events);
            Assert.NotNull(overview.FirstObserved);
            Assert.Equal(bytes, File.ReadAllBytes(path));
            Assert.Throws<OperationCanceledException>(() => CaptureOverview.Read(path, new CancellationToken(true)));
            if (!simulator)
            {
                var archive = Path.Combine(directory.FullName, "legacy.json");
                SessionArchive.SaveNew(archive, capture.SnapshotSession());
                var legacy = CaptureOverview.Read(archive);
                Assert.True(legacy.IsProxy);
                Assert.False(legacy.IsJournal);
                Assert.False(legacy.Journal.Finalized);
                Assert.Equal(1L, legacy.MarkerCount);
            }
        }
        finally
        {
            capture.CompleteJournal();
            directory.Delete(true);
        }
    }

    [Theory]
    [InlineData("Practice v1: memory read, write and readback", "Practice v1: memory read, write and readback", true)]
    [InlineData("Practice v1: manual reply and cancellation", "Practice v1: manual reply and cancellation", true)]
    [InlineData("Practice v1: upload, overwrite, download and delete", "unmatched completion", false)]
    public void ReadsRecordedPracticeMarkersWithoutStartingSimulator(string name, string completion, bool verified)
    {
        var directory = Directory.CreateTempSubdirectory("XbdmBridge-practice-evidence-");
        var capture = new ResearchCapture(new TransportLimits(), directory.FullName, simulator: true);
        try
        {
            Assert.True(capture.Event(default, "simulator-session"));
            Assert.True(capture.Event(default, "practice-exercise", detail: name));
            Assert.True(capture.Event(default, "practice-verified", detail: completion));
            capture.CompleteJournal();

            var path = capture.Usage.JournalPath!;
            var before = File.ReadAllBytes(path);
            var overview = CaptureOverview.Read(path);
            Assert.Equal(name, overview.PracticeName);
            Assert.Equal(verified, overview.PracticeVerified);
            Assert.Equal(name, GuidedActivity.Read(path).PracticeName);
            Assert.Equal(before, File.ReadAllBytes(path));

            var archive = Path.Combine(directory.FullName, "practice.json");
            SessionArchive.SaveNew(archive, capture.SnapshotSession());
            var archiveBytes = File.ReadAllBytes(archive);
            Assert.Equal(name, GuidedActivity.Read(archive).PracticeName);
            Assert.Equal(archiveBytes, File.ReadAllBytes(archive));
        }
        finally
        {
            capture.CompleteJournal();
            directory.Delete(true);
        }
    }

    [Fact]
    public void PreservesHistoricalProxyInjectionEventsInJournalAndArchive()
    {
        var directory = Directory.CreateTempSubdirectory("XbdmBridge-injection-evidence-");
        var capture = new ResearchCapture(new TransportLimits(), directory.FullName);
        try
        {
            var connection = ConnectionId.New();
            Assert.True(capture.Event(default, "proxy-session", detail: "Experimental MODULES additions enabled"));
            Assert.True(capture.Event(connection, "connected"));
            Assert.True(capture.Raw(connection, TrafficDirection.SimulatorToClient, 0, "201- connected\r\n"u8));
            Assert.True(capture.Event(connection, "proxy-injection-planned", detail: "sourceOffset=16; hex=4142"));
            Assert.True(capture.Event(connection, "proxy-injected", detail: "sourceOffset=16; insertedOffset=0; hex=4142"));
            Assert.True(capture.Event(connection, "closed"));
            capture.CompleteJournal();

            var session = capture.SnapshotSession();
            var archive = Path.Combine(directory.FullName, "legacy.json");
            SessionArchive.SaveNew(archive, session);
            foreach (var path in new[] { capture.Usage.JournalPath!, archive })
            {
                var before = File.ReadAllBytes(path);
                var page = ProxyRawEvents.Browse(path, new ProxyEventFilter());
                Assert.Equal(session.Entries.ToArray(), page.Rows.Select(row => row.Entry).ToArray());
                Assert.Equal(before, File.ReadAllBytes(path));
            }
        }
        finally
        {
            capture.CompleteJournal();
            directory.Delete(true);
        }
    }

    [Fact]
    public void UnfinalizedJournalDoesNotClaimCompleteness()
    {
        var directory = Directory.CreateTempSubdirectory("XbdmBridge-incomplete-");
        var capture = new ResearchCapture(new TransportLimits(), directory.FullName, true);
        try
        {
            Assert.True(capture.Event(default, "simulator-session"));
            capture.CompleteJournal();
            var path = capture.Usage.JournalPath!;
            var prefix = File.ReadLines(path).SkipLast(1).ToArray();
            var incomplete = Path.Combine(directory.FullName, "incomplete.jsonl");
            File.WriteAllLines(incomplete, prefix);
            var overview = CaptureOverview.Read(incomplete);
            Assert.False(overview.Journal.Finalized);
            Assert.Null(overview.Journal.LostEvents);
            Assert.Contains("Not stopped normally; gap count unknown", overview.Describe());
        }
        finally
        {
            capture.CompleteJournal();
            directory.Delete(true);
        }
    }
}
