using System.IO;
using XbdmBridge.Core;
using Xunit;

namespace XbdmBridge.App.Tests;

// Only the eligibility check is tested; tests never move files to the Recycle Bin.
public sealed class RecordingDeletionTests
{
    [Fact]
    public void AllowsRecordingsDirectlyInsideActiveStorage()
    {
        using var folder = new TempFolder();
        var paths = new ResearchPaths(folder.Path);
        Assert.Null(RecordingDeletion.Refusal(paths, Create(paths.Captures, "proxy-capture.jsonl")));
        Assert.Null(RecordingDeletion.Refusal(paths, Create(paths.Sessions, "practice-v1-sample.json")));
    }

    [Fact]
    public void RefusesFilesOutsideStorageOrOfOtherKinds()
    {
        using var folder = new TempFolder();
        var paths = new ResearchPaths(folder.Combine("root"));
        Assert.NotNull(RecordingDeletion.Refusal(paths, Create(folder.Path, "outside.jsonl")));
        Assert.NotNull(RecordingDeletion.Refusal(paths, Create(Path.Combine(paths.Captures, "retained-downloads"), "copy.json")));
        Assert.NotNull(RecordingDeletion.Refusal(paths, Create(paths.Captures, "notes.txt")));
        Assert.NotNull(RecordingDeletion.Refusal(paths, Path.Combine(paths.Captures, "missing.jsonl")));
        Assert.NotNull(RecordingDeletion.Refusal(paths, "proxy-capture.jsonl"));
        Assert.NotNull(RecordingDeletion.Refusal(paths, Path.Combine(paths.Captures, "..", "escape.jsonl")));
    }

    private static string Create(string directory, string name)
    {
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        File.WriteAllText(path, "{}");
        return path;
    }
}
