using System.Net;
using System.Net.Sockets;
using System.Text;
using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class CaptureProxyTests
{
    [Theory]
    [InlineData("192.168.1.1", true)]
    [InlineData("10.0.0.1", true)]
    [InlineData("172.31.0.1", true)]
    [InlineData("127.0.0.1", true)]
    [InlineData("8.8.8.8", false)]
    [InlineData("0.0.0.0", false)]
    [InlineData("::1", false)]
    public void TargetValidation(string address, bool allowed) =>
        Assert.Equal(allowed, CaptureProxy.IsAllowedTarget(IPAddress.Parse(address)));

    [Fact]
    public void RejectsOwnListenerAsTarget() =>
        Assert.Throws<ArgumentException>(() => new CaptureProxy(new ListenerOptions(730),
            new IPEndPoint(IPAddress.Loopback, 730)));

    [Fact]
    public async Task FailedBindCreatesNoJournalAndCanBeRetried()
    {
        var directory = Directory.CreateTempSubdirectory("xbdmbridge-bind-");
        using var occupied = new TcpListener(IPAddress.Loopback, 0) { ExclusiveAddressUse = true };
        occupied.Start();
        int port = ((IPEndPoint)occupied.LocalEndpoint).Port;
        var target = new IPEndPoint(IPAddress.Loopback, port == 1 ? 2 : 1);
        try
        {
            await using var proxy = new CaptureProxy(new ListenerOptions(port), target, journalDirectory: directory.FullName);
            Assert.False(proxy.TryStart(out var error));
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.Empty(directory.GetFiles());
            occupied.Stop();
            Assert.True(proxy.TryStart(out error), error);
            await proxy.DisposeAsync();
            var journal = ProxyJournalReader.Read(Assert.Single(directory.GetFiles()).FullName);
            Assert.True(journal.Finalized);
            Assert.Equal(1, journal.Events);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task JournalSetupFailureReleasesTheBoundPort()
    {
        var directory = Directory.CreateTempSubdirectory("xbdmbridge-storage-");
        try
        {
            string blocked = Path.Combine(directory.FullName, "file-instead-of-folder");
            File.WriteAllText(blocked, "test");
            using var available = new TcpListener(IPAddress.Loopback, 0);
            available.Start();
            int port = ((IPEndPoint)available.LocalEndpoint).Port;
            available.Stop();
            var target = new IPEndPoint(IPAddress.Loopback, port == 1 ? 2 : 1);
            await using var proxy = new CaptureProxy(new ListenerOptions(port), target, journalDirectory: blocked);
            Assert.False(proxy.TryStart(out var error));
            Assert.False(string.IsNullOrWhiteSpace(error));
            Assert.Null(proxy.Capture.Usage.JournalPath);
            available.Start();
            Assert.Equal("test", File.ReadAllText(blocked));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task RelaysExactBytesBothWaysAndDrainsHalfClose()
    {
        using var upstream = new TcpListener(IPAddress.Loopback, 0);
        upstream.Start();
        await using var proxy = new CaptureProxy(new ListenerOptions(0), (IPEndPoint)upstream.LocalEndpoint);
        Assert.True(proxy.TryStart(out var error), error);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port, token);
        using var console = await upstream.AcceptTcpClientAsync(token);
        var toolStream = client.GetStream();
        var consoleStream = console.GetStream();
        Assert.True(proxy.Capture.Mark("Module explorer"));
        byte[] greeting = "201- real mock greeting\r\n"u8.ToArray();
        await consoleStream.WriteAsync(greeting, token);
        var received = new byte[greeting.Length];
        await toolStream.ReadExactlyAsync(received, token);
        Assert.Equal(greeting, received);
        byte[] request = "getmemex addr=0x82000000 length=4\r\n"u8.ToArray();
        await toolStream.WriteAsync(request.AsMemory(0, 7), token);
        await toolStream.WriteAsync(request.AsMemory(7), token);
        received = new byte[request.Length];
        await consoleStream.ReadExactlyAsync(received, token);
        Assert.Equal(request, received);
        client.Client.Shutdown(SocketShutdown.Send);
        Assert.Equal(0, await consoleStream.ReadAsync(new byte[1], token));
        byte[] response = [0, 128, 13, 10, 255, 0];
        await consoleStream.WriteAsync(response, token);
        console.Client.Shutdown(SocketShutdown.Send);
        received = new byte[response.Length];
        await toolStream.ReadExactlyAsync(received, token);
        Assert.Equal(response, received);
        Assert.Equal(0, await toolStream.ReadAsync(new byte[1], token));
        while (proxy.ActiveConnections != 0) await Task.Delay(10, token);
        var session = proxy.Capture.SnapshotSession();
        Assert.Equal(0L, session.LostEvents);
        Assert.Single(session.Entries, e => e.Kind == "proxy-session");
        Assert.Equal(Convert.ToHexString(request), StreamHex(TrafficDirection.ClientToSimulator));
        Assert.Equal(Convert.ToHexString(greeting.Concat(response).ToArray()), StreamHex(TrafficDirection.SimulatorToClient));
        Assert.Contains(session.Entries, e => e.Kind == "proxy-forwarded");
        Assert.All(session.Entries.Where(e => e.Kind == "raw"), e => Assert.NotNull(e.Action));
        string directory = Path.Combine(Path.GetTempPath(), "xbdmbridge-proxy-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            string archive = Path.Combine(directory, "capture.json");
            SessionArchive.SaveNew(archive, session);
            var reopened = SessionArchive.Load(archive);
            Assert.Equal(session.Id, reopened.Id);
            Assert.Equal(session.LostEvents, reopened.LostEvents);
            Assert.Equal(session.Entries.ToArray(), reopened.Entries.ToArray());
        }
        finally { Directory.Delete(directory, recursive: true); }
        string StreamHex(TrafficDirection direction) => string.Concat(session.Entries
            .Where(e => e.Traffic?.Direction == direction).Select(e => e.Hex));
    }

    [Fact]
    public async Task ModulesResponseIsForwardedWithoutBufferingOrEditing()
    {
        const string greeting = "201- connected\r\n";
        const string header = "202- multiline response follows\r\n";
        const string row = "name=\"example.xex\" base=0x82000000 size=0x02000000\r\n";
        const string tail = ".\r\n200- bye\r\n";

        using var upstream = new TcpListener(IPAddress.Loopback, 0);
        upstream.Start();
        await using var proxy = new CaptureProxy(new ListenerOptions(0), (IPEndPoint)upstream.LocalEndpoint);
        Assert.True(proxy.TryStart(out var error), error);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port, token);
        using var console = await upstream.AcceptTcpClientAsync(token);
        var tool = client.GetStream();
        var target = console.GetStream();
        await target.WriteAsync(Encoding.ASCII.GetBytes(greeting), token);
        await Read(tool, greeting);
        await tool.WriteAsync("MODULES\r\n"u8.ToArray(), token);
        await Read(target, "MODULES\r\n");
        // The client must see the rows while the multiline response is still open.
        await target.WriteAsync(Encoding.ASCII.GetBytes(header + row), token);
        await Read(tool, header + row);
        await target.WriteAsync(".\r\n"u8.ToArray(), token);
        await Read(tool, ".\r\n");
        await tool.WriteAsync("BYE\r\n"u8.ToArray(), token);
        await Read(target, "BYE\r\n");
        await target.WriteAsync("200- bye\r\n"u8.ToArray(), token);
        await Read(tool, "200- bye\r\n");
        client.Client.Shutdown(SocketShutdown.Send);
        console.Client.Shutdown(SocketShutdown.Send);
        while (proxy.ActiveConnections != 0) await Task.Delay(10, token);
        var session = proxy.Capture.SnapshotSession();
        Assert.Equal(0L, session.LostEvents);
        Assert.Equal(Convert.ToHexString(Encoding.ASCII.GetBytes(greeting + header + row + tail)),
            string.Concat(session.Entries.Where(e => e.Traffic?.Direction == TrafficDirection.SimulatorToClient).Select(e => e.Hex)));
        Assert.DoesNotContain(session.Entries, e => e.Kind is "proxy-injected" or "proxy-injection-planned");

        async Task Read(NetworkStream stream, string expected)
        {
            byte[] actual = new byte[expected.Length];
            await stream.ReadExactlyAsync(actual, token);
            Assert.Equal(expected, Encoding.ASCII.GetString(actual));
        }
    }

    [Fact]
    public async Task CaptureLimitClosesWithoutForwardingUnretainedChunkAndRefusesNewConnection()
    {
        using var upstream = new TcpListener(IPAddress.Loopback, 0);
        upstream.Start();
        await using var proxy = new CaptureProxy(new ListenerOptions(0), (IPEndPoint)upstream.LocalEndpoint,
            new TransportLimits { CaptureBytes = 16 });
        Assert.True(proxy.TryStart(out _));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var token = timeout.Token;
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, proxy.Port, token);
        using var console = await upstream.AcceptTcpClientAsync(token);
        var source = client.GetStream();
        var destination = console.GetStream();
        await source.WriteAsync(new byte[16], token);
        await destination.ReadExactlyAsync(new byte[16], token);
        await source.WriteAsync(new byte[1], token);
        Assert.Equal(0, await destination.ReadAsync(new byte[1], token));
        Assert.True(proxy.Capture.LostEvents > 0);
        Assert.Equal(16, proxy.Capture.Snapshot().Where(e => e.Traffic is not null).Sum(e => e.Traffic!.Length));

        using var refused = new TcpClient();
        await refused.ConnectAsync(IPAddress.Loopback, proxy.Port, token);
        while (proxy.RefusedConnections == 0) await Task.Delay(10, token);
        Assert.Equal(1L, proxy.RefusedConnections);
        Assert.False(upstream.Pending());
    }
}
