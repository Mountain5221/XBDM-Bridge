using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using XbdmBridge.Core;

namespace XbdmBridge.Server;

/// <summary>Explicitly selected, loopback-facing transparent relay.
/// No autonomous upstream operations. Client traffic has real effects.</summary>
public sealed class CaptureProxy : IAsyncDisposable
{
    private readonly TcpListener _listener;
    private readonly IPEndPoint _target;
    private readonly TransportLimits _limits;
    private readonly string? _journalDirectory;
    private readonly CancellationTokenSource _stop = new();
    private readonly ConcurrentDictionary<ConnectionId, Task> _connections = new();
    private Task? _accept;
    private bool _disposed;
    private long _refused;

    public CaptureProxy(ListenerOptions local, IPEndPoint target, TransportLimits? limits = null,
        string? journalDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(target);
        if (!IsAllowedTarget(target.Address) || target.Port == 0 ||
            (IPAddress.IsLoopback(target.Address) && local.Port == target.Port))
            throw new ArgumentException("Use an explicit private IPv4 console endpoint or a different loopback mock port.", nameof(target));
        _target = new IPEndPoint(target.Address, target.Port);
        _limits = limits ?? new();
        _limits.Validate();
        if (_limits.CaptureBytes > SessionArchive.MaxRawBytes)
            throw new ArgumentOutOfRangeException(nameof(limits), "Capture must fit the local archive limit.");
        _listener = new TcpListener(IPAddress.Loopback, local.Port);
        _journalDirectory = journalDirectory;
        Capture = new ResearchCapture(_limits);
    }

    public static bool IsAllowedTarget(IPAddress address)
    {
        if (address.AddressFamily != AddressFamily.InterNetwork) return false;
        byte[] b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && b[1] is >= 16 and <= 31) ||
            (b[0] == 192 && b[1] == 168) || IPAddress.IsLoopback(address);
    }

    public ResearchCapture Capture { get; }
    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public int ActiveConnections => _connections.Count;
    public int ConnectionLimit => _limits.Connections;
    public long RefusedConnections => Interlocked.Read(ref _refused);

    public bool TryStart(out string? error)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_accept is not null) throw new InvalidOperationException("Already started.");
        try
        {
            _listener.Start(_limits.Connections);
            if (IPAddress.IsLoopback(_target.Address) && Port == _target.Port)
            {
                _listener.Stop();
                error = "Proxy target cannot be its own listening port.";
                return false;
            }
            // A failed bind must never create a recording. Start accepting clients only
            // after the journal contains its session event.
            if (!Capture.StartProxySession(_journalDirectory))
            {
                _listener.Stop();
                error = Capture.Usage.StorageError ?? "Unable to record proxy session.";
                return false;
            }
            _accept = Task.Run(AcceptAsync);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is SocketException || ExpectedFailures.IsLocalDataOrUnsupportedPath(ex))
        {
            _listener.Stop();
            error = ex.Message;
            return false;
        }
    }

    private async Task AcceptAsync()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptSocketAsync(_stop.Token);
                if (_connections.Count >= _limits.Connections || Capture.LostEvents != 0)
                {
                    client.Dispose();
                    Interlocked.Increment(ref _refused);
                    Capture.Event(default, "connection-refused", detail: "proxy capacity or capture loss");
                    continue;
                }
                var id = ConnectionId.New();
                var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                var task = Task.Run(async () =>
                {
                    await ready.Task;
                    try { await RelayAsync(client, id); }
                    finally { _connections.TryRemove(id, out _); }
                });
                _connections[id] = task;
                ready.SetResult();
            }
        }
        catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
        {
            if (!_stop.IsCancellationRequested)
                Capture.Event(default, "proxy-accept-ended", detail: ex.GetType().Name);
        }
    }

    private async Task RelayAsync(Socket client, ConnectionId id)
    {
        using (client)
        using (var upstream = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        using (var lifetime = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token))
        {
            try
            {
                if (!Capture.Event(id, "connected", detail: "proxy client accepted")) return;
                client.NoDelay = true;
                upstream.NoDelay = true;
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(10));
                    await upstream.ConnectAsync(_target, deadline.Token);
                }
                if (!Capture.Event(id, "proxy-upstream-connected")) return;
                lifetime.CancelAfter(_limits.IdleTimeout);
                await Task.WhenAll(
                    PumpAsync(client, upstream, TrafficDirection.ClientToSimulator, "proxy client-to-console"),
                    PumpAsync(upstream, client, TrafficDirection.SimulatorToClient, "proxy console-to-client"));
            }
            catch (Exception ex) when (ex is SocketException or OperationCanceledException or InvalidDataException or ObjectDisposedException)
            {
                Capture.Event(id, "proxy-connection-ended", detail: ex.GetType().Name);
            }
            finally
            {
                await lifetime.CancelAsync();
                Capture.Event(id, "closed");
            }

            async Task PumpAsync(Socket source, Socket destination, TrafficDirection direction, string label)
            {
                var buffer = new byte[16384];
                long offset = 0, forwardedSourceOffset = 0;
                try
                {
                    while (!lifetime.IsCancellationRequested)
                    {
                        if (Capture.LostEvents != 0) throw new InvalidDataException("Capture limit reached.");
                        int count = await source.ReceiveAsync(buffer.AsMemory(), SocketFlags.None, lifetime.Token);
                        if (count == 0)
                        {
                            Capture.Event(id, "proxy-eof", detail: label);
                            destination.Shutdown(SocketShutdown.Send);
                            return;
                        }

                        lifetime.CancelAfter(_limits.IdleTimeout);
                        // Preserve source bytes even when the destination later fails.
                        if (!Capture.Raw(id, direction, offset, buffer.AsSpan(0, count), detail: label))
                            throw new InvalidDataException("Capture limit reached before forwarding.");

                        await SendChunkAsync(buffer.AsMemory(0, count));
                        offset += count;
                    }
                }
                catch (Exception ex) when (ex is SocketException or OperationCanceledException or InvalidDataException or ObjectDisposedException)
                {
                    Capture.Event(id, "proxy-pump-ended",
                        detail: $"{label}; {ex.GetType().Name}: {ex.Message}");
                    await lifetime.CancelAsync();
                }

                async Task SendChunkAsync(ReadOnlyMemory<byte> bytes)
                {
                    using var write = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
                    write.CancelAfter(_limits.WriteTimeout);
                    int sent = 0;
                    while (sent < bytes.Length)
                    {
                        if (Capture.LostEvents != 0) throw new InvalidDataException("Capture limit reached.");
                        int n = await destination.SendAsync(bytes[sent..], SocketFlags.None, write.Token);
                        if (n <= 0) throw new InvalidDataException("Zero-byte forward.");
                        if (!Capture.Event(id, "proxy-forwarded", detail: $"{label}; offset={forwardedSourceOffset}; length={n}"))
                            throw new InvalidDataException("Forward outcome could not be retained.");
                        forwardedSourceOffset += n;
                        sent += n;
                    }
                }
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        await _stop.CancelAsync();
        _listener.Stop();
        if (_accept is not null) await _accept;
        await Task.WhenAll(_connections.Values.ToArray());
        Capture.CompleteJournal();
        _stop.Dispose();
    }
}
