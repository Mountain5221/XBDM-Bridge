using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;
using XbdmBridge.Core;

namespace XbdmBridge.App;

/// <summary>
/// Saves one bounded local text record per unexpected error and decides whether the UI may keep running.
/// Records stay on this machine and may contain private paths or addresses from exception messages.
/// Every member is safe to call from an error handler: failures are traced, never thrown.
/// </summary>
internal sealed class UnhandledErrorReporter
{
    public const int MaxRecordBytes = 64 * 1024;
    public const int MaxRecords = 20;
    public const int RepeatLimit = 3;
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromSeconds(10);
    private const string Truncated = "\n[Record truncated at 65,536 bytes.]";

    private readonly string _directory;
    private readonly Func<DateTimeOffset> _clock;
    private readonly string _version;
    private readonly Lock _gate = new();
    private readonly Queue<DateTimeOffset> _recent = new();
    private Exception? _lastError;
    private string? _lastPath;
    private bool _dialogOpen;

    public UnhandledErrorReporter(string directory, Func<DateTimeOffset> clock, string version)
    {
        _directory = directory;
        _clock = clock;
        _version = version;
    }

    public static UnhandledErrorReporter ForCurrentUser() => new(
        Path.Combine(ResearchStorage.LocalDataRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), "error-logs"),
        () => DateTimeOffset.UtcNow,
        AppVersion.Informational);

    public string Directory => _directory;

    /// <summary>Saves a record and returns its path, or null when it could not be written.
    /// The same exception object reported twice (UI hook, then process hook) is saved once.</summary>
    public string? Record(string source, Exception error)
    {
        DateTimeOffset now;
        lock (_gate)
        {
            if (ReferenceEquals(error, _lastError)) return _lastPath;
            now = _clock();
            _recent.Enqueue(now);
            while (_recent.Count > RepeatLimit) _recent.Dequeue();
        }
        string? path = Write(now, source, error);
        lock (_gate)
        {
            _lastError = error;
            _lastPath = path;
        }
        return path;
    }

    /// <summary>False once <see cref="RepeatLimit"/> errors have been recorded within <see cref="RepeatWindow"/>.</summary>
    public bool ShouldKeepRunning()
    {
        lock (_gate)
            return _recent.Count < RepeatLimit || _clock() - _recent.Peek() > RepeatWindow;
    }

    /// <summary>Claims the single error dialog; false while another error dialog is open.</summary>
    public bool TryBeginDialog()
    {
        lock (_gate)
        {
            if (_dialogOpen) return false;
            _dialogOpen = true;
            return true;
        }
    }

    public void EndDialog()
    {
        lock (_gate) _dialogOpen = false;
    }

    /// <summary>Records a UI-thread error and returns whether it was handled (the app keeps running).
    /// Before the main window is shown, or once errors repeat quickly, it stays unhandled so the
    /// existing crash proceeds. A further error while the dialog is open is recorded without another dialog.</summary>
    public bool HandleUiError(Exception error, bool windowShown, Action<string> showDialog)
    {
        string? path = Record("UI thread", error);
        if (!windowShown || !ShouldKeepRunning()) return false;
        if (!TryBeginDialog()) return true;
        try { showDialog(DialogText(error, path)); }
        finally { EndDialog(); }
        return true;
    }

    public static string DialogText(Exception error, string? path)
    {
        string summary = $"{error.GetType().Name}: {SafeMessage(error)}";
        if (summary.Length > 300) summary = summary[..300] + "…";
        return "XBDM Bridge hit an unexpected error and kept running.\n\n" + summary + "\n\n" +
            "If a capture is active, use Stop & review to finish the recording, then restart XBDM Bridge.\n\n" +
            (path is null ? "The error details could not be saved." : "Details were saved locally:\n" + path);
    }

    internal static string Format(DateTimeOffset at, string version, string source, Exception error)
    {
        var thread = Thread.CurrentThread;
        string text = "XBDM Bridge unexpected error\n" +
            $"Time (UTC): {at.UtcDateTime:O}\n" +
            $"Version: {version}\n" +
            $"Source: {source}\n" +
            $"Thread: {thread.Name ?? "unnamed"} ({thread.ManagedThreadId})\n\n" +
            SafeText(error) + "\n";
        if (Encoding.UTF8.GetByteCount(text) <= MaxRecordBytes) return text;
        int budget = MaxRecordBytes - Encoding.UTF8.GetByteCount(Truncated);
        int low = 0, high = text.Length;
        while (low < high)
        {
            int mid = (low + high + 1) / 2;
            if (Encoding.UTF8.GetByteCount(text.AsSpan(0, mid)) <= budget) low = mid;
            else high = mid - 1;
        }
        if (low > 0 && char.IsHighSurrogate(text[low - 1])) low--;
        return text[..low] + Truncated;
    }

    private string? Write(DateTimeOffset at, string source, Exception error)
    {
        string? staging = null;
        try
        {
            System.IO.Directory.CreateDirectory(_directory);
            string name = $"error-{at.UtcDateTime:yyyyMMdd-HHmmss-fff}-{Guid.NewGuid().ToString("N")[..8]}.txt";
            string path = Path.Combine(_directory, name);
            staging = Path.Combine(_directory, Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllText(staging, Format(at, _version, source, error), new UTF8Encoding(false));
            File.Move(staging, path);
            staging = null;
            Prune();
            return path;
        }
        catch (Exception ex) when (IsStorageFailure(ex))
        {
            Trace.TraceWarning("Could not save an unexpected-error record: {0}", ex.Message);
            return null;
        }
        finally
        {
            if (staging is not null)
            {
                try { File.Delete(staging); }
                catch (Exception ex) when (IsStorageFailure(ex))
                { Trace.TraceWarning("Could not remove a temporary error record: {0}", ex.Message); }
            }
        }
    }

    private void Prune()
    {
        // Names start with a sortable UTC timestamp, so ordinal order is age order.
        var records = System.IO.Directory.GetFiles(_directory, "error-*.txt");
        Array.Sort(records, StringComparer.Ordinal);
        for (int i = 0; i < records.Length - MaxRecords; i++)
        {
            try { File.Delete(records[i]); }
            catch (Exception ex) when (IsStorageFailure(ex))
            { Trace.TraceWarning("Could not remove an old error record: {0}", ex.Message); }
        }
    }

    private static string SafeText(Exception error)
    {
        try { return error.ToString(); }
        catch (Exception ex) { return $"{error.GetType().FullName}: exception text unavailable ({ex.GetType().Name})."; }
    }

    private static string SafeMessage(Exception error)
    {
        try { return error.Message; }
        catch (Exception ex) { return $"message unavailable ({ex.GetType().Name})"; }
    }

    private static bool IsStorageFailure(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException or SecurityException;
}
