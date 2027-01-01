using System.Diagnostics;
using System.Text.Json;
using XbdmBridge.Cli;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class CliTests
{
    [Fact]
    public async Task LinuxResolvesADataHomeThatDoesNotExistYet()
    {
        if (!OperatingSystem.IsLinux()) return;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardOutput = true
        };
        string dataHome = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"), "data home");
        start.Environment["XDG_DATA_HOME"] = dataHome;
        start.ArgumentList.Add(typeof(CliEntry).Assembly.Location);
        start.ArgumentList.Add("recordings");
        start.ArgumentList.Add("--json");
        using var process = Process.Start(start)!;
        var output = await process.StandardOutput.ReadToEndAsync(timeout.Token);
        await process.WaitForExitAsync(timeout.Token);
        Assert.Equal(0, process.ExitCode);
        using var report = JsonDocument.Parse(output);
        Assert.Equal(Path.Combine(dataHome, "XbdmBridge"), report.RootElement.GetProperty("root").GetString());
        Assert.False(Directory.Exists(dataHome));
    }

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
