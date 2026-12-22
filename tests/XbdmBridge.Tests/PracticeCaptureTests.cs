using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class PracticeCaptureTests
{
    [Fact]
    public void PracticeArchiveRoundTripsWithExpectedScopeAndScriptedEvidence()
    {
        var directory = Directory.CreateTempSubdirectory("xbdmbridge-practice-");
        try
        {
            var sample = PracticeCapture.Create();
            Assert.Equal(PracticeCapture.Provenance, sample.Entries[0].Detail);
            Assert.Equal(0L, sample.LostEvents);
            Assert.NotEqual(sample.Id, PracticeCapture.Create().Id);
            var path = Path.Combine(directory.FullName, "practice.json");
            SessionArchive.SaveNew(path, sample);
            var loaded = SessionArchive.Load(path);
            var scope = Assert.Single(GuidedActivity.FromArchive(loaded).Investigations);
            Assert.True(scope.Finished);
            Assert.Equal(PracticeCapture.Investigation, scope.Name);
            Assert.Equal(4L, scope.RequestEvents);
            Assert.Equal(4L, scope.SentEvents);
            var outcomes = Assert.IsType<SimulatorOutcomeCounts>(scope.SimulatorOutcomes);
            Assert.Equal(4L, outcomes.Sent);
            Assert.Equal(1L, outcomes.SentWithErrorStatus);
            Assert.Equal(0L, outcomes.WithoutCorrelatedTerminal);
            Assert.Equal(1L, scope.Commands.Single(command => command.Command == "(unknown)").Requests);
            var transactions = new TransactionIndex();
            transactions.Apply(loaded.Entries);
            var read = transactions.Snapshot().Single(row => row.Command.StartsWith("getmem ", StringComparison.Ordinal));
            Assert.Contains("3031303230333034", read.ResponseHex);
            var unknown = transactions.Snapshot().Single(row => row.Command == "practice_unknown");
            Assert.StartsWith("400- bad parameter", CaptureSearch.ResponsePreview(unknown));
        }
        finally { directory.Delete(true); }
    }
}
