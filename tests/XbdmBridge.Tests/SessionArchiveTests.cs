using System.Text.Json;
using System.Text.Json.Nodes;
using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class SessionArchiveTests
{
    [Fact]
    public void RoundTripPreservesRawPrefixMarkersAndGapCountWithoutOverwrite()
    {
        var directory = Directory.CreateTempSubdirectory("XbdmBridge-session-");
        try
        {
            var path = Path.Combine(directory.FullName, "capture.json");
            var capture = new ResearchCapture(new TransportLimits { CaptureBytes = 3 });
            var connection = ConnectionId.New();
            Assert.True(capture.Mark("Console read"));
            Assert.False(capture.Raw(connection, TrafficDirection.ClientToSimulator, 0, [0, 255, 13, 10]));
            var original = capture.SnapshotSession();
            Assert.True(capture.Mark("A later action"));

            SessionArchive.SaveNew(path, original);
            Assert.ThrowsAny<IOException>(() => SessionArchive.SaveNew(path, capture.SnapshotSession()));
            Assert.Equal(path, Assert.Single(Directory.GetFiles(directory.FullName)));
            var loaded = SessionArchive.Load(path);
            Assert.Equal(original.Id, loaded.Id);
            Assert.Equal(1, loaded.LostEvents);
            Assert.Equal(original.Entries, loaded.Entries);
            Assert.Equal("00FF0D", loaded.Entries[1].Hex);
            Assert.Equal(loaded.Entries[0].Action, loaded.Entries[1].Action);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void PreviousCliSchemaLoadsAndRejectsInconsistentRawData()
    {
        var directory = Directory.CreateTempSubdirectory("XbdmBridge-legacy-session-");
        try
        {
            var capture = new ResearchCapture(new TransportLimits());
            Assert.True(capture.Raw(ConnectionId.New(), TrafficDirection.SimulatorToClient, 0, [13, 10]));
            var json = JsonSerializer.Serialize(new
            {
                schema = 1,
                session = capture.Session,
                entries = capture.Snapshot(),
                lostEvents = capture.LostEvents
            });
            var path = Path.Combine(directory.FullName, "old-cli.json");
            File.WriteAllText(path, json);
            Assert.Equal("0D0A", Assert.Single(SessionArchive.Load(path).Entries).Hex);

            var document = JsonNode.Parse(json)!;
            document["entries"]![0]!["Hex"] = "0D";
            File.WriteAllText(path, document.ToJsonString());
            Assert.Throws<InvalidDataException>(() => SessionArchive.Load(path));
            document["entries"]![0]!["Hex"] = "0DZZ";
            File.WriteAllText(path, document.ToJsonString());
            Assert.Throws<InvalidDataException>(() => SessionArchive.Load(path));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData("""{"schema":2,"session":{"Value":"275b227b-139a-4832-a7a3-bef138458156"},"entries":[],"lostEvents":0}""")]
    [InlineData("""{"schema":1,"schema":1,"session":{"Value":"275b227b-139a-4832-a7a3-bef138458156"},"entries":[],"lostEvents":0}""")]
    [InlineData("""{"schema":1,"session":{"Value":"275b227b-139a-4832-a7a3-bef138458156"},"entries":[],"lostEvents":-1}""")]
    [InlineData("""{"schema":1,"session":{"Value":"275b227b-139a-4832-a7a3-bef138458156"},"entries":[{}],"lostEvents":0}""")]
    public void InvalidSessionMetadataIsRejected(string json)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json);
            Assert.Throws<InvalidDataException>(() => SessionArchive.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
