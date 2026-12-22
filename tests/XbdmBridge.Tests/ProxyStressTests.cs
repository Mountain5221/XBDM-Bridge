using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;
using Xunit.Abstractions;

namespace XbdmBridge.Tests;

// Isolate the process-wide memory observations from other xUnit collections.
[CollectionDefinition("Proxy stress", DisableParallelization = true)]
public sealed class ProxyStressCollection { }

[Collection("Proxy stress")]
public sealed class ProxyStressTests(ITestOutputHelper output)
{
    private const int Clients = 2;
    private const int ReadsPerClient = 272;
    private const int StatusPerClient = 4200;
    private const int ReadSize = 65536;
    private static readonly byte[] Greeting = "201- connected\r\n"u8.ToArray();
    private static readonly byte[] ReadCommand = "getmemex addr=0x82000000 length=65536\r\n"u8.ToArray();
    private static readonly byte[] StatusCommand = "dmversion\r\n"u8.ToArray();
    private static readonly byte[] StatusResponse = "200- 2.0.21076.11\r\n"u8.ToArray();

    [Fact]
    [Trait("Category", "ProxyStress")]
    public async Task ConcurrentScanExceedsOldLimitsAndVerifiesJournal()
    {
        string directory = Path.Combine(Path.GetTempPath(), "xbdmbridge-stress-" + Guid.NewGuid().ToString("N"));
        using var upstream = new TcpListener(IPAddress.Loopback, 0);
        upstream.Start();
        try
        {
            await using var proxy = new CaptureProxy(new ListenerOptions(0), (IPEndPoint)upstream.LocalEndpoint,
                journalDirectory: directory);
            Assert.True(proxy.TryStart(out var error), error);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            var token = timeout.Token;
            using var process = Process.GetCurrentProcess();
            long startManaged = GC.GetTotalMemory(false), sampledManaged = startManaged;
            process.Refresh();
            long startWorkingSet = process.WorkingSet64, sampledWorkingSet = startWorkingSet;
            var frame = MakeFrame();
            var expectedIn = ExpectedHash(false, frame);
            var expectedOut = ExpectedHash(true, frame);
            using var first = await ConnectPair(proxy, upstream, token);
            using var second = await ConnectPair(proxy, upstream, token);
            Assert.True(proxy.Capture.Mark("Synthetic scan stress"));
            var clock = Stopwatch.StartNew();
            Task a = Exercise(first, frame, token);
            Task b = Exercise(second, frame, token);
            var traffic = Task.WhenAll(a, b);
            while (!traffic.IsCompleted)
            {
                var completed = await Task.WhenAny(traffic, Task.Delay(100, token));
                if (completed == traffic) break;
                token.ThrowIfCancellationRequested();
                sampledManaged = Math.Max(sampledManaged, GC.GetTotalMemory(false));
                process.Refresh();
                sampledWorkingSet = Math.Max(sampledWorkingSet, process.WorkingSet64);
            }
            await traffic;
            while (proxy.ActiveConnections != 0) await Task.Delay(10, token);
            clock.Stop();

            var usage = proxy.Capture.Usage;
            Assert.Equal(0L, usage.LostEvents);
            Assert.Null(usage.StorageError);
            Assert.Equal(0L, proxy.RefusedConnections);
            Assert.True(usage.RawBytes > 32 * 1024 * 1024);
            Assert.True(usage.Events > 32768);
            var tail = proxy.Capture.ReadRecent(0, 10000);
            Assert.Equal(512, tail.Entries.Length);
            Assert.Equal(usage.Events, tail.RetainedCount);
            Assert.Throws<InvalidDataException>(() => proxy.Capture.SnapshotSession());

            var stop = Stopwatch.StartNew();
            await proxy.DisposeAsync();
            stop.Stop();
            usage = proxy.Capture.Usage;
            Assert.Equal(0L, usage.LostEvents);
            Assert.Null(usage.StorageError);
            string path = usage.JournalPath!;
            long fileBytes = new FileInfo(path).Length;

            var hashes = new Dictionary<(ConnectionId, TrafficDirection), IncrementalHash>();
            ProxyJournalSummary journal;
            var analysis = Stopwatch.StartNew();
            try
            {
                journal = ProxyJournalReader.Read(path, entry =>
                {
                    if (entry.Traffic is not { } t) return;
                    var key = (entry.Connection, t.Direction);
                    if (!hashes.TryGetValue(key, out var hash))
                        hashes.Add(key, hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256));
                    hash.AppendData(Convert.FromHexString(entry.Hex!));
                }, token);
                Assert.Equal(Clients * 2, hashes.Count);
                foreach (var (key, hash) in hashes)
                    Assert.Equal(key.Item2 == TrafficDirection.ClientToSimulator ? expectedIn : expectedOut,
                        hash.GetHashAndReset());
            }
            finally
            {
                foreach (var hash in hashes.Values) hash.Dispose();
            }
            var report = ProxyDiscovery.Analyze(path, token);
            analysis.Stop();
            Assert.True(journal.Finalized);
            Assert.Equal(0L, journal.LostEvents);
            Assert.False(journal.TrailingPartialRecord);
            Assert.Equal(usage.Events, journal.Events);
            Assert.Equal((long)usage.RawBytes, journal.RawBytes);
            Assert.Equal(journal, report.Journal);
            Assert.Equal(Clients, report.Connections);
            Assert.Equal(1, report.Markers);
            Assert.Equal(0, report.UnsupportedStreams);
            Assert.Equal(0L, report.UnconfirmedForwardBytes);
            Assert.Equal(2, report.Commands.Count);
            long reads = Clients * ReadsPerClient, statuses = Clients * StatusPerClient;
            Assert.Equal(new ProxyCommandSummary("getmemex", reads, reads, 0, 0, reads * ReadSize),
                report.Commands.Single(c => c.Command == "getmemex"));
            Assert.Equal(new ProxyCommandSummary("dmversion", statuses, statuses, 0, 0, 0),
                report.Commands.Single(c => c.Command == "dmversion"));

            double mib = journal.RawBytes / 1048576.0;
            output.WriteLine($"PROXY STRESS: clients={Clients}; reads={reads}; status={statuses}; events={journal.Events}; gaps={journal.LostEvents}");
            output.WriteLine($"Raw={mib:F2} MiB; journal={fileBytes / 1048576.0:F2} MiB; relay={clock.Elapsed.TotalSeconds:F3}s; aggregate={mib / Math.Max(0.001, clock.Elapsed.TotalSeconds):F2} MiB/s");
            output.WriteLine($"Managed sampled baseline={startManaged / 1048576.0:F2} MiB; peak sample={sampledManaged / 1048576.0:F2} MiB");
            output.WriteLine($"Working set baseline={startWorkingSet / 1048576.0:F2} MiB; peak sample={sampledWorkingSet / 1048576.0:F2} MiB");
            output.WriteLine($"Stop/finalize={stop.Elapsed.TotalMilliseconds:F1}ms; validation+discovery={analysis.Elapsed.TotalSeconds:F3}s");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    [Trait("Category", "ProxyStress")]
    public async Task StopClosesConcurrentIdleConnectionsAndFinalizesJournal()
    {
        string directory = Path.Combine(Path.GetTempPath(), "xbdmbridge-stress-" + Guid.NewGuid().ToString("N"));
        using var upstream = new TcpListener(IPAddress.Loopback, 0);
        upstream.Start();
        try
        {
            await using var proxy = new CaptureProxy(new ListenerOptions(0), (IPEndPoint)upstream.LocalEndpoint,
                journalDirectory: directory);
            Assert.True(proxy.TryStart(out var error), error);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            var token = timeout.Token;
            using var first = await ConnectPair(proxy, upstream, token);
            using var second = await ConnectPair(proxy, upstream, token);
            foreach (var pair in new[] { first, second })
                await Transfer(pair.Upstream.GetStream(), pair.Tool.GetStream(), Greeting, new byte[Greeting.Length], token);
            Assert.Equal(2, proxy.ActiveConnections);
            var stop = Stopwatch.StartNew();
            await proxy.DisposeAsync().AsTask().WaitAsync(token);
            stop.Stop();
            Assert.Equal(0, proxy.ActiveConnections);
            var report = ProxyDiscovery.Analyze(proxy.Capture.Usage.JournalPath!, token);
            Assert.True(report.Journal.Finalized);
            Assert.Equal(0L, report.Journal.LostEvents);
            Assert.Equal(0L, report.UnconfirmedForwardBytes);
            Assert.Equal(2, report.Connections);
            Assert.Empty(report.Commands);
            foreach (var pair in new[] { first, second })
            {
                await AssertClosed(pair.Tool, token);
                await AssertClosed(pair.Upstream, token);
            }
            output.WriteLine($"PROXY STRESS idle stop/finalize: {stop.Elapsed.TotalMilliseconds:F1}ms");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static async Task AssertClosed(TcpClient client, CancellationToken token)
    {
        try { Assert.Equal(0, await client.GetStream().ReadAsync(new byte[1], token)); }
        catch (IOException ex) when (ex.InnerException is SocketException) { /* Peer reset also closes the stream. */ }
    }

    private sealed record Pair(TcpClient Tool, TcpClient Upstream) : IDisposable
    {
        public void Dispose() { Tool.Dispose(); Upstream.Dispose(); }
    }

    private static async Task<Pair> ConnectPair(CaptureProxy proxy, TcpListener upstream, CancellationToken token)
    {
        var tool = new TcpClient { NoDelay = true };
        try
        {
            await tool.ConnectAsync(IPAddress.Loopback, proxy.Port, token);
            var console = await upstream.AcceptTcpClientAsync(token);
            console.NoDelay = true;
            return new(tool, console);
        }
        catch { tool.Dispose(); throw; }
    }

    private static async Task Exercise(Pair pair, byte[] frame, CancellationToken token)
    {
        var tool = pair.Tool.GetStream();
        var console = pair.Upstream.GetStream();
        byte[] buffer = new byte[frame.Length];
        await Transfer(console, tool, Greeting, buffer, token);
        for (int i = 0; i < ReadsPerClient; i++)
        {
            await Transfer(tool, console, ReadCommand, buffer, token);
            await Transfer(console, tool, frame, buffer, token);
        }
        for (int i = 0; i < StatusPerClient; i++)
        {
            await Transfer(tool, console, StatusCommand, buffer, token);
            await Transfer(console, tool, StatusResponse, buffer, token);
        }
        pair.Tool.Client.Shutdown(SocketShutdown.Send);
        Assert.Equal(0, await console.ReadAsync(buffer.AsMemory(0, 1), token));
        pair.Upstream.Client.Shutdown(SocketShutdown.Send);
        Assert.Equal(0, await tool.ReadAsync(buffer.AsMemory(0, 1), token));
    }

    private static async Task Transfer(NetworkStream source, NetworkStream destination,
        byte[] expected, byte[] buffer, CancellationToken token)
    {
        // Concurrent read avoids assumptions about socket send-buffer capacity.
        var read = destination.ReadExactlyAsync(buffer.AsMemory(0, expected.Length), token).AsTask();
        await source.WriteAsync(expected.AsMemory(), token);
        await read;
        Assert.True(expected.AsSpan().SequenceEqual(buffer.AsSpan(0, expected.Length)),
            "Relayed bytes differ from mock source.");
    }

    private static byte[] MakeFrame()
    {
        ReadOnlySpan<byte> header = "203- binary response follows\r\n"u8;
        const int chunk = 1024, count = ReadSize / chunk;
        byte[] frame = new byte[header.Length + ReadSize + count * 2];
        header.CopyTo(frame);
        int offset = header.Length;
        for (int i = 0; i < count; i++)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(frame.AsSpan(offset, 2),
                (ushort)(chunk | (i == count - 1 ? 0x8000 : 0)));
            offset += 2;
            for (int j = 0; j < chunk; j++) frame[offset + j] = (byte)((i * 7 + j) & 255);
            offset += chunk;
        }
        return frame;
    }

    private static byte[] ExpectedHash(bool outbound, byte[] frame)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        if (outbound) hash.AppendData(Greeting);
        for (int i = 0; i < ReadsPerClient; i++) hash.AppendData(outbound ? frame : ReadCommand);
        for (int i = 0; i < StatusPerClient; i++) hash.AppendData(outbound ? StatusResponse : StatusCommand);
        return hash.GetHashAndReset();
    }
}
