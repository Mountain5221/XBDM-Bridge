using System.IO;
using Xunit;

namespace XbdmBridge.App.Tests;

public sealed class FileCopyPreferenceTests
{
    [Fact]
    public void ChoiceSurvivesARestartAndDefaultsToSavingCopies()
    {
        using var folder = new TempFolder();
        string path = folder.Combine("nested", "save-file-copies.txt");
        Assert.True(FileCopyPreference.Read(path));
        Assert.True(FileCopyPreference.Save(false, path));
        Assert.False(FileCopyPreference.Read(path));
        Assert.True(FileCopyPreference.Save(true, path));
        Assert.True(FileCopyPreference.Read(path));
    }

    [Fact]
    public void LockedPreferenceReportsFailureAndPreservesThePreviousChoice()
    {
        using var folder = new TempFolder();
        string path = folder.Combine("save-file-copies.txt");
        Assert.True(FileCopyPreference.Save(false, path));
        using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.False(FileCopyPreference.Save(true, path));
        Assert.False(FileCopyPreference.Read(path));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
        Assert.True(FileCopyPreference.Save(true, path));
        Assert.True(FileCopyPreference.Read(path));
    }

    [Theory]
    [InlineData("")]
    [InlineData("damaged")]
    public void UnreadableChoiceSavesCopies(string content)
    {
        using var folder = new TempFolder();
        string path = folder.Combine("save-file-copies.txt");
        File.WriteAllText(path, content);
        Assert.True(FileCopyPreference.Read(path));
    }
}
