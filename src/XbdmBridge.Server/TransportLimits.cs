namespace XbdmBridge.Server;

public sealed record TransportLimits
{
    public int Connections { get; init; } = 16;
    public int CaptureBytes { get; init; } = 33554432;
    public int CaptureEvents { get; init; } = 32768;
    public TimeSpan IdleTimeout { get; init; } = TimeSpan.FromMinutes(30);
    public TimeSpan WriteTimeout { get; init; } = TimeSpan.FromSeconds(120);

    internal void Validate()
    {
        if (Connections is < 1 or > 64 || CaptureBytes is < 16 or > 134217728 ||
            CaptureEvents is < 1 or > 65536 ||
            IdleTimeout <= TimeSpan.Zero || IdleTimeout > TimeSpan.FromHours(2) ||
            WriteTimeout <= TimeSpan.Zero || WriteTimeout > TimeSpan.FromMinutes(10))
            throw new ArgumentOutOfRangeException(nameof(TransportLimits));
    }
}
