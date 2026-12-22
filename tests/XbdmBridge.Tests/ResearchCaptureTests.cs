using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class ResearchCaptureTests
{
    [Fact]
    public void RecentReadReturnsBoundedSuffixAndRetainedCursor()
    {
        var capture = new ResearchCapture(new TransportLimits { CaptureEvents = 4 });
        Assert.Empty(capture.ReadRecent(0, 2).Entries);
        Assert.True(capture.Mark("first"));
        var first = capture.ReadRecent(0, 2);
        Assert.Equal("first", Assert.Single(first.Entries).Detail);

        Assert.True(capture.Mark("second"));
        Assert.True(capture.Mark("third"));
        Assert.True(capture.Mark("fourth"));
        Assert.False(capture.Mark("overflow"));

        var recent = capture.ReadRecent(first.RetainedCount, 2);
        Assert.Equal(new long[] { 2, 3 }, recent.Entries.Select(entry => entry.Sequence));
        Assert.Equal(4, recent.RetainedCount);
        Assert.Equal(1, recent.LostEvents);
        Assert.Equal(4, capture.Snapshot().Length);
        Assert.Empty(capture.ReadRecent(recent.RetainedCount, 2).Entries);
    }
}
