using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class CaptureSearchTests
{
    [Fact]
    public void SearchesFullRequestMetadataAndConnectionPrefixTogether()
    {
        var connection = new ConnectionId(Guid.Parse("12345678-1234-1234-1234-123456789abc"));
        var request = RequestId.New();
        var entry = new CaptureEntry(0, DateTimeOffset.UtcNow, TimeSpan.Zero, connection,
            "request", null, null, request, "consolefeatures ver=2 type=17", null);
        Assert.True(CaptureSearch.Matches(entry, " TYPE=17 ", "12345678"));
        Assert.True(CaptureSearch.Matches(entry, request.ToString(), null));
        Assert.False(CaptureSearch.Matches(entry, "type=13", "12345678"));
        Assert.False(CaptureSearch.Matches(entry, "consolefeatures", "87654321"));
    }

    [Fact]
    public void GlobalMarkersRemainVisibleOnlyWithoutConnectionFilter()
    {
        var entry = new CaptureEntry(0, DateTimeOffset.UtcNow, TimeSpan.Zero, default,
            "action", null, null, null, "Read console", ActionMarkerId.New());
        Assert.True(CaptureSearch.Matches(entry, "read console", ""));
        Assert.False(CaptureSearch.Matches(entry, "", "1234"));
        Assert.True(CaptureSearch.Matches(entry, "", ""));
    }
}
