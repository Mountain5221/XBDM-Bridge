namespace XbdmBridge.Core;

public enum TrafficDirection
{
    ClientToSimulator,
    SimulatorToClient
}

/// <summary>
/// Describes an observed byte range, not a parsed request or successful operation.
/// A future bounded evidence store owns the actual bytes. Offsets are per direction
/// and per connection. Sequence and elapsed values are assigned by the recorder.
/// </summary>
public sealed record TrafficMetadata
{
    public TrafficMetadata(
        SessionId session, ConnectionId connection, TrafficDirection direction,
        long sequence, TimeSpan elapsed, DateTimeOffset observedAt,
        long offset, int length)
    {
        if (session.Value == Guid.Empty)
            throw new ArgumentException("Session ID is required.", nameof(session));
        if (connection.Value == Guid.Empty)
            throw new ArgumentException("Connection ID is required.", nameof(connection));
        if (!Enum.IsDefined(direction))
            throw new ArgumentOutOfRangeException(nameof(direction));
        if (sequence < 0)
            throw new ArgumentOutOfRangeException(nameof(sequence));
        if (elapsed < TimeSpan.Zero)
            throw new ArgumentOutOfRangeException(nameof(elapsed));
        if (offset < 0)
            throw new ArgumentOutOfRangeException(nameof(offset));
        if (length <= 0 || offset > long.MaxValue - length)
            throw new ArgumentOutOfRangeException(nameof(length));

        Session = session;
        Connection = connection;
        Direction = direction;
        Sequence = sequence;
        Elapsed = elapsed;
        ObservedAt = observedAt;
        Offset = offset;
        Length = length;
    }

    public SessionId Session { get; }
    public ConnectionId Connection { get; }
    public TrafficDirection Direction { get; }
    public long Sequence { get; }
    public TimeSpan Elapsed { get; }
    public DateTimeOffset ObservedAt { get; }
    public long Offset { get; }
    public int Length { get; }
}
