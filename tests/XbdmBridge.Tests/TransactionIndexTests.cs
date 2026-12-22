using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class TransactionIndexTests
{
    [Fact]
    public void InterleavedConnectionsAndLegacyWritesStaySeparate()
    {
        var capture = new ResearchCapture(new TransportLimits());
        var a = ConnectionId.New();
        var b = ConnectionId.New();
        var first = RequestId.New();
        var second = RequestId.New();
        capture.Raw(a, TrafficDirection.SimulatorToClient, 0, "201- connected\r\n"u8);
        capture.Event(a, "request", first, "one");
        capture.Event(b, "request", second, "two");
        capture.Event(a, "decision", first, "automatic");
        capture.Event(b, "decision", second, "manual");
        capture.Raw(a, TrafficDirection.SimulatorToClient, 16, "20"u8, first);
        capture.Raw(b, TrafficDirection.SimulatorToClient, 0, "200- B\r\n"u8);
        capture.Event(b, "request-sent", second);
        capture.Raw(a, TrafficDirection.ClientToSimulator, 0, "another\r\n"u8);
        capture.Raw(a, TrafficDirection.SimulatorToClient, 18, "0- A\r\n"u8, first);
        capture.Event(a, "request-sent", first);
        var index = new TransactionIndex();
        var events = capture.Snapshot();
        Assert.True(index.Apply(events[..5]));
        Assert.Equal("decision", index.Snapshot()[0].Outcome);
        Assert.True(index.Apply(events[5..]));
        var rows = index.Snapshot();
        Assert.Equal(2, rows.Length);
        Assert.Equal("one", rows[0].Command);
        Assert.Equal(Convert.ToHexString("200- A\r\n"u8), rows[0].ResponseHex);
        Assert.Equal(Convert.ToHexString("200- B\r\n"u8), rows[1].ResponseHex);
        Assert.False(rows[0].LegacyAssociation);
        Assert.True(rows[1].LegacyAssociation);
        Assert.All(rows, row => Assert.Equal("request-sent", row.Outcome));
    }

    [Fact]
    public void EvictionDoesNotAttachOldBytesToNewRequest()
    {
        var capture = new ResearchCapture(new TransportLimits());
        var a = ConnectionId.New();
        var b = ConnectionId.New();
        var first = RequestId.New();
        var second = RequestId.New();
        capture.Event(a, "request", first, "old");
        capture.Event(a, "decision", first);
        capture.Event(b, "request", second, "new");
        capture.Event(b, "decision", second);
        capture.Raw(a, TrafficDirection.SimulatorToClient, 0, [1], first);
        capture.Raw(b, TrafficDirection.SimulatorToClient, 0, [2], first);
        capture.Raw(b, TrafficDirection.SimulatorToClient, 1, [3], second);
        capture.Event(b, "request-failed", second);
        var index = new TransactionIndex(1);
        index.Apply(capture.Snapshot());
        var row = Assert.Single(index.Snapshot());
        Assert.Equal(second, row.Request);
        Assert.Equal("03", row.ResponseHex);
        Assert.Equal("request-failed", row.Outcome);
    }

    [Theory]
    [InlineData("request-timeout")]
    [InlineData("request-canceled")]
    [InlineData("request-disconnected")]
    [InlineData("request-unmatched")]
    public void UnansweredOutcomesRemainDistinct(string outcome)
    {
        var capture = new ResearchCapture(new TransportLimits());
        var connection = ConnectionId.New();
        var request = RequestId.New();
        capture.Event(connection, "request", request, "unknown");
        capture.Event(connection, outcome, request);
        var index = new TransactionIndex();
        index.Apply(capture.Snapshot());
        var row = Assert.Single(index.Snapshot());
        Assert.Equal(outcome, row.Outcome);
        Assert.Equal(0L, row.ResponseBytes);
        Assert.Empty(row.ResponseHex);
        Assert.NotNull(row.Duration);
    }

    [Fact]
    public void PreviewIsBoundedAndMissingTerminalIsNotSuccess()
    {
        var capture = new ResearchCapture(new TransportLimits());
        var connection = ConnectionId.New();
        var request = RequestId.New();
        capture.Event(connection, "request", request, "large");
        capture.Event(connection, "decision", request);
        capture.Raw(connection, TrafficDirection.SimulatorToClient, 0, new byte[4096], request);
        capture.Event(connection, "closed");
        var index = new TransactionIndex();
        index.Apply(capture.Snapshot());
        var row = Assert.Single(index.Snapshot());
        Assert.Equal(4096L, row.ResponseBytes);
        Assert.Equal(TransactionIndex.PreviewBytes * 2, row.ResponseHex.Length);
        Assert.Equal("closed-without-outcome", row.Outcome);
        Assert.Null(row.Duration);
    }

    [Fact]
    public void SequentialCaptureBatchesDoNotSkipIntermediateEvents()
    {
        var capture = new ResearchCapture(new TransportLimits());
        for (int i = 0; i < 5; i++) capture.Event(default, "event");
        var first = capture.ReadNext(0, 2);
        var second = capture.ReadNext(first.Entries.Length, 2);
        var third = capture.ReadNext(first.Entries.Length + second.Entries.Length, 2);
        Assert.Equal(5, first.RetainedCount);
        Assert.Equal(new long[] { 0, 1, 2, 3, 4 },
            first.Entries.Concat(second.Entries).Concat(third.Entries).Select(e => e.Sequence));
    }
}
