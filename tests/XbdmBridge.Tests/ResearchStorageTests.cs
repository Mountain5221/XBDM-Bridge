using XbdmBridge.Core;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class ResearchStorageTests
{
    [Fact]
    public void UsesPerUserDefaultAndSupportsExplicitRestartChoices()
    {
        var directory = Directory.CreateTempSubdirectory("xbdmbridge-storage-");
        try
        {
            string repo = Path.Combine(directory.FullName, "repo");
            string build = Path.Combine(repo, "bin");
            string standalone = Path.Combine(directory.FullName, "standalone");
            string appData = Path.Combine(directory.FullName, "appdata");
            string custom = Path.Combine(directory.FullName, "custom");
            Directory.CreateDirectory(build);
            Directory.CreateDirectory(standalone);
            File.WriteAllText(Path.Combine(repo, "XbdmBridge.slnx"), "");
            Assert.Equal(Path.Combine(appData, "XbdmBridge"), ResearchStorage.Resolve(build, appData, ResearchStorage.ReadChoice(build)).Root);
            Assert.Equal(repo, ResearchStorage.Resolve(build, appData, new("custom", repo)).Root);
            Assert.Equal(Path.Combine(appData, "XbdmBridge"), ResearchStorage.Resolve(standalone, appData, new("default")).Root);
            ResearchStorage.SaveChoice(standalone, appData, new("portable"));
            Assert.Equal(Path.Combine(standalone, "research-data"), ResearchStorage.Resolve(standalone, appData, ResearchStorage.ReadChoice(standalone)).Root);
            ResearchStorage.SaveChoice(standalone, appData, new("custom", custom));
            Assert.Equal(custom, ResearchStorage.Resolve(standalone, appData, ResearchStorage.ReadChoice(standalone)).Root);
            Assert.True(File.Exists(Path.Combine(repo, "XbdmBridge.slnx")));
            Assert.Throws<ArgumentException>(() => ResearchStorage.Resolve(build, appData, new("custom", "relative")));
            Assert.Throws<InvalidDataException>(() => ResearchStorage.Resolve(build, appData, new("unknown")));
            File.WriteAllText(Path.Combine(standalone, ResearchStorage.SettingsName), "{");
            Assert.Throws<InvalidDataException>(() => ResearchStorage.ReadChoice(standalone));
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("captures-local", "a.jsonl", true)]
    [InlineData("captures-local/retained-downloads", "a.local.json", true)]
    [InlineData("sessions-local", "a.JSON", true)]
    [InlineData("data/session-annotations", "a.json", true)]
    [InlineData("captures-local", "readme.txt", false)]
    [InlineData("references-local", "a.json", false)]
    public void NoticesOnlyEarlierDataInTheCheckout(string folder, string file, bool expected)
    {
        var directory = Directory.CreateTempSubdirectory("xbdmbridge-storage-earlier-");
        try
        {
            string build = Directory.CreateDirectory(Path.Combine(directory.FullName, "src", "bin")).FullName;
            Directory.CreateDirectory(Path.Combine(directory.FullName, folder));
            File.WriteAllText(Path.Combine(directory.FullName, folder, file), "synthetic");
            // Without the solution file this is not a checkout.
            Assert.Null(ResearchStorage.EarlierCheckoutNotice(build, new("default")));
            File.WriteAllText(Path.Combine(directory.FullName, "XbdmBridge.slnx"), "");
            var notice = ResearchStorage.EarlierCheckoutNotice(build, new("default"));
            if (expected) Assert.Contains(directory.FullName, notice);
            else Assert.Null(notice);
            Assert.Null(ResearchStorage.EarlierCheckoutNotice(build, new("portable")));
            Assert.Null(ResearchStorage.EarlierCheckoutNotice(build, new("custom", directory.FullName)));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void ASolutionFileDoesNotChangeTheDefaultRoot()
    {
        var directory = Directory.CreateTempSubdirectory("xbdmbridge-storage-marker-");
        try
        {
            string repo = Path.Combine(directory.FullName, "repo");
            string build = Path.Combine(repo, "src", "bin");
            string appData = Path.Combine(directory.FullName, "appdata");
            Directory.CreateDirectory(build);
            File.WriteAllText(Path.Combine(repo, "Other.slnx"), "");
            Assert.Equal(Path.Combine(appData, "XbdmBridge"), ResearchStorage.Resolve(build, appData, new("default")).Root);
            File.WriteAllText(Path.Combine(repo, "XbdmBridge.slnx"), "");
            Assert.Equal(Path.Combine(appData, "XbdmBridge"), ResearchStorage.Resolve(build, appData, new("default")).Root);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public void DefaultPathDoesNotCreateOrMoveFolders()
    {
        var root = Directory.CreateTempSubdirectory("xbdmbridge-storage-");
        try
        {
            var other = root.CreateSubdirectory("Other");
            string current = Path.Combine(root.FullName, "XbdmBridge");
            Assert.Equal(current, ResearchStorage.LocalDataRoot(root.FullName));
            Assert.False(Directory.Exists(current));
            Assert.True(Directory.Exists(other.FullName));
        }
        finally { root.Delete(recursive: true); }
    }
}
