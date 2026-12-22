using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class CaptureCompatibilityTests
{
    [Theory]
    [InlineData(@"Game:\default.xex", @"Hdd1:\Games\Demo Title\default.xex", true, false)]
    [InlineData(@"hdd:\Launch.ini", @"HDD1:\launch.ini", true, false)]
    [InlineData(@"usb0:\Empty\", @"USB0:\empty", true, false)]
    [InlineData(@"game:\..\readme.txt", @"Hdd1:\Games\readme.txt", false, false)]
    [InlineData(@"Data:\same.bin", @"data:\SAME.bin", true, true)]
    public void ComparesLegacySimulatorAliasesWithoutApplyingThemToProxyPaths(
        string first, string second, bool simulatorMatch, bool proxyMatch)
    {
        Assert.Equal(simulatorMatch, FileTransferExplorer.SamePath("simulator", first, second));
        Assert.Equal(proxyMatch, FileTransferExplorer.SamePath("proxy", first, second));
    }

}
