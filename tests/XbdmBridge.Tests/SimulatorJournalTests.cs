using System.Security.Cryptography;
using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class SimulatorJournalTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HistoricalSimulatorJournalRetainsTaggedFileEvidence(bool completeUpload)
    {
        var directory = Directory.CreateTempSubdirectory("xbdmbridge-legacy-evidence-");
        var capture = new ResearchCapture(new TransportLimits(), directory.FullName, simulator: true);
        var connection = ConnectionId.New();
        var upload = RequestId.New();
        var download = RequestId.New();
        const string remotePath = @"Hdd:\demo.bin";
        byte[] payload = [0, 13, 10, 46, 255];
        byte[] retainedUpload = completeUpload ? payload : payload[..2];
        ReadOnlySpan<byte> readiness = "204- send binary data\r\n"u8;
        ReadOnlySpan<byte> terminal = "200- OK\r\n"u8;
        try
        {
            Assert.True(capture.Event(default, "simulator-session"));
            Assert.True(capture.Event(connection, "connected"));
            Assert.True(capture.Event(connection, "request", upload, "sendfile name=\"" + remotePath + "\" length=5"));
            Assert.True(capture.Event(connection, "decision", upload, "manual"));
            Assert.True(capture.Event(connection, "upload-ready", upload));
            Assert.True(capture.Raw(connection, TrafficDirection.SimulatorToClient, 0, readiness, upload));
            Assert.True(capture.Raw(connection, TrafficDirection.ClientToSimulator, 0, retainedUpload, upload));
            long responseOffset = readiness.Length;
            if (completeUpload)
            {
                Assert.True(capture.Event(connection, "upload-complete", upload));
                Assert.True(capture.Raw(connection, TrafficDirection.SimulatorToClient, responseOffset, terminal, upload));
                responseOffset += terminal.Length;
                Assert.True(capture.Event(connection, "request-sent", upload));
                Assert.True(capture.Event(connection, "request", download, "getfile name=\"" + remotePath + "\""));
                Assert.True(capture.Event(connection, "decision", download, "manual"));
                byte[] frame = [.. "203- binary response follows\r\n"u8, 5, 0, 0, 0, .. payload];
                Assert.True(capture.Raw(connection, TrafficDirection.SimulatorToClient, responseOffset, frame, download));
                Assert.True(capture.Event(connection, "request-sent", download));
            }
            else
                Assert.True(capture.Event(connection, "request-disconnected", upload));
            Assert.True(capture.Event(connection, "closed"));
            capture.CompleteJournal();

            string journal = capture.Usage.JournalPath!;
            byte[] original = File.ReadAllBytes(journal);
            string store = Path.Combine(directory.FullName, "retained");
            var transfers = FileTransferExplorer.Browse(journal);
            Assert.Equal("simulator", transfers.Mode);
            Assert.Equal(completeUpload ? 2 : 1, transfers.Rows.Count);
            var put = Assert.Single(transfers.Rows, row => row.Command == "sendfile");
            var savedUpload = UploadRetention.Retain(journal, put.RequestSequence, store);
            Assert.Equal(remotePath, savedUpload.Metadata.RemotePath);
            Assert.Equal(completeUpload, savedUpload.Metadata.PayloadComplete);
            Assert.Equal(completeUpload ? (int?)200 : null, savedUpload.Metadata.TerminalStatus);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(retainedUpload)), savedUpload.Metadata.Sha256);
            if (completeUpload)
            {
                var get = Assert.Single(transfers.Rows, row => row.Command == "getfile");
                var savedDownload = DownloadRetention.Retain(journal, get.RequestSequence, store);
                Assert.True(savedDownload.Metadata.FrameComplete);
                Assert.True(savedDownload.Metadata.CaptureFinalized);
                Assert.Null(savedDownload.Metadata.CaptureWideUnconfirmedForwardBytes);
                Assert.Equal(remotePath, savedDownload.Metadata.RemotePath);
                Assert.Equal(Convert.ToHexString(SHA256.HashData(payload)), savedDownload.Metadata.Sha256);
                Assert.Throws<ArgumentException>(() => DownloadRetention.Retain(journal, get.RequestSequence, store, requestOffset: 0));
            }
            var retained = RetainedFileCatalog.Browse(store);
            Assert.Equal(completeUpload ? 2 : 1, retained.Rows.Count);
            Assert.Equal(0, retained.InvalidArtifacts);
            var row = Assert.Single(retained.Rows, item => item.Direction == "Upload");
            string exported = Path.Combine(directory.FullName, row.SuggestedName);
            RetainedFileCatalog.ExportNew(row, exported);
            Assert.Equal(retainedUpload, File.ReadAllBytes(exported));
            Assert.Equal(original, File.ReadAllBytes(journal));
        }
        finally
        {
            capture.CompleteJournal();
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void SimulatorJournalRetainsMoreThanOriginalEventLimit()
    {
        string directory = Path.Combine(Path.GetTempPath(), "xbdmbridge-sim-" + Guid.NewGuid().ToString("N"));
        var capture = new ResearchCapture(new TransportLimits(), directory, simulator: true);
        try
        {
            Assert.True(capture.Event(default, "simulator-session"));
            for (int i = 0; i < 33000; i++) Assert.True(capture.Mark("mock"));
            capture.CompleteJournal();
            var usage = capture.Usage;
            Assert.Equal(33001, usage.Events);
            Assert.Equal(0L, usage.LostEvents);
            Assert.Equal(512, capture.ReadRecent(0, 10000).Entries.Length);
            var page = ProxyRawEvents.Browse(usage.JournalPath!, new(Kind: "action"), skip: 32999);
            Assert.Equal(33000L, page.MatchingCount);
            Assert.Single(page.Rows);
            Assert.True(page.Journal.Finalized);
            Assert.Throws<InvalidDataException>(() => ProxyJournalReader.Read(usage.JournalPath!));
        }
        finally { capture.CompleteJournal(); Directory.Delete(directory, recursive: true); }
    }
}
