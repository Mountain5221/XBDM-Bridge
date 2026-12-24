using System.ComponentModel;
using System.IO;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace XbdmBridge.App.Tests;

public sealed class LiveTrafficViewModelTests
{
    private static LiveTrafficViewModel Create(TempFolder folder) => new(() => folder.Combine("captures-local"));

    [Theory]
    [InlineData("", "730", "0", "16", "ConsoleAddress")]
    [InlineData("console", "730", "0", "16", "ConsoleAddress")]
    [InlineData("8.8.8.8", "730", "0", "16", "ConsoleAddress")]
    [InlineData("::1", "730", "0", "16", "ConsoleAddress")]
    [InlineData("192.168.1.20", "0", "0", "16", "ConsolePort")]
    [InlineData("192.168.1.20", "65536", "0", "16", "ConsolePort")]
    [InlineData("192.168.1.20", "730", "-1", "16", "ListenerPort")]
    [InlineData("192.168.1.20", "730", "65536", "16", "ListenerPort")]
    [InlineData("192.168.1.20", "730", "0", "0", "ConnectionLimit")]
    [InlineData("192.168.1.20", "730", "0", "65", "ConnectionLimit")]
    [InlineData("127.0.0.1", "731", "731", "16", "ListenerPort")]
    public Task InvalidSetupNamesTheFieldAndDoesNotStart(string address, string targetPort, string port,
        string connections, string expectedField) => UiThread.Run(async () =>
    {
        var field = Enum.Parse<CaptureSetupField>(expectedField);
        using var folder = new TempFolder();
        var model = Create(folder);
        model.TargetAddress = address;
        model.TargetPort = targetPort;
        model.Port = port;
        model.MaxConnections = connections;

        await model.StartAsync();

        Assert.Equal(field, model.InvalidSetupField);
        bool console = field is CaptureSetupField.ConsoleAddress or CaptureSetupField.ConsolePort;
        Assert.NotEqual("", console ? model.ConsoleSetupError : model.ListenerSetupError);
        Assert.Equal("", console ? model.ListenerSetupError : model.ConsoleSetupError);
        Assert.True(model.CanStart);
        Assert.False(model.IsRunning);
        Assert.False(Directory.Exists(folder.Combine("captures-local")));
    });

    [Fact]
    public Task EditingAnyFieldClearsTheSetupError() => UiThread.Run(async () =>
    {
        using var folder = new TempFolder();
        var model = Create(folder);
        model.TargetAddress = "8.8.8.8";
        await model.StartAsync();
        Assert.Equal(CaptureSetupField.ConsoleAddress, model.InvalidSetupField);

        var changed = new List<string?>();
        model.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        model.MaxConnections = "8";

        Assert.Null(model.InvalidSetupField);
        Assert.Equal("", model.ConsoleSetupError);
        Assert.Contains(nameof(LiveTrafficViewModel.ConsoleSetupError), changed);
    });

    [Fact]
    public Task ListenerEndpointFollowsTheConfiguredPort() => UiThread.Run(() =>
    {
        using var folder = new TempFolder();
        var model = Create(folder);
        Assert.Equal("127.0.0.1:730", model.ListenerEndpoint);
        model.Port = "0";
        Assert.Equal("127.0.0.1", model.ListenerEndpoint);
        Assert.Equal("Port assigned on start.", model.ListenerHint);
        model.Port = "invalid";
        Assert.Equal("127.0.0.1", model.ListenerEndpoint);
    });

    [Fact]
    public Task StopWhenNotRunningReturnsNull() => UiThread.Run(async () =>
    {
        using var folder = new TempFolder();
        var model = Create(folder);
        Assert.Null(await model.StopAsync());
        Assert.True(model.CanStart);
    });

