using Xunit;

namespace XbdmBridge.App.Tests;

public sealed class AppVersionTests
{
    [Theory]
    [InlineData("1.0.0+0123456789abcdef0123456789abcdef01234567", "1.0.0", "0123456")]
    [InlineData("1.0.0", "1.0.0", null)]
    [InlineData("1.0.0+local", "1.0.0", "local")]
    [InlineData("1.0.0+", "1.0.0", null)]
    public void SplitsNumberAndShortCommit(string informational, string number, string? commit)
    {
        Assert.Equal(number, AppVersion.SplitNumber(informational));
        Assert.Equal(commit, AppVersion.SplitCommit(informational));
    }

    [Fact]
    public void CurrentBuildReportsTheSharedVersion() =>
        Assert.Equal(typeof(AppVersionTests).Assembly.GetName().Version!.ToString(3), AppVersion.Number);
}
