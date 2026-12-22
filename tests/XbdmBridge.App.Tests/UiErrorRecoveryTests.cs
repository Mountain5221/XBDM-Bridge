using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Windows.Threading;
using Xunit;

namespace XbdmBridge.App.Tests;

/// <summary>
/// After an unexpected UI-thread error, an active capture keeps recording, can still be stopped
/// with its end record, and leaves the capture controls usable. Errors go through the same
/// <see cref="UnhandledErrorReporter.HandleUiError"/> decision the app uses. Temporary folders and loopback only.
/// </summary>
public sealed class UiErrorRecoveryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public Task HandledUiErrorDuringCaptureKeepsRecordingAndStopFinalizes() => UiThread.Run(async () =>
    {
        using var folder = new TempFolder();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var token = timeout.Token;
        var reporter = new UnhandledErrorReporter(folder.Combine("error-logs"), () => Now, "test");
        int dialogs = 0;
        Dispatcher.CurrentDispatcher.UnhandledException += (_, e) =>
            e.Handled = reporter.HandleUiError(e.Exception, windowShown: true, _ => dialogs++);

        var mock = new TcpListener(IPAddress.Loopback, 0);
        mock.Start();
        try
        {
            var model = await Start(folder, mock);
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ListenerPort(model), token);
            using var console = await mock.AcceptTcpClientAsync(token);
            await Exchange(console, client, "201- connected\r\n", token);

            await RaiseUiError(new InvalidOperationException("simulated UI failure"));
            Assert.Equal(1, dialogs);
            Assert.Single(Directory.GetFiles(folder.Combine("error-logs"), "error-*.txt"));
            Assert.True(model.IsRunning);

            await Exchange(console, client, "200- after the error\r\n", token);
            await WaitFor(() => { model.Refresh(); return model.Traffic.Count(row => row.Summary.EndsWith("bytes at offset 16")) != 0; }, token);

            client.Close();
            string? journal = await model.StopAsync(retainFiles: false);

            Assert.NotNull(journal);
            var end = LastRecord(journal);
            Assert.Equal("journal-end", end.GetProperty("kind").GetString());
            Assert.Equal(0, end.GetProperty("lostEvents").GetInt64());
            Assert.Equal(JsonValueKind.Null, end.GetProperty("storageError").ValueKind);
            Assert.Equal("Stopped", model.Status);
            Assert.True(model.CanStart);
            Assert.False(model.IsRunning);

            await model.StartAsync();
            Assert.True(model.IsRunning, model.StartFailure);
            Assert.NotNull(await model.StopAsync(retainFiles: false));
        }
        finally { mock.Dispose(); }
    });

    [Fact]
    public Task ErrorWhileStopIsStartingStillFinishesTheStop() => UiThread.Run(async () =>
    {
        using var folder = new TempFolder();
        var mock = new TcpListener(IPAddress.Loopback, 0);
        mock.Start();
        try
        {
            var model = await Start(folder, mock);
            // A UI reaction to the first stop notification fails once, as a binding or handler might.
            var failure = ThrowOnce(model, m => m.Status == "Saving recording");

            // StopAsync is not an async method: the failure surfaces synchronously, as it would in a click handler.
            Exception? thrown = null;
            try { _ = model.StopAsync(retainFiles: false); }
            catch (Exception ex) { thrown = ex; }
            Assert.Same(failure.Error, thrown);

            // The stop must carry on by itself: Stop is not offered while a stop is in progress.
            Assert.False(model.IsRunning);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await WaitFor(() => model.CanStart, timeout.Token);
            string? journal = model.LastRecordingPath;
            Assert.NotNull(journal);
            Assert.Equal("journal-end", LastRecord(journal).GetProperty("kind").GetString());
            Assert.True(model.CanStart);
            Assert.False(model.IsRunning);
            Assert.Equal("Stopped", model.Status);
        }
        finally { mock.Dispose(); }
    });

    [Fact]
    public Task ErrorAfterTheRecordingIsSavedLeavesAConsistentState() => UiThread.Run(async () =>
    {
        using var folder = new TempFolder();
        var mock = new TcpListener(IPAddress.Loopback, 0);
        mock.Start();
        try
        {
            var model = await Start(folder, mock);
            // Fails once when the stop reports the saved recording, after the proxy has closed.
            var failure = ThrowOnce(model, m => m.Message == "Recording saved.");

            var stop = model.StopAsync(retainFiles: false);
            var thrown = await Assert.ThrowsAnyAsync<Exception>(() => stop);
            Assert.Same(failure.Error, thrown);

            Assert.NotNull(model.LastRecordingPath);
            Assert.Equal("journal-end", LastRecord(model.LastRecordingPath!).GetProperty("kind").GetString());
            Assert.True(model.CanStart);
            Assert.False(model.IsRunning);
            Assert.NotEqual("Saving recording", model.Status);

            await model.StartAsync();
            Assert.True(model.IsRunning, model.StartFailure);
            Assert.NotNull(await model.StopAsync(retainFiles: false));
        }
        finally { mock.Dispose(); }
    });

    [Fact]
    public Task RepeatedErrorsThatEndTheAppStillFinalizeTheRecording() => UiThread.Run(async () =>
    {
        using var folder = new TempFolder();
        var mock = new TcpListener(IPAddress.Loopback, 0);
        mock.Start();
        try
        {
            var model = await Start(folder, mock);
            string journal = model.JournalLocation;
            Assert.NotEqual("", journal);
            var reporter = new UnhandledErrorReporter(folder.Combine("error-logs"), () => Now, "test");

            bool keptRunning = true;
            for (int i = 0; i < UnhandledErrorReporter.RepeatLimit && keptRunning; i++)
                keptRunning = reporter.HandleUiError(new InvalidOperationException($"error {i}"), windowShown: true, _ => { });
            Assert.False(keptRunning);

            // What App does before letting the crash proceed.
            Assert.True(model.FinalizeBeforeExit(TimeSpan.FromSeconds(10)));
            Assert.Equal("journal-end", LastRecord(journal).GetProperty("kind").GetString());
            Assert.True(model.FinalizeBeforeExit(TimeSpan.FromSeconds(1)));
        }
        finally { mock.Dispose(); }
    });

    [Fact]
    public void FinalizeBeforeExitWithoutACaptureDoesNothing()
    {
        using var folder = new TempFolder();
        var model = new LiveTrafficViewModel(() => folder.Combine("captures-local"));
        Assert.True(model.FinalizeBeforeExit(TimeSpan.FromSeconds(1)));
        Assert.False(Directory.Exists(folder.Combine("captures-local")));
    }

    private static async Task<LiveTrafficViewModel> Start(TempFolder folder, TcpListener mock)
    {
        var model = new LiveTrafficViewModel(() => folder.Combine("captures-local"))
        {
            TargetAddress = "127.0.0.1",
            TargetPort = ((IPEndPoint)mock.LocalEndpoint).Port.ToString(),
            Port = "0"
        };
        await model.StartAsync();
        Assert.True(model.IsRunning, model.StartFailure);
        return model;
    }

    private static int ListenerPort(LiveTrafficViewModel model) => int.Parse(model.ListenerEndpoint.Split(':')[1]);

    private static async Task Exchange(TcpClient console, TcpClient client, string text, CancellationToken token)
    {
        byte[] bytes = System.Text.Encoding.ASCII.GetBytes(text);
        await console.GetStream().WriteAsync(bytes, token);
        var received = new byte[bytes.Length];
        await client.GetStream().ReadExactlyAsync(received, token);
        Assert.Equal(bytes, received);
    }

    /// <summary>Throws from the UI thread's queue, as an event handler would, and waits until it was dispatched.</summary>
    private static async Task RaiseUiError(Exception error)
    {
        var dispatcher = Dispatcher.CurrentDispatcher;
        _ = dispatcher.BeginInvoke(() => throw error);
        await dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
    }

    private sealed class OneFailure { public Exception Error { get; } = new InvalidOperationException("simulated UI reaction failure"); public bool Thrown; }

    private static OneFailure ThrowOnce(LiveTrafficViewModel model, Func<LiveTrafficViewModel, bool> when)
    {
        var failure = new OneFailure();
        model.PropertyChanged += (_, _) =>
        {
            if (failure.Thrown || !when(model)) return;
            failure.Thrown = true;
            throw failure.Error;
        };
        return failure;
    }

    private static JsonElement LastRecord(string journal)
    {
        using var stream = new FileStream(journal, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        string? last = null;
        while (reader.ReadLine() is { } line)
            if (line.Length != 0) last = line;
        return JsonDocument.Parse(last ?? "{}").RootElement.Clone();
    }

    private static async Task WaitFor(Func<bool> condition, CancellationToken token)
    {
        while (!condition())
            await Task.Delay(20, token);
    }
}