    [Fact]
    public Task StartRelayStopRecordsToTheSuppliedFolder() => UiThread.Run(async () =>
    {
        using var folder = new TempFolder();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        await using var running = await StartAgainstMock(folder);
        var model = running.Model;
        var mock = running.Mock;
        Assert.False(model.CanStart);
        Assert.Matches(@"^127\.0\.0\.1:[1-9]\d*$", model.ListenerEndpoint);
        Assert.Equal("Connect your Xbox tool to this address.", model.ListenerHint);
        int listenerPort = int.Parse(model.ListenerEndpoint.Split(':')[1]);

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, listenerPort, token);
        using var console = await mock.AcceptTcpClientAsync(token);
        byte[] greeting = "201- connected\r\n"u8.ToArray();
        await console.GetStream().WriteAsync(greeting, token);
        var received = new byte[greeting.Length];
        await client.GetStream().ReadExactlyAsync(received, token);
        Assert.Equal(greeting, received);

        await WaitFor(() => { model.Refresh(); return model.Traffic.Any(row => row.Summary.StartsWith($"{greeting.Length:N0} bytes")); }, token);
        Assert.Equal("Local client connected", model.Status);
        Assert.True(model.HasLocalClient);

        client.Close();
        string? journal = await model.StopAsync(retainFiles: false);

        Assert.NotNull(journal);
        Assert.StartsWith(folder.Combine("captures-local") + Path.DirectorySeparatorChar, journal);
        Assert.True(File.Exists(journal));
        Assert.Equal(journal, model.LastRecordingPath);
        Assert.True(model.HasStoppedRecording);
        Assert.True(model.CanStart);
        Assert.False(model.IsRunning);
        Assert.Equal("Stopped", model.Status);
        Assert.Equal("Recording saved.", model.Message);
        Assert.False(Directory.Exists(folder.Combine("captures-local", "retained-downloads")));
    });

    [Fact]
    public Task MarkersRequireANoteAndInvestigationsPairUp() => UiThread.Run(async () =>
    {
        using var folder = new TempFolder();
        await using var running = await StartAgainstMock(folder);
        var model = running.Model;

        model.Mark();
        Assert.Equal("Enter a note before adding a marker.", model.Message);

        model.MarkerNote = "  Open module list ";
        model.Mark();
        Assert.Equal("Marker added.", model.Message);
        Assert.Equal("", model.MarkerNote);

        Assert.True(model.CanBeginInvestigation);
        model.MarkerNote = "Read memory";
        model.BeginInvestigation();
        Assert.False(model.CanBeginInvestigation);
        Assert.True(model.CanFinishInvestigation);
        Assert.Equal("Investigating · Read memory", model.InvestigationStatus);

        model.FinishInvestigation();
        Assert.True(model.CanBeginInvestigation);
        Assert.Equal("", model.InvestigationStatus);
        Assert.Equal("Investigation finished. Stop & review opens it in Recordings.", model.Message);
    });

    [Fact]
    public Task StopWithAnOpenInvestigationReportsItUnfinished() => UiThread.Run(async () =>
    {
        using var folder = new TempFolder();
        await using var running = await StartAgainstMock(folder);
        var model = running.Model;
        model.MarkerNote = "Unfinished action";
        model.BeginInvestigation();

        await model.StopAsync(retainFiles: false);

        Assert.Contains("The open investigation was not finished.", model.Message);
        Assert.Equal("", model.InvestigationStatus);
        Assert.False(model.CanFinishInvestigation);
    });

    [Fact]
    public Task StopWithRetentionChecksTransfersInTheSuppliedFolder() => UiThread.Run(async () =>
    {
        using var folder = new TempFolder();
        await using var running = await StartAgainstMock(folder);
        var model = running.Model;
        var changed = new List<string?>();
        model.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        string? journal = await model.StopAsync();

        Assert.NotNull(journal);
        Assert.Contains(nameof(LiveTrafficViewModel.IsRetainingFiles), changed);
        Assert.False(model.IsRetainingFiles);
        Assert.StartsWith("Recording saved. Saved files: 0 new", model.Message);
        Assert.Equal("Stopped", model.Status);
    });

    [Fact]
    public Task TurningOffFileCopiesKeepsTheRecordingButSavesNoCopies() => UiThread.Run(async () =>
    {
        using var folder = new TempFolder();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        string retained = folder.Combine("captures-local", "retained-downloads");
        await using var running = await StartAgainstMock(folder);
        var model = running.Model;
        Assert.True(model.SaveFileCopies);
        model.SaveFileCopies = false; // Allowed while recording; it is read when the capture stops.

        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, int.Parse(model.ListenerEndpoint.Split(':')[1]), token);
        using var console = await running.Mock.AcceptTcpClientAsync(token);
        await Relay(console, client, "201- connected\r\n"u8.ToArray());
        await Relay(client, console, "getfile name=\"HDD:\\demo.bin\"\r\n"u8.ToArray());
        await Relay(console, client, [.. "203- binary response follows\r\n"u8, 4, 0, 0, 0, 1, 2, 3, 4]);

        var changed = new List<string?>();
        model.PropertyChanged += (_, e) => changed.Add(e.PropertyName);
        string? journal = await model.StopAsync();

        Assert.NotNull(journal);
        Assert.Equal("Recording saved. File copies were not saved.", model.Message);
        Assert.Equal("Stopped", model.Status);
        Assert.DoesNotContain(nameof(LiveTrafficViewModel.IsRetainingFiles), changed);
        Assert.False(Directory.Exists(retained));
        // The transfer is still in the recording, so a copy can be saved later.
        Assert.Equal(1, XbdmBridge.Server.AutomaticFileRetention.Run(journal, retained, token).Saved);

        async Task Relay(TcpClient from, TcpClient to, byte[] bytes)
        {
            await from.GetStream().WriteAsync(bytes, token);
            var received = new byte[bytes.Length];
            await to.GetStream().ReadExactlyAsync(received, token);
            Assert.Equal(bytes, received);
        }
    });

    [Fact]
    public Task ConcurrentStopsShareOneFinalization() => UiThread.Run(async () =>
    {
        using var folder = new TempFolder();
        await using var running = await StartAgainstMock(folder);
        var model = running.Model;

        var first = model.StopAsync(retainFiles: false);
        Assert.False(first.IsCompleted);
        var second = model.StopAsync(retainFiles: false);

        Assert.Same(first, second);
        Assert.False(model.CanStart);
        Assert.Equal(await first, await second);
        Assert.True(model.CanStart);
    });

    private static async Task<RunningModel> StartAgainstMock(TempFolder folder)
    {
        var mock = new TcpListener(IPAddress.Loopback, 0);
        mock.Start();
        var model = Create(folder);
        model.TargetAddress = "127.0.0.1";
        model.TargetPort = ((IPEndPoint)mock.LocalEndpoint).Port.ToString();
        model.Port = "0";
        await model.StartAsync();
        Assert.True(model.IsRunning, model.StartFailure);
        return new RunningModel(model, mock);
    }

    private static async Task WaitFor(Func<bool> condition, CancellationToken token)
    {
        while (!condition())
            await Task.Delay(20, token);
    }

    private sealed record RunningModel(LiveTrafficViewModel Model, TcpListener Mock) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await Model.StopAsync(retainFiles: false);
            Mock.Dispose();
        }
    }
}
