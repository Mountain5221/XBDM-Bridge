using System.Text.Json;

namespace XbdmBridge.Server;

/// <summary>Explicit allowlist projection for sharing aggregate research coverage.
/// Never serializes the original report, arbitrary verbs, notes, paths or payloads.</summary>
public static class ProxyCoverageExport
{
    // Fixed public protocol names only. Unrecognized names are counted, not copied.
    private static readonly string[] Known =
    [
        "altaddr", "bye", "consolefeatures", "dbgname", "debugger", "dirlist", "dmversion",
        "drivefreespace", "drivelist", "getcontext", "getexecstate", "getfile", "getfileattributes",
        "getmem", "getmemex", "getpid", "go", "help", "modules", "modsections", "notify",
        "screenshot", "stop", "systime", "threadinfo", "threads", "walkmem", "xbeinfo", "xexfield"
    ];

    public static void SaveNew(string path, ProxyDiscoveryReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        var known = new List<ProxyCommandSummary>();
        long requests = 0, complete = 0, errors = 0, unresolved = 0, payload = 0;
        foreach (var row in report.Commands)
        {
            if (Array.IndexOf(Known, row.Command) is int index && index >= 0)
                known.Add(row with { Command = Known[index] });
            else
            {
                requests += row.Requests;
                complete += row.Complete;
                errors += row.Errors;
                unresolved += row.Unresolved;
                payload += row.PayloadBytes;
            }
        }
        if (requests > 0) known.Add(new("(other verbs)", requests, complete, errors, unresolved, payload));
        var j = report.Journal;
        var export = new
        {
            schema = 1,
            format = "xbdmbridge-proxy-coverage",
            scope = "Aggregate observed framing only; not proof of client success. Unknown verbs grouped.",
            events = j.Events,
            rawBytes = j.RawBytes,
            finalized = j.Finalized,
            lostEvents = j.LostEvents,
            storageFault = j.StorageError is not null,
            trailingPartialRecord = j.TrailingPartialRecord,
            connections = report.Connections,
            markers = report.Markers,
            unsupportedStreams = report.UnsupportedStreams,
            notificationLines = report.Notifications,
            unconfirmedForwardBytes = report.UnconfirmedForwardBytes,
            commands = known.OrderBy(c => c.Command, StringComparer.Ordinal).ToArray()
        };
        string destination = Path.GetFullPath(path);
        string temporary = Path.Combine(Path.GetDirectoryName(destination)!, $".xbdmbridge-{Guid.NewGuid():N}.tmp");
        bool created = false;
        try
        {
            using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(file, export, new JsonSerializerOptions { WriteIndented = true });
                file.Flush();
            }
            File.Move(temporary, destination);
            created = false;
        }
        finally { if (created) File.Delete(temporary); }
    }
}
