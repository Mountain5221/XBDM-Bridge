using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using XbdmBridge.Cli;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class CliCaptureTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("xbdmbridge-capture-cli-");
    public void Dispose() => _root.Delete(recursive: true);

    [Fact]
    public async Task ForegroundProcessMarksAnActionAndReturnsAQueryableJournal()
    {
        using var upstream = new TcpListener(IPAddress.Loopback, 0);
        upstream.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
            RedirectStandardError = true, CreateNoWindow = true
        };
        foreach (var arg in new[] { typeof(CliEntry).Assembly.Location, "--root", _root.FullName,
            "capture", "--target", "127.0.0.1", "--target-port", ((IPEndPoint)upstream.LocalEndpoint).Port.ToString(),
            "--port", "0", "--json" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        try
        {
            async Task<JsonElement> Receive(string type)
            {
                string? line = await process.StandardOutput.ReadLineAsync(token);
                Assert.NotNull(line);
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement;
                Assert.Equal("xbdmbridge.capture.v1", root.GetProperty("schema").GetString());
                Assert.Equal(type, root.GetProperty("type").GetString());
                return root.Clone();
            }

            var ready = await Receive("ready");
            string path = ready.GetProperty("path").GetString()!;
            Assert.True(File.Exists(path));
            Assert.False(upstream.Pending());
            using var client = new TcpClient();
            await client.ConnectAsync(IPAddress.Loopback, ready.GetProperty("port").GetInt32(), token);
            using var console = await upstream.AcceptTcpClientAsync(token);
            var toolStream = client.GetStream();
            var consoleStream = console.GetStream();
            byte[] greeting = "201- connected\r\n"u8.ToArray();
            await consoleStream.WriteAsync(greeting, token);
            await toolStream.ReadExactlyAsync(new byte[greeting.Length], token);
            await process.StandardInput.WriteLineAsync("begin \"Read version\"");
            var begin = (await Receive("begin")).GetProperty("investigation");
            await process.StandardInput.WriteLineAsync("begin Duplicate");
            await Receive("error");
            byte[] request = "dmversion\r\n"u8.ToArray();
            await toolStream.WriteAsync(request, token);
            var received = new byte[request.Length];
            await consoleStream.ReadExactlyAsync(received, token);
            Assert.Equal(request, received);
            byte[] response = "200- synthetic\r\n"u8.ToArray();
            await consoleStream.WriteAsync(response, token);
            await toolStream.ReadExactlyAsync(new byte[response.Length], token);
            await process.StandardInput.WriteLineAsync("finish");
            var finish = (await Receive("finish")).GetProperty("investigation");
            await process.StandardInput.WriteLineAsync("stop");
            var stopped = await Receive("stopped");
            await process.WaitForExitAsync(token);
            Assert.Equal(0, process.ExitCode);
            Assert.Equal(path, stopped.GetProperty("path").GetString());
            Assert.True(stopped.GetProperty("finalized").GetBoolean());
            Assert.True(stopped.GetProperty("complete").GetBoolean());
            Assert.Equal(0, stopped.GetProperty("lostEvents").GetInt64());
            Assert.Equal(1, stopped.GetProperty("investigations").GetArrayLength());
            var scope = Assert.Single(GuidedActivity.Read(path).Investigations);
            Assert.Equal("Read version", scope.Name);
            Assert.Equal(scope.FirstSequence, begin.GetProperty("firstSequence").GetInt64());
            Assert.Equal(scope.LastSequence, finish.GetProperty("lastSequence").GetInt64());
            var row = Assert.Single(ProxyDiscovery.Query(path, new(Investigation: 1)).Rows);
            Assert.Equal("dmversion", row.Command);
            Assert.Equal(200, row.Status);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    [Fact]
    public async Task LinuxSigtermFinalizesWhileStdinRemainsOpen()
    {
        if (!OperatingSystem.IsLinux()) return;

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var token = timeout.Token;
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true
        };
        foreach (var arg in new[] { typeof(CliEntry).Assembly.Location, "--root", _root.FullName,
            "capture", "--target", "127.0.0.1", "--port", "0", "--json" })
            start.ArgumentList.Add(arg);
        using var process = Process.Start(start)!;
        try
        {
            using var ready = JsonDocument.Parse((await process.StandardOutput.ReadLineAsync(token))!);
            Assert.Equal("ready", ready.RootElement.GetProperty("type").GetString());
            var path = ready.RootElement.GetProperty("path").GetString()!;
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(path));

            using var signal = Process.Start("kill", ["-TERM", process.Id.ToString()])!;
            await signal.WaitForExitAsync(token);
            Assert.Equal(0, signal.ExitCode);
            using var stopped = JsonDocument.Parse((await process.StandardOutput.ReadLineAsync(token))!);
            Assert.Equal("stopped", stopped.RootElement.GetProperty("type").GetString());
            Assert.Equal("canceled", stopped.RootElement.GetProperty("reason").GetString());
            Assert.True(stopped.RootElement.GetProperty("complete").GetBoolean());
            await process.WaitForExitAsync(token);
            Assert.Equal(0, process.ExitCode);
            Assert.True(ProxyJournalReader.Read(path).Finalized);
        }
        finally
        {
            if (!process.HasExited) process.Kill();
        }
    }

    [Fact]
    public async Task CancellationFinalizesEvenWhileInputIsBlocked()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var input = new BlockedInput();
        var capture = Task.Run(() => CliEntry.Run(
            ["capture", "--target", "127.0.0.1", "--target-port", "1", "--port", "0", "--json"],
            output, error, _root.FullName, _root.FullName, _root.FullName, stop.Token, input));
        try
        {
            await input.Started.Task.WaitAsync(stop.Token);
            stop.Cancel();
            Assert.Equal(0, await capture.WaitAsync(TimeSpan.FromSeconds(5)));
            using var result = JsonDocument.Parse(output.ToString().TrimEnd().Split('\n')[^1]);
            Assert.Equal("canceled", result.RootElement.GetProperty("reason").GetString());
            Assert.True(ProxyJournalReader.Read(result.RootElement.GetProperty("path").GetString()!).Finalized);
        }
        finally { input.Release.TrySetResult(); }
    }

    private sealed class BlockedInput : TextReader
    {
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override int Read()
        {
            Started.TrySetResult();
            Release.Task.GetAwaiter().GetResult();
            return -1;
        }
    }

    [Fact]
    public void EofClosesTheJournalAndPreservesAnUnfinishedInvestigation()
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var input = new StringReader("finish\nbegin Idle\nfinish\nbegin Incomplete\n");
        int code = CliEntry.Run(["capture", "--target", "127.0.0.1", "--target-port", "1", "--port", "0", "--json"],
            output, error, _root.FullName, _root.FullName, _root.FullName, input: input);
        Assert.Equal(0, code);
        Assert.Empty(error.ToString());
        using var result = JsonDocument.Parse(output.ToString().TrimEnd().Split('\n')[^1]);
        var stopped = result.RootElement;
        Assert.Equal("eof", stopped.GetProperty("reason").GetString());
        Assert.True(stopped.GetProperty("finalized").GetBoolean());
        var scopes = GuidedActivity.Read(stopped.GetProperty("path").GetString()!).Investigations;
        Assert.Equal(2, scopes.Count);
        Assert.True(scopes[0].Finished);
        Assert.False(scopes[1].Finished);
        Assert.False(stopped.GetProperty("investigations")[1].GetProperty("finished").GetBoolean());
    }

    [Theory]
    [InlineData("--port", "0")]
    [InlineData("--target", "8.8.8.8")]
    [InlineData("--target", "localhost")]
    [InlineData("--target", "127.0.0.1")]
    public void InvalidOrMissingTargetFailsBeforeCreatingAJournal(string option, string value)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        using var input = new StringReader("stop");
        int code = CliEntry.Run(["capture", option, value, "--json"], output, error,
            _root.FullName, _root.FullName, _root.FullName, input: input);
        Assert.Equal(1, code);
        Assert.Empty(output.ToString());
        Assert.NotEmpty(error.ToString());
        Assert.Empty(_root.GetFileSystemInfos());
    }
}
