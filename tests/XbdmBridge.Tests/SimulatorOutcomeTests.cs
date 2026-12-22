using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class SimulatorOutcomeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void CorrelatesMatchingTerminalAndAttributesLaterReplyToRequestScope(bool journal)
    {
        var directory = Directory.CreateTempSubdirectory("xbdmbridge-outcomes-");
        var capture = new ResearchCapture(new TransportLimits(), journal ? directory.FullName : null, simulator: true);
        try
        {
            var connection = ConnectionId.New();
            var id = Guid.NewGuid();
            var request = RequestId.New();
            Assert.True(capture.Event(default, "simulator-session"));
            Assert.True(capture.Event(connection, "connected"));
            Assert.True(capture.Mark(GuidedActivity.StartMarker(id, "Test")));
            Assert.True(capture.Event(connection, "request", request, "getmem"));
            Assert.True(capture.Event(connection, "decision", request, "test"));
            Assert.True(capture.Mark(GuidedActivity.EndMarker(id)));
            Assert.True(capture.Raw(connection, TrafficDirection.SimulatorToClient, 0, "40"u8, request));
            Assert.True(capture.Raw(connection, TrafficDirection.SimulatorToClient, 2, "0- bad parameter\r\n"u8, request));
            Assert.True(capture.Event(connection, "request-sent", request));
            Assert.True(capture.Event(connection, "request", RequestId.New(), "modules"));
            Assert.True(capture.Event(connection, "request-sent", RequestId.New()));
            Assert.True(capture.Event(connection, "closed"));
            capture.CompleteJournal();
            var report = journal ? GuidedActivity.Read(capture.Usage.JournalPath!) :
                GuidedActivity.FromArchive(capture.SnapshotSession());
            var scope = Assert.Single(report.Investigations);
            var outcomes = Assert.IsType<SimulatorOutcomeCounts>(scope.SimulatorOutcomes);
            Assert.Equal(0L, scope.SentEvents);
            Assert.Equal(1L, outcomes.Sent);
            Assert.Equal(1L, outcomes.SentWithErrorStatus);
            Assert.Equal(1L, outcomes.AcrossBoundary);
            Assert.Equal(0L, outcomes.WithoutCorrelatedTerminal);
            Assert.Equal(1L, report.Whole.SimulatorOutcomes!.WithoutCorrelatedTerminal);
        }
        finally { capture.CompleteJournal(); directory.Delete(true); }
    }
}
