using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class GuidedActivityTests
{
    [Fact]
    public void MarkerBoundsAndReferenceDoNotGuessExtensionMeaning()
    {
        var id = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => GuidedActivity.StartMarker(id, " "));
        Assert.Throws<ArgumentException>(() => GuidedActivity.StartMarker(id, new string('x', 129)));
        Assert.Throws<ArgumentException>(() => GuidedActivity.StartMarker(id, "a\nb"));
        Assert.Equal("getmem", CommandReference.Find(" GETMEM addr=0x1 length=4")?.Verb);
        Assert.Null(CommandReference.Find("getmemextra"));
        Assert.Contains("depends on arguments", CommandReference.Meaning("consolefeatures type=9"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SummarizesNamedIntervalWithoutClaimingCausality(bool journal)
    {
        var directory = Directory.CreateTempSubdirectory("xbdmbridge-guided-");
        var capture = new ResearchCapture(new TransportLimits(), journal ? directory.FullName : null, simulator: true);
        try
        {
            var id = Guid.NewGuid();
            var connection = ConnectionId.New();
            Assert.True(capture.Event(default, "simulator-session"));
            Assert.True(capture.Event(connection, "connected"));
            Assert.True(capture.Event(connection, "request", RequestId.New(), "dmversion"));
            Assert.True(capture.Mark(GuidedActivity.StartMarker(id, "Read memory")));
            Assert.True(capture.Event(connection, "request", RequestId.New(), "getmem addr=0x1 length=1"));
            Assert.True(capture.Event(connection, "request", RequestId.New(), "unreviewed-a"));
            Assert.True(capture.Event(connection, "request", RequestId.New(), "unreviewed-b"));
            Assert.True(capture.Event(connection, "request-sent", RequestId.New()));
            Assert.True(capture.Mark(GuidedActivity.EndMarker(Guid.NewGuid())));
            Assert.True(capture.Mark(GuidedActivity.EndMarker(id)));
            Assert.True(capture.Mark(GuidedActivity.StartMarker(Guid.NewGuid(), "Unfinished")));
            Assert.True(capture.Event(connection, "closed"));
            capture.CompleteJournal();
            var path = journal ? capture.Usage.JournalPath! : Path.Combine(directory.FullName, "test.json");
            if (!journal) SessionArchive.SaveNew(path, capture.SnapshotSession());
            var original = File.ReadAllBytes(path);
            var result = GuidedActivity.Read(path);
            Assert.False(result.IsProxy);
            Assert.Equal(4L, result.Whole.RequestEvents);
            Assert.Equal(2, result.Investigations.Count);
            var first = result.Investigations[0];
            Assert.Equal("Read memory", first.Name);
            Assert.True(first.Finished);
            Assert.Equal(3L, first.FirstSequence);
            Assert.Equal(9L, first.LastSequence);
            Assert.Equal(3L, first.RequestEvents);
            Assert.Equal(1L, first.SentEvents);
            Assert.Equal(2L, first.Commands.Single(command => command.Command == "(unknown)").Requests);
            Assert.False(result.Investigations[1].Finished);
            Assert.Equal(original, File.ReadAllBytes(path));
        }
        finally { capture.CompleteJournal(); directory.Delete(true); }
    }

    [Fact]
    public void BoundsInvestigationCountAndHandlesInterruptedStarts()
    {
        var directory = Directory.CreateTempSubdirectory("xbdmbridge-guided-bound-");
        var capture = new ResearchCapture(new TransportLimits());
        try
        {
            for (var i = 0; i <= GuidedActivity.MaxInvestigations; i++)
                Assert.True(capture.Mark(GuidedActivity.StartMarker(Guid.NewGuid(), $"Action {i}")));
            var path = Path.Combine(directory.FullName, "test.json");
            SessionArchive.SaveNew(path, capture.SnapshotSession());
            var report = GuidedActivity.Read(path);
            Assert.True(report.Truncated);
            Assert.Equal(GuidedActivity.MaxInvestigations, report.Investigations.Count);
            Assert.All(report.Investigations, interval => Assert.False(interval.Finished));
            Assert.Equal("Action 198", report.Investigations[^2].Name);
            Assert.Equal("Action 200", report.Investigations[^1].Name);
            Assert.Equal(200L, report.Investigations[^1].FirstSequence);
        }
        finally { directory.Delete(true); }
    }
}
