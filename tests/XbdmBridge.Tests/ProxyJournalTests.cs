using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class ProxyJournalTests
{
    [Fact]
    public void JournalRetainsBeyondFormerEventLimitAndBoundsLiveTail()
    {
        string directory = Path.Combine(Path.GetTempPath(), "xbdmbridge-journal-" + Guid.NewGuid().ToString("N"));
        var capture = new ResearchCapture(new TransportLimits(), directory);
        try
        {
            var connection = ConnectionId.New();
            Assert.True(capture.Event(default, "proxy-session"));
            Assert.True(capture.Mark("Mock scan"));
            for (int i = 0; i < 17000; i++)
            {
                Assert.True(capture.Raw(connection, TrafficDirection.SimulatorToClient, i, [(byte)(i & 255)]));
                Assert.True(capture.Event(connection, "proxy-forwarded", detail: $"offset={i}; length=1"));
            }
            var usage = capture.Usage;
            Assert.Equal(34002, usage.Events);
            Assert.Equal(17000, usage.RawBytes);
            Assert.Equal(0L, usage.LostEvents);
            var recent = capture.ReadRecent(0, 10000);
            Assert.Equal(512, recent.Entries.Length);
            Assert.Equal(34002, recent.RetainedCount);
            Assert.Equal(33490L, recent.Entries[0].Sequence);
            Assert.Throws<InvalidOperationException>(() => capture.ReadNext(0, 1));
            capture.CompleteJournal();
            var session = capture.SnapshotSession();
            Assert.Equal(34002, session.Entries.Count);
            Assert.Equal("Mock scan", session.Entries[1].Detail);
            Assert.Equal("00", session.Entries[2].Hex);
            Assert.Equal(16999L, session.Entries[^2].Traffic!.Offset);
            var lines = File.ReadLines(usage.JournalPath!);
            using var header = JsonDocument.Parse(lines.First());
            Assert.Equal("xbdmbridge-proxy-journal", header.RootElement.GetProperty("format").GetString());
            using var footer = JsonDocument.Parse(lines.Last());
            Assert.Equal("journal-end", footer.RootElement.GetProperty("kind").GetString());
            Assert.Equal(34002, footer.RootElement.GetProperty("retainedEvents").GetInt32());
            Assert.Equal(0L, footer.RootElement.GetProperty("lostEvents").GetInt64());
            string archive = Path.Combine(directory, "legacy.json");
            SessionArchive.SaveNew(archive, session);
            Assert.Equal(session.Entries.ToArray(), SessionArchive.Load(archive).Entries.ToArray());
        }
        finally
        {
            capture.CompleteJournal();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void LargeJournalCannotAccidentallyBecomeAnUnboundedSnapshot()
    {
        string directory = Path.Combine(Path.GetTempPath(), "xbdmbridge-journal-" + Guid.NewGuid().ToString("N"));
        var capture = new ResearchCapture(new TransportLimits(), directory);
        try
        {
            var connection = ConnectionId.New();
            for (int i = 0; i <= SessionArchive.MaxEntries; i++)
                Assert.True(capture.Event(connection, "mock"));
            Assert.Throws<InvalidDataException>(() => capture.SnapshotSession());
            Assert.Equal(SessionArchive.MaxEntries + 1, capture.Usage.Events);
            Assert.Equal(0L, capture.LostEvents);
        }
        finally
        {
            capture.CompleteJournal();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void DiskWriteFailureIsStickyAndDoesNotClaimUnstoredBytes()
    {
        var id = SessionId.New();
        using var stream = new FailingStream();
        var journal = new ProxyCaptureJournal(("mock.jsonl", stream), id, 100000);
        var capture = new ResearchCapture(new TransportLimits(), journal, id);
        Assert.True(capture.Event(default, "proxy-session"));
        stream.Fail = true;
        Assert.False(capture.Raw(ConnectionId.New(), TrafficDirection.ClientToSimulator, 0, [1, 2]));
        Assert.False(capture.Event(default, "later"));
        Assert.Equal(1, capture.Usage.Events);
        Assert.Equal(0, capture.Usage.RawBytes);
        Assert.Equal(2L, capture.LostEvents);
        Assert.Contains("disk full", capture.Usage.StorageError!);
        capture.CompleteJournal();
        Assert.False(capture.Usage.Finalized);
    }

    [Fact]
    public void EncodedBudgetRefusesFurtherRecordsButRetainsFooter()
    {
        var id = SessionId.New();
        using var stream = new MemoryStream();
        var journal = new ProxyCaptureJournal(("mock.jsonl", stream), id, 4096);
        var capture = new ResearchCapture(new TransportLimits(), journal, id);
        Assert.True(capture.Event(default, "proxy-session"));
        Assert.False(capture.Event(default, "mock", detail: new string('a', 4096)));
        Assert.Equal(1, capture.Usage.Events);
        Assert.Equal(1L, capture.LostEvents);
        capture.CompleteJournal();
        Assert.True(capture.Usage.Finalized);
        var lines = System.Text.Encoding.UTF8.GetString(stream.ToArray()).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        using var footer = JsonDocument.Parse(lines[^1]);
        Assert.Equal(1L, footer.RootElement.GetProperty("lostEvents").GetInt64());
    }

    [Fact]
    public async Task DiskProxyRelaysAndFinalizesJournalWithoutChangingBytes()
    {
        string directory = Path.Combine(Path.GetTempPath(), "xbdmbridge-journal-" + Guid.NewGuid().ToString("N"));
        using var upstream = new TcpListener(IPAddress.Loopback, 0);
        upstream.Start();
        try
        {
            await using var proxy = new CaptureProxy(new ListenerOptions(0), (IPEndPoint)upstream.LocalEndpoint,
                journalDirectory: directory);
            Assert.True(proxy.TryStart(out var error), error);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            var token = timeout.Token;
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, proxy.Port, token);
            using var console = await upstream.AcceptTcpClientAsync(token);
            var a = client.GetStream();
            var b = console.GetStream();
            byte[] request = "mock\r\n"u8.ToArray();
            await a.WriteAsync(request, token);
            byte[] received = new byte[request.Length];
            await b.ReadExactlyAsync(received, token);
            Assert.Equal(request, received);
            byte[] payload = Enumerable.Range(0, 65536).Select(i => (byte)(i & 255)).ToArray();
            await b.WriteAsync(payload, token);
            received = new byte[payload.Length];
            await a.ReadExactlyAsync(received, token);
            Assert.Equal(payload, received);
            client.Client.Shutdown(SocketShutdown.Send);
            console.Client.Shutdown(SocketShutdown.Send);
            while (proxy.ActiveConnections != 0) await Task.Delay(10, token);
            await proxy.DisposeAsync();
            var session = proxy.Capture.SnapshotSession();
            Assert.Equal(0L, session.LostEvents);
            Assert.Equal(Convert.ToHexString(payload), string.Concat(session.Entries
                .Where(e => e.Traffic?.Direction == TrafficDirection.SimulatorToClient).Select(e => e.Hex)));
            Assert.Contains("\"kind\":\"journal-end\"", File.ReadLines(proxy.Capture.Usage.JournalPath!).Last());
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public async Task UnsupportedBinaryStillRelaysBothDirectionsThroughHalfClose()
    {
        string directory = Path.Combine(Path.GetTempPath(), "xbdmbridge-journal-" + Guid.NewGuid().ToString("N"));
        using var upstream = new TcpListener(IPAddress.Loopback, 0);
        upstream.Start();
        try
        {
            await using var proxy = new CaptureProxy(new ListenerOptions(0), (IPEndPoint)upstream.LocalEndpoint,
                journalDirectory: directory);
            Assert.True(proxy.TryStart(out var error), error);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var token = timeout.Token;
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, proxy.Port, token);
            using var console = await upstream.AcceptTcpClientAsync(token);
            var toolStream = client.GetStream();
            var consoleStream = console.GetStream();

            byte[] greeting = "201- mock console\r\n"u8.ToArray();
            byte[] request = "unknownblob\r\n"u8.ToArray();
            byte[] header = "203- binary response follows\r\n"u8.ToArray();
            byte[] consolePayload = [0x00, 0xff, 0x0d, 0x0a, .. "200- fake status\r\n"u8];
            byte[] toolFollowOn = [0xff, 0x00, 0x0d, 0x0a, .. "dmversion\r\n"u8];
            byte[] consoleFollowOn = [0xfe, 0x00, .. "200- later mock status\r\n"u8];

            await Transfer(consoleStream, toolStream, greeting);
            await Transfer(toolStream, consoleStream, request.AsMemory(0, 4));
            await Transfer(toolStream, consoleStream, request.AsMemory(4));
            await Transfer(consoleStream, toolStream, header.AsMemory(0, 2));
            byte[] coalescedResponse = [.. header.AsSpan(2), .. consolePayload];
            await Transfer(consoleStream, toolStream, coalescedResponse);
            await Transfer(toolStream, consoleStream, toolFollowOn);

            client.Client.Shutdown(SocketShutdown.Send);
            Assert.Equal(0, await consoleStream.ReadAsync(new byte[1], token));
            await Transfer(consoleStream, toolStream, consoleFollowOn);
            console.Client.Shutdown(SocketShutdown.Send);
            Assert.Equal(0, await toolStream.ReadAsync(new byte[1], token));
            while (proxy.ActiveConnections != 0) await Task.Delay(10, token);
            await proxy.DisposeAsync().AsTask().WaitAsync(token);

            string path = proxy.Capture.Usage.JournalPath!;
            var session = proxy.Capture.SnapshotSession();
            byte[] expectedClientBytes = [.. request, .. toolFollowOn];
            byte[] expectedConsoleBytes = [.. greeting, .. header, .. consolePayload, .. consoleFollowOn];
            Assert.Equal(Convert.ToHexString(expectedClientBytes), RawHex(TrafficDirection.ClientToSimulator));
            Assert.Equal(Convert.ToHexString(expectedConsoleBytes), RawHex(TrafficDirection.SimulatorToClient));

            var report = ProxyDiscovery.Analyze(path, token);
            Assert.True(report.Journal.Finalized);
            Assert.Equal(0L, report.Journal.LostEvents);
            Assert.Null(report.Journal.StorageError);
            Assert.Equal((long)expectedClientBytes.Length + expectedConsoleBytes.Length, report.Journal.RawBytes);
            // Discovery validates contiguous source and send ranges independently for each direction.
            Assert.Equal(0L, report.UnconfirmedForwardBytes);
            Assert.Equal(1, report.UnsupportedStreams);
            Assert.Equal(new ProxyCommandSummary("unknownblob", 1, 0, 0, 1, 0), Assert.Single(report.Commands));
            var stop = Assert.Single(report.DecoderStops);
            var page = ProxyRawEvents.Browse(path, new(Connection: stop.Connection.ToString(),
                FirstSequence: stop.SourceSequence, LastSequence: stop.SourceSequence), cancellation: token);
            var raw = Assert.Single(page.Rows).Entry;
            Assert.Equal(session.Entries[(int)stop.SourceSequence], raw);
            var stoppedTraffic = Assert.IsType<TrafficMetadata>(raw.Traffic);
            Assert.Equal(TrafficDirection.SimulatorToClient, stoppedTraffic.Direction);
            long headerEnd = greeting.Length + header.Length - 1;
            Assert.InRange(headerEnd, stoppedTraffic.Offset, stoppedTraffic.Offset + stoppedTraffic.Length - 1);

            string RawHex(TrafficDirection direction) => string.Concat(session.Entries
                .Where(e => e.Traffic?.Direction == direction).Select(e => e.Hex));

            async Task Transfer(NetworkStream source, NetworkStream destination, ReadOnlyMemory<byte> bytes)
            {
                await source.WriteAsync(bytes, token);
                var received = new byte[bytes.Length];
                await destination.ReadExactlyAsync(received, token);
                Assert.Equal(bytes.ToArray(), received);
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private sealed class FailingStream : MemoryStream
    {
        public bool Fail { get; set; }
        public override void Write(ReadOnlySpan<byte> buffer)
        {
            if (Fail) throw new IOException("mock disk full");
            base.Write(buffer);
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            if (Fail) throw new IOException("mock disk full");
            base.Write(buffer, offset, count);
        }
    }
}
