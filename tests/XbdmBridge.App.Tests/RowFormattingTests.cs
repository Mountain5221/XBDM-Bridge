using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.App.Tests;

public sealed class RowFormattingTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 20, 12, 0, 0, TimeSpan.Zero);
    private static readonly ConnectionId Connection = new(Guid.Parse("0123abcd-0000-0000-0000-000000000001"));

    private static CaptureEntry Entry(string kind, string? detail = null, TrafficMetadata? traffic = null,
        string? hex = null, ConnectionId? connection = null, RequestId? request = null) =>
        new(7, At, TimeSpan.FromMilliseconds(1234), connection ?? Connection, kind, traffic, hex, request, detail, null);

    private static TrafficMetadata Traffic(TrafficDirection direction, int length) =>
        new(new SessionId(Guid.NewGuid()), Connection, direction, 7, TimeSpan.FromSeconds(1), At, 40, length);

    [Fact]
    public void TrafficRowSummarizesBytesWithOffset()
    {
        var row = new TrafficRow(Entry("traffic", traffic: Traffic(TrafficDirection.SimulatorToClient, 3), hex: "414243"));
        Assert.Equal(7, row.Sequence);
        Assert.Equal("1.234s", row.Time);
        Assert.Equal("0123abcd", row.Connection);
        Assert.Equal("Sent bytes", row.Event);
        Assert.Equal("3 bytes at offset 40", row.Summary);
        Assert.Contains("Hex\n414243\n\nASCII\nABC", row.FormatDetail());
    }

    [Fact]
    public void TrafficRowLabelsProxyDirectionsAndEmptyConnection()
    {
        Assert.Equal("proxy client-to-console",
            new TrafficRow(Entry("traffic", "proxy client-to-console")).Event);
        Assert.Equal("Received",
            new TrafficRow(Entry("traffic", traffic: Traffic(TrafficDirection.ClientToSimulator, 1), hex: "41")).Event);
        var marker = new TrafficRow(Entry("marker", "Open module list", connection: new ConnectionId(Guid.Empty)));
        Assert.Equal("—", marker.Connection);
        Assert.Equal("marker", marker.Event);
        Assert.Equal("Open module list", marker.Summary);
    }

    [Fact]
    public void TrafficRowPreviewStopsAtOneKibibyteAndMasksUnprintableBytes()
    {
        var bytes = new byte[1500];
        bytes[0] = 0x00;
        bytes[1] = (byte)'Z';
        var row = new TrafficRow(Entry("traffic", traffic: Traffic(TrafficDirection.SimulatorToClient, bytes.Length),
            hex: Convert.ToHexString(bytes)));

        string detail = row.FormatDetail();

        Assert.Contains("\nHex\n" + Convert.ToHexString(bytes, 0, 1024) + "\n", detail);
        Assert.DoesNotContain(Convert.ToHexString(bytes, 0, 1025), detail);
        Assert.Contains("\nASCII\n.Z", detail);
        Assert.EndsWith("Preview shows the first 1,024 bytes.", detail);
    }

    [Fact]
    public void TrafficRowTruncatesLongDetailAndRequest()
    {
        var note = new TrafficRow(Entry("marker", new string('n', 200)));
        Assert.Equal(new string('n', 160) + "…", note.Summary);
        var request = new TrafficRow(Entry("request", "getmem " + new string('a', 120)));
        Assert.EndsWith(("getmem " + new string('a', 120))[..100] + "…", request.Summary);
        Assert.Contains("Original request:", request.FormatDetail());
    }

    [Fact]
    public void TransactionRowFormatsOutcomePreviewAndGaps()
    {
        var request = Entry("request", "getmem addr=0x82000000 length=4", request: new RequestId(Guid.NewGuid()));
        var transaction = new ResearchTransaction(request, Outcome: "response", EndElapsed: request.Elapsed + TimeSpan.FromMilliseconds(2.5),
            ResponseBytes: 10, ResponseHex: "3230302D");
        var row = new TransactionRow(transaction);

        Assert.Equal(7, row.Sequence);
        Assert.Equal("0123abcd", row.Connection);
        Assert.Equal("getmem addr=0x82000000 length=4", row.Command);
        Assert.Equal("2.5 ms", row.Duration);

        string detail = row.FormatDetail(gaps: 3);
        Assert.Contains("Recorded outgoing bytes: 10", detail);
        Assert.Contains("ASCII preview" + Environment.NewLine + "200-", detail);
        Assert.Contains("Preview limited to 4 bytes.", detail);
        Assert.Contains("The recording has 3 gaps; some bytes or outcomes may be missing.", detail);
        Assert.DoesNotContain("inferred from legacy", detail);
    }

    [Fact]
    public void TransactionRowWithoutEndShowsNoDuration()
    {
        var request = Entry("request", "dbgname", request: new RequestId(Guid.NewGuid()));
        var row = new TransactionRow(new ResearchTransaction(request, LegacyAssociation: true));
        Assert.Equal("—", row.Duration);
        string detail = row.FormatDetail(gaps: 0);
        Assert.Contains("Reply matched by timing (older recording).", detail);
        Assert.DoesNotContain("gaps", detail);
    }
}
