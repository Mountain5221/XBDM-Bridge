using System.IO;
using System.Text;
using Xunit;

namespace XbdmBridge.App.Tests;

public sealed class CaptureAddressPreferenceTests
{
    [Fact]
    public void MissingFileReadsEmpty()
    {
        using var folder = new TempFolder();
        Assert.Equal("", CaptureAddressPreference.Read(folder.Combine("missing", "capture-address.txt")));
    }

    [Fact]
    public void SavesAndReadsTrimmedIpv4()
    {
        using var folder = new TempFolder();
        string path = folder.Combine("nested", "capture-address.txt");
        CaptureAddressPreference.Save("  192.168.1.20 ", path);
        Assert.Equal("192.168.1.20", CaptureAddressPreference.Read(path));
        Assert.Equal("192.168.1.20", File.ReadAllText(path, Encoding.UTF8));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    [Theory]
    [InlineData("192.168.1.")]
    [InlineData("console")]
    [InlineData("::1")]
    [InlineData("192.168.001.020.5")]
    public void InvalidEditKeepsPreviousValue(string edit)
    {
        using var folder = new TempFolder();
        string path = folder.Combine("capture-address.txt");
        CaptureAddressPreference.Save("10.0.0.5", path);
        CaptureAddressPreference.Save(edit, path);
        Assert.Equal("10.0.0.5", CaptureAddressPreference.Read(path));
    }

    [Fact]
    public void EmptyValueClearsPreference()
    {
        using var folder = new TempFolder();
        string path = folder.Combine("capture-address.txt");
        CaptureAddressPreference.Save("10.0.0.5", path);
        CaptureAddressPreference.Save("   ", path);
        Assert.False(File.Exists(path));
        Assert.Equal("", CaptureAddressPreference.Read(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not an address")]
    [InlineData("::1")]
    public void InvalidFileContentReadsEmpty(string content)
    {
        using var folder = new TempFolder();
        string path = folder.Combine("capture-address.txt");
        File.WriteAllText(path, content, Encoding.UTF8);
        Assert.Equal("", CaptureAddressPreference.Read(path));
    }

    [Fact]
    public void OversizedFileReadsEmpty()
    {
        using var folder = new TempFolder();
        string path = folder.Combine("capture-address.txt");
        File.WriteAllText(path, "10.0.0.5" + new string(' ', 64), Encoding.UTF8);
        Assert.Equal("", CaptureAddressPreference.Read(path));
    }
}
