using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class ArchiveTimelineTests
{
    [Fact]
    public void FiltersCombineConnectionsWithRawMetadataAndLocalNotes()
    {
        var capture = new ResearchCapture(new TransportLimits());
        var a = ConnectionId.New();
        var b = ConnectionId.New();
        capture.Mark("Run sample");
        capture.Event(a, "request", RequestId.New(), "lab!query");
        capture.Event(b, "request", RequestId.New(), "lab!query");
        var session = capture.SnapshotSession();
        var notes = new Dictionary<EventNoteKey, string>
        {
            [EventNoteKey.From(session.Entries[1])] = "Confirmed on isolated client",
            [EventNoteKey.From(session.Entries[2])] = "Another client"
        };
        var timeline = new ArchiveTimeline(session);
        Assert.Equal(1, Assert.Single(timeline.Find(false, "QUERY", a.ToString(), notes)).Event.Sequence);
        Assert.Equal(1, Assert.Single(timeline.Find(false, "isolated", a.ToString(), notes)).Event.Sequence);
        Assert.Empty(timeline.Find(false, "isolated", b.ToString(), notes));
        Assert.Empty(timeline.Find(false, "Run sample", a.ToString(), notes));
        Assert.Equal(3, timeline.Find(false, "", "", notes).Count);
    }

    [Fact]
    public void ArchivedTransactionsRemainSearchableBeyondTheLiveWindow()
    {
        var capture = new ResearchCapture(new TransportLimits());
        var connection = ConnectionId.New();
        for (var n = 0; n < 530; n++)
        {
            var request = RequestId.New();
            capture.Event(connection, "request", request, $"lab!command-{n:000}");
            capture.Event(connection, "request-unmatched", request);
        }
        var timeline = new ArchiveTimeline(capture.SnapshotSession());
        Assert.Equal(530, timeline.Find(true, "", "", null).Count);
        var first = Assert.Single(timeline.Find(true, "lab!command-000", connection.ToString(), null));
        Assert.Equal(0, first.NoteKey.Sequence);
        Assert.Equal("request-unmatched", first.Transaction!.Outcome);
        Assert.Equal(530, timeline.Find(true, "Unmatched", connection.ToString(), null).Count);
        Assert.Equal(1060, timeline.Find(false, "", "", null).Count);
    }

    [Fact]
    public void TransactionSearchReusesPreviewAndRequestNoteAttribution()
    {
        var capture = new ResearchCapture(new TransportLimits());
        var connection = ConnectionId.New();
        var request = RequestId.New();
        capture.Event(connection, "request", request, "lab!example");
        capture.Event(connection, "decision", request, "synthetic fixture");
        capture.Raw(connection, TrafficDirection.SimulatorToClient, 0, "200- observed\r\n"u8);
        capture.Event(connection, "request-sent", request);
        var session = capture.SnapshotSession();
        var timeline = new ArchiveTimeline(session);
        var key = EventNoteKey.From(session.Entries[0]);
        var notes = new Dictionary<EventNoteKey, string> { [key] = "Check decimal formatting" };
        var result = Assert.Single(timeline.Find(true, "observed", connection.ToString(), notes));
        Assert.Equal(key, result.NoteKey);
        Assert.True(result.Transaction!.LegacyAssociation);
        Assert.Equal(result, Assert.Single(timeline.Find(true, "decimal", "", notes)));
        Assert.Same(session.Entries[0], result.Event);
    }
}
