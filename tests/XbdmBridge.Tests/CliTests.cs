using XbdmBridge.Cli;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class CliTests
{
    [Fact]
    public void HelpDescribesCaptureAndOfflineAnalysis()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, CliEntry.Run(["--help"], output, error));
        Assert.Contains("capture --target IPV4", output.ToString());
        Assert.Contains("offline recording analysis", output.ToString());
        Assert.Empty(error.ToString());
    }

    [Fact]
    public void VersionIsAssemblyVersion()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, CliEntry.Run(["--version"], output, error));
        var expected = typeof(CliTests).Assembly.GetName().Version!.ToString(3);
        Assert.Equal(expected, output.ToString().Trim().Split('+')[0]);
        Assert.Empty(error.ToString());
    }

    [Fact]
    public void InvalidArgumentsFailWithoutStartingAnything()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, CliEntry.Run(["--unexpected"], output, error));
        Assert.Empty(output.ToString());
        Assert.Contains("Unsupported", error.ToString());
    }

    [Fact]
    public void RetiredServeReturnsAnErrorWithoutStartingAnything()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(1, CliEntry.Run(["serve", "--port", "0"], output, error));
        Assert.Empty(output.ToString());
        Assert.Contains("simulator serve command is retired", error.ToString());
    }
}
