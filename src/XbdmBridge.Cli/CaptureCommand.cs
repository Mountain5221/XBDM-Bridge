using System.Net;
using System.Text;
using System.Text.Json;
using XbdmBridge.Core;
using XbdmBridge.Server;

namespace XbdmBridge.Cli;

/// <summary>One foreground session. Only the control loop interprets stdin. The relay stays transparent.</summary>
internal sealed class CaptureCommand(CliContext context, CaptureProxy proxy, bool json)
{
    private const string Schema = "xbdmbridge.capture.v1";
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private readonly List<Investigation> _investigations = [];
    private Guid? _active;

    private sealed record Investigation(int Number, string Name, long FirstSequence, long? LastSequence, bool Finished);

    public static int Run(CliContext c, IReadOnlyList<string> args)
    {
        var a = CliArguments.Parse(args, 0, 0, ["target", "target-port", "port", "connections"], ["json"]);
        string target = a.Text("target");
        if (!IPAddress.TryParse(target, out var address) || address.ToString() != target ||
            !CaptureProxy.IsAllowedTarget(address))
            throw new CliUsageException("Give an explicitly authorized private IPv4 or loopback address with --target.");
        int targetPort = (int)a.Number("target-port", ListenerOptions.DefaultPort, 1, 65535);
        int port = (int)a.Number("port", ListenerOptions.DefaultPort, 0, 65535);
        var defaults = new TransportLimits();
        var limits = defaults with { Connections = (int)a.Number("connections", defaults.Connections, 1, 64) };
        c.Cancellation.ThrowIfCancellationRequested();
        var proxy = new CaptureProxy(new ListenerOptions(port), new IPEndPoint(address, targetPort), limits, c.Paths.Captures);
        return new CaptureCommand(c, proxy, a.Flag("json")).RunAsync().GetAwaiter().GetResult();
    }

    private async Task<int> RunAsync()
    {
        string session = proxy.Capture.Session.ToString();
        string reason;
        try
        {
            if (!proxy.TryStart(out var error))
                throw new IOException(error);
            var ready = proxy.Capture.Usage;
            Write(new
            {
                schema = Schema, type = "ready", session, listener = $"127.0.0.1:{proxy.Port}",
                port = proxy.Port, path = ready.JournalPath, connectionLimit = proxy.ConnectionLimit
            }, $"Listening on 127.0.0.1:{proxy.Port}. Recording to {ready.JournalPath}\nEnter begin NAME, finish or stop.");
            reason = await ReadCommandsAsync();
        }
        catch (OperationCanceledException) when (context.Cancellation.IsCancellationRequested)
        {
            reason = "canceled";
        }
        finally
        {
            await proxy.DisposeAsync();
        }

        var usage = proxy.Capture.Usage;
        if (_active is not null)
            _investigations[^1] = _investigations[^1] with { LastSequence = usage.Events - 1 };
        bool complete = usage.Finalized && usage.LostEvents == 0 && usage.StorageError is null;
        Write(new
        {
            schema = Schema, type = "stopped", session, reason, path = usage.JournalPath,
            finalized = usage.Finalized, complete, events = usage.Events, rawBytes = usage.RawBytes,
            lostEvents = usage.LostEvents, storageError = usage.StorageError, refusedConnections = proxy.RefusedConnections,
            investigations = _investigations
        }, $"Stopped ({reason}). {usage.JournalPath}\nFinalized: {usage.Finalized} · gaps: {usage.LostEvents} · " +
            $"refused: {proxy.RefusedConnections} · investigations: {_investigations.Count}" +
            (_active is null ? "" : " · last investigation unfinished") +
            (usage.StorageError is null ? "" : $" · storage error: {usage.StorageError}"));
        return complete ? 0 : 1;
    }

    private async Task<string> ReadCommandsAsync()
    {
        while (true)
        {
            // Console.In can block synchronously even on ReadLineAsync. Cancellation must still close the proxy.
            var line = await Task.Run(ReadControlLine, context.Cancellation).WaitAsync(context.Cancellation);
            if (line is null) return "eof";
            if (line == "stop") return "stop";
            if (line == "finish") Finish();
            else if (line.StartsWith("begin ", StringComparison.Ordinal)) Begin(line[6..].Trim());
            else Error("Enter begin NAME, finish or stop.");
            if (proxy.Capture.LostEvents != 0) return "recording_error";
        }
    }

    private string? ReadControlLine()
    {
        var line = new StringBuilder();
        while (true)
        {
            int ch = context.Input.Read();
            if (ch < 0 && line.Length == 0) return null;
            if (ch is < 0 or '\n') return line.Length > 512 ? "" : line.ToString().Trim();
            // Keep one extra character to detect overflow, then drain the rest of the line.
            if (line.Length <= 512) line.Append((char)ch);
        }
    }

    private void Begin(string name)
    {
        if (_active is not null) { Error("Finish the current investigation first."); return; }
        if (_investigations.Count >= GuidedActivity.MaxInvestigations)
        {
            Error("Investigation limit reached. Stop this capture to start another.");
            return;
        }
        if (name.Length >= 2 && name[0] == '"' && name[^1] == '"') name = name[1..^1].Trim();
        var id = Guid.NewGuid();
        string marker;
        try { marker = GuidedActivity.StartMarker(id, name); }
        catch (ArgumentException ex) { Error(ex.Message); return; }
        if (!proxy.Capture.Mark(marker, out long sequence)) { Error("Could not save the start marker."); return; }
        _active = id;
        var scope = new Investigation(_investigations.Count + 1, name, sequence, null, false);
        _investigations.Add(scope);
        Write(new { schema = Schema, type = "begin", investigation = scope },
            $"[{scope.Number}] Began {name} at #{sequence}.");
    }

    private void Finish()
    {
        if (_active is not Guid id) { Error("No investigation is active."); return; }
        if (!proxy.Capture.Mark(GuidedActivity.EndMarker(id), out long sequence))
        {
            Error("Could not save the finish marker.");
            return;
        }
        _active = null;
        var scope = _investigations[^1] with { LastSequence = sequence, Finished = true };
        _investigations[^1] = scope;
        Write(new { schema = Schema, type = "finish", investigation = scope },
            $"[{scope.Number}] Finished {scope.Name} at #{sequence}.");
    }

    private void Error(string message)
    {
        if (json) Write(new { schema = Schema, type = "error", message }, message);
        else context.Fail(message);
    }

    private void Write(object record, string text)
    {
        if (json) context.Output.WriteLine(JsonSerializer.Serialize(record, JsonOptions));
        else context.Block(text);
        context.Output.Flush();
    }
}
