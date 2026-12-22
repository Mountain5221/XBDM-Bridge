using System.Net;

namespace XbdmBridge.Core;

/// <summary>Provisional simulator configuration, not verified Xbox protocol limits.</summary>
public sealed class ListenerOptions
{
    public const int DefaultPort = 730;

    public ListenerOptions(int port = DefaultPort)
    {
        if (port is < 0 or > 65535)
            throw new ArgumentOutOfRangeException(nameof(port));

        Port = port;
    }

    // The foundation deliberately has no option for binding a LAN interface.
    public IPAddress Address => IPAddress.Loopback;
    public int Port { get; }
}
