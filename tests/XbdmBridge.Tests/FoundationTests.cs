using System.Net;
using XbdmBridge.Core;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class FoundationTests
{
    [Fact]
    public void ListenerDefaultsAreLoopbackOnly()
    {
        var options = new ListenerOptions();
        Assert.Equal(IPAddress.Loopback, options.Address);
        Assert.Equal(730, options.Port);
        Assert.Equal(0, new ListenerOptions(0).Port);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(65536)]
    public void InvalidPortsAreRejected(int port) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new ListenerOptions(port));

    [Fact]
    public void TrafficMetadataPreservesIdentityAndByteRange()
    {
        var session = SessionId.New();
        var connection = ConnectionId.New();
        var elapsed = TimeSpan.FromMilliseconds(5);
        var observed = DateTimeOffset.UnixEpoch;
        var metadata = new TrafficMetadata(session, connection, TrafficDirection.ClientToSimulator,
            2, elapsed, observed, 7, 3);

        Assert.Equal(session, metadata.Session);
        Assert.Equal(connection, metadata.Connection);
        Assert.Equal(TrafficDirection.ClientToSimulator, metadata.Direction);
        Assert.Equal(2L, metadata.Sequence);
        Assert.Equal(elapsed, metadata.Elapsed);
        Assert.Equal(observed, metadata.ObservedAt);
        Assert.Equal(7L, metadata.Offset);
        Assert.Equal(3, metadata.Length);
    }

    [Theory]
    [InlineData(-1L, 1)]
    [InlineData(0L, 0)]
    [InlineData(long.MaxValue, 1)]
    public void InvalidByteRangesAreRejected(long offset, int length) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new TrafficMetadata(
            SessionId.New(), ConnectionId.New(), TrafficDirection.ClientToSimulator,
            0, TimeSpan.Zero, DateTimeOffset.UnixEpoch, offset, length));

    [Fact]
    public void EmptySessionIdentityIsRejected() =>
        Assert.Throws<ArgumentException>(() => new TrafficMetadata(
            default, ConnectionId.New(), TrafficDirection.ClientToSimulator,
            0, TimeSpan.Zero, DateTimeOffset.UnixEpoch, 0, 1));

    [Fact]
    public void ResearchDirectoriesAreDeterministicAndDoNotRequireCreation()
    {
        var root = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        var paths = new ResearchPaths(root);
        Assert.Equal(Path.Combine(root, "references-local"), paths.References);
        Assert.Equal(Path.Combine(root, "captures-local"), paths.Captures);
        Assert.Equal(Path.Combine(root, "sessions-local"), paths.Sessions);
        Assert.Equal(Path.Combine(root, "profiles-local"), paths.Profiles);
        Assert.Equal(Path.Combine(root, "data"), paths.Data);
        Assert.False(Directory.Exists(root));
        Assert.Throws<ArgumentException>(() => new ResearchPaths("relative"));
    }
}
