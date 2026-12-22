using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class SimulatorFileRulesTests
{
    [Theory]
    [InlineData(@"Hdd:\demo", @"Hdd1:\demo")]
    [InlineData(@"hdd1:\saves\slot1.dat", @"Hdd1:\saves\slot1.dat")]
    [InlineData(@"HDD:\a\b\", @"Hdd1:\a\b")]
    [InlineData(@"Hdd:", @"Hdd1:\")]
    [InlineData(@"Hdd1:\", @"Hdd1:\")]
    [InlineData(@"game:\save.dat", @"Hdd1:\Games\Demo Title\save.dat")]
    [InlineData(@"GAME:", @"Hdd1:\Games\Demo Title")]
    [InlineData(@"Usb0:\content\file.bin", @"Usb0:\content\file.bin")]
    [InlineData(@"usb0:\", @"Usb0:\")]
    [InlineData(@"Hdd:\name with spaces.txt", @"Hdd1:\name with spaces.txt")]
    public void NormalizesSupportedVolumes(string text, string expected)
    {
        Assert.True(SimulatorFileRules.TryNormalizePath(text, out var path));
        Assert.Equal(expected, path);
    }

    [Theory]
    [InlineData("")]
    [InlineData("H")]
    [InlineData(@":\demo")]
    [InlineData(@"Dvd:\demo")]
    [InlineData(@"Hdd2:\demo")]
    [InlineData(@"Hdd:demo")]
    [InlineData(@"Hdd:/demo")]
    [InlineData(@"Hdd:\..\demo")]
    [InlineData(@"Hdd:\a\.\b")]
    [InlineData(@"Hdd:\a\\b")]
    [InlineData(@"Hdd:\trailing.")]
    [InlineData(@"Hdd:\trailing ")]
    [InlineData(@"Hdd:\a*b")]
    [InlineData(@"Hdd:\a?b")]
    [InlineData(@"Hdd:\a/b")]
    [InlineData(@"Hdd:\a:b")]
    [InlineData(@"Hdd:\a|b")]
    [InlineData("Hdd:\\a\"b")]
    [InlineData("Hdd:\\a\tb")]
    [InlineData("Hdd:\\caf\u00e9")]
    public void RejectsUnsupportedOrUnsafePaths(string text)
    {
        Assert.False(SimulatorFileRules.TryNormalizePath(text, out var path));
        Assert.Equal("", path);
    }

    [Fact]
    public void EnforcesComponentAndTotalLengthLimits()
    {
        Assert.True(SimulatorFileRules.TryNormalizePath(@"Hdd:\" + new string('a', 128), out _));
        Assert.False(SimulatorFileRules.TryNormalizePath(@"Hdd:\" + new string('a', 129), out _));

        string longest = @"Hdd:\" + string.Join('\\', Enumerable.Repeat(new string('b', 100), 2)) + '\\' + new string('c', 52);
        Assert.Equal(259, longest.Length);
        Assert.True(SimulatorFileRules.TryNormalizePath(longest, out _));
        Assert.False(SimulatorFileRules.TryNormalizePath(longest + "c", out _));
    }

    [Fact]
    public void NeverTouchesTheHostFilesystem()
    {
        // A host-looking drive letter is not a console volume, even if it exists on this machine.
        Assert.False(SimulatorFileRules.TryNormalizePath(@"C:\Windows", out _));
        Assert.False(SimulatorFileRules.TryNormalizePath(@"\\server\share\file", out _));
    }
}
