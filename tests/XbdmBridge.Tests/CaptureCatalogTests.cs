using XbdmBridge.Core;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class CaptureCatalogTests
{
    [Theory]
    [InlineData("proxy", "Proxy recording", "Proxy recording")]
    [InlineData("simulator", "Older simulator recording", "Other recording")]
    public void ReadsGeneratedJournalNameAsAHint(string prefix, string title, string source)
    {
        var name = $"{prefix}-20261213-174501-456-0123456789abcdef0123456789abcdef.jsonl";
        var modified = new DateTime(2026, 12, 14, 2, 0, 0, DateTimeKind.Utc);
        var entry = new CaptureCatalogEntry(name, modified);
        Assert.Equal(title, entry.DisplayName);
        Assert.Equal(source, entry.SourceHint);
        Assert.Equal(new DateTime(2026, 12, 13, 17, 45, 1, 456, DateTimeKind.Utc), entry.ListedUtc);
        Assert.Equal(DateTimeKind.Utc, entry.ListedUtc.Kind);
        Assert.True(entry.Matches("2026-12-13"));
        Assert.False(entry.Matches("2026-12-14"));
    }

    [Fact]
    public void ReusesFileMetadataWhenTheNameCannotIdentifyTheCapture()
    {
        var modified = new DateTime(2026, 12, 14, 2, 0, 0, DateTimeKind.Utc);
        var renamed = new CaptureCatalogEntry("proxy-unknown.jsonl", modified);
        Assert.Equal("proxy-unknown", renamed.DisplayName);
        Assert.Equal("Other recording", renamed.SourceHint);
        Assert.Null(renamed.FilenameStartUtc);
        Assert.Equal(modified, renamed.ListedUtc);

        var archive = new CaptureCatalogEntry("practice-v1-01234567-89ab-cdef-0123-456789abcdef.json", modified);
        Assert.Equal("Practice recording", archive.DisplayName);
        Assert.Equal("Scripted practice", archive.SourceHint);
        Assert.Null(archive.FilenameStartUtc);
        Assert.True(archive.Matches("scripted"));

        var exported = new CaptureCatalogEntry("capture-20261213-174501-456-01234567.json", modified);
        Assert.Equal("Portable recording", exported.DisplayName);
        Assert.Null(exported.FilenameStartUtc);
        Assert.Equal(modified, exported.ListedUtc);
    }

    [Fact]
    public void ListsBothFormatsWithoutReadingOrChangingEvidence()
    {
        var paths = new ResearchPaths(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            Assert.Empty(CaptureCatalog.Discover(paths).Entries);
            Directory.CreateDirectory(paths.Captures);
            Directory.CreateDirectory(paths.Sessions);
            var journal = Path.Combine(paths.Captures, "one.jsonl");
            var archive = Path.Combine(paths.Sessions, "two.JSON");
            File.WriteAllText(journal, "inert invalid journal");
            File.WriteAllText(archive, "inert invalid archive");
            File.WriteAllText(Path.Combine(paths.Captures, "ignore.bin"), "not a capture");
            Directory.CreateDirectory(Path.Combine(paths.Captures, "retained-downloads"));
            File.WriteAllText(Path.Combine(paths.Captures, "retained-downloads", "artifact.json"), "not a capture");
            var result = CaptureCatalog.Discover(paths);
            Assert.False(result.Truncated);
            Assert.Equal(2, result.Entries.Count);
            Assert.Contains(result.Entries, entry => entry.FullPath == journal && entry.FormatLabel == "Recording file (.jsonl)");
            Assert.Contains(result.Entries, entry => entry.FullPath == archive && entry.FormatLabel == "Portable archive");
            Assert.Equal("inert invalid journal", File.ReadAllText(journal));
            Assert.Equal("inert invalid archive", File.ReadAllText(archive));
        }
        finally { if (Directory.Exists(paths.Root)) Directory.Delete(paths.Root, true); }
    }

    [Fact]
    public void ReportsBoundAndHonorsCancellation()
    {
        var paths = new ResearchPaths(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        try
        {
            Directory.CreateDirectory(paths.Captures);
            for (var i = 0; i <= CaptureCatalog.LimitPerDirectory; i++)
            {
                var path = Path.Combine(paths.Captures, $"{i:D3}.jsonl");
                File.WriteAllText(path, "");
                File.SetLastWriteTimeUtc(path, DateTime.UnixEpoch.AddSeconds(i));
            }
            var result = CaptureCatalog.Discover(paths);
            Assert.True(result.Truncated);
            Assert.Equal(CaptureCatalog.LimitPerDirectory, result.Entries.Count);
            Assert.Equal($"{CaptureCatalog.LimitPerDirectory:D3}.jsonl", result.Entries[0].Name);
            Assert.Equal("001.jsonl", result.Entries[^1].Name);
            Assert.Throws<OperationCanceledException>(() => CaptureCatalog.Discover(paths, new CancellationToken(true)));
        }
        finally { Directory.Delete(paths.Root, true); }
    }
}
