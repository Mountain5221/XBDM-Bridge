using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows.Data;
using XbdmBridge.Core;
using XbdmBridge.Server;

namespace XbdmBridge.App;

internal enum CaptureSetupField { ConsoleAddress, ConsolePort, ListenerPort, ConnectionLimit }

internal sealed class LiveTrafficViewModel : INotifyPropertyChanged
{
    private const int VisibleLimit = 500;
    private CaptureProxy? _server;
    private string _targetAddress = "";
    private string _targetPort = "730";
    private string _port = "730";
    private string _maxConnections = "16";
    private string _setupError = "";
    private string _startFailure = "";
    private int? _listeningPort;

    public string TargetAddress
    {
        get => _targetAddress;
        set => SetSetupInput(ref _targetAddress, value);
    }

    public string TargetPort
    {
        get => _targetPort;
        set => SetSetupInput(ref _targetPort, value);
    }

    public string Port
    {
        get => _port;
        set
        {
            SetSetupInput(ref _port, value);
            Changed(nameof(ListenerEndpoint));
            Changed(nameof(ListenerHint));
        }
    }
    public string MaxConnections
    {
        get => _maxConnections;
        set => SetSetupInput(ref _maxConnections, value);
    }

    private bool _saveFileCopies = true;
    /// <summary>Whether stopping extracts copies of transferred files. Read when the capture stops, so it can
    /// change while recording. The recording itself always keeps every relayed byte.</summary>
    public bool SaveFileCopies { get => _saveFileCopies; set => Set(ref _saveFileCopies, value); }
    public bool CanChangeFileCopies => !_isStopping;

    internal CaptureSetupField? InvalidSetupField { get; private set; }
    public string ConsoleSetupError => InvalidSetupField is CaptureSetupField.ConsoleAddress or CaptureSetupField.ConsolePort ? _setupError : "";
    public string ListenerSetupError => InvalidSetupField is CaptureSetupField.ListenerPort or CaptureSetupField.ConnectionLimit ? _setupError : "";
    public string StartFailure { get => _startFailure; private set => Set(ref _startFailure, value); }

    public string ListenerEndpoint => _listeningPort is { } boundPort ? $"127.0.0.1:{boundPort}" :
        int.TryParse(Port, out var port) && port is > 0 and <= 65535 ? $"127.0.0.1:{port}" : "127.0.0.1";
    public string ListenerHint => _isStopping ? "Finishing this recording." :
        IsRunning ? "Connect your Xbox tool to this address." :
        Port.Trim() == "0" ? "Port assigned on start." : "Connect your tool here after starting.";

    private ResearchCapture? _capture;
    private Task<string?>? _stopping;
    private bool _isStopping;
    private CancellationTokenSource? _fileRetention;
    private bool _skipRetentionOnStop;
    public bool IsRetainingFiles => _fileRetention is not null;
    public void CancelFileRetention() => _fileRetention?.Cancel();
    private int _nextIndex;
    private string _status = "Stopped";
    private bool _hasLocalClient;
    private string _summary = "0 connections  ·  0 retained events  ·  0 capture gaps";
    private string _message = "";
    private string _markerNote = "";
    private Guid? _investigationId;
    private string _investigationName = "";
    public bool CanBeginInvestigation => IsRunning && _investigationId is null;
    public bool CanFinishInvestigation => IsRunning && _investigationId is not null;
    public string InvestigationStatus => _investigationId is null ? "" : $"Investigating · {_investigationName}";
    private void NotifyInvestigation()
    {
        Changed(nameof(CanBeginInvestigation));
        Changed(nameof(CanFinishInvestigation));
        Changed(nameof(InvestigationStatus));
    }

    public void BeginInvestigation()
    {
        if (!CanBeginInvestigation || _capture is not { } capture) return;
        var id = Guid.NewGuid();
        var name = MarkerNote.Trim();
        string marker;
        try { marker = GuidedActivity.StartMarker(id, name); }
        catch (ArgumentException ex) { Message = ex.Message; return; }
        if (!capture.Mark(marker))
        {
            Message = "The start marker could not be saved. The investigation was not started.";
            Refresh();
            return;
        }
        _investigationId = id;
        _investigationName = name;
        MarkerNote = "";
        NotifyInvestigation();
        Message = "Investigation started. Do one action in your tool, then choose Finish investigation.";
        Refresh();
    }

    public void FinishInvestigation()
    {
        if (!CanFinishInvestigation || _capture is not { } capture || _investigationId is not { } id) return;
        if (!capture.Mark(GuidedActivity.EndMarker(id)))
        {
            Message = "The finish marker could not be saved. The investigation is still open.";
            Refresh();
            return;
        }
        _investigationId = null;
        _investigationName = "";
        NotifyInvestigation();
        Message = "Investigation finished. Stop & review opens it in Recordings.";
        Refresh();
    }
    private TrafficRow? _selectedTraffic;
    private string _searchText = "";
    private string _connectionFilter = "";
    private int _sessionConnectionLimit = 16;
    private long _sessionRefusedConnections;

    public event PropertyChangedEventHandler? PropertyChanged;
    public ObservableCollection<TrafficRow> Traffic { get; } = [];
    public ICollectionView TrafficView { get; }

    private readonly Func<string> _capturesDirectory;

    public LiveTrafficViewModel() : this(() => AppResearchPaths.Discover().Captures) { }

    // Tests supply a temporary folder; the app resolves the active research root when a capture starts.
    internal LiveTrafficViewModel(Func<string> capturesDirectory)
    {
        _capturesDirectory = capturesDirectory;
        TrafficView = CollectionViewSource.GetDefaultView(Traffic);
        TrafficView.Filter = value => value is TrafficRow row && row.Matches(SearchText, ConnectionFilter);
    }

    public string SearchText
    {
        get => _searchText;
        set { Set(ref _searchText, value); TrafficView.Refresh(); }
    }

    public string ConnectionFilter
    {
        get => _connectionFilter;
        set { Set(ref _connectionFilter, value); TrafficView.Refresh(); }
    }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool HasLocalClient { get => _hasLocalClient; private set => Set(ref _hasLocalClient, value); }
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    private LiveTrafficCounts _counts = new("0/16", "0", "0", "0");
    public LiveTrafficCounts Counts { get => _counts; private set => Set(ref _counts, value); }
    private string _captureStorage = "";
    public string CaptureStorage { get => _captureStorage; private set => Set(ref _captureStorage, value); }
    private string _captureProblem = "";
    public string CaptureProblem
    {
        get => _captureProblem;
        private set
        {
            if (_captureProblem == value) return;
            Set(ref _captureProblem, value);
            Changed(nameof(HasCaptureProblem));
        }
    }
    public bool HasCaptureProblem => CaptureProblem.Length != 0;
    public string CaptureRecovery => _isStopping ? "Review the recording after it is saved." :
        IsRunning ? "Use Stop & review to open the recording." :
        "Use Review last recording to open it.";
    private string _journalLocation = "";
    public string JournalLocation { get => _journalLocation; private set => Set(ref _journalLocation, value); }
    public string Message { get => _message; private set => Set(ref _message, value); }
    public string MarkerNote { get => _markerNote; set => Set(ref _markerNote, value); }
    public bool CanStart => _server is null && !_isStopping;
    public bool IsRunning => _server is not null && !_isStopping;
    public string? LastRecordingPath { get; private set; }
    public bool HasStoppedRecording => LastRecordingPath is not null;
    public ResearchSession? SnapshotSession()
    {
        var capture = _capture;
        if (capture is null) return null;
        if (capture.Usage.JournalPath is not null && _server is not null)
            throw new InvalidDataException("Stop the capture before saving a portable archive.");
        return capture.SnapshotSession();
    }

    public TrafficRow? SelectedTraffic
    {
        get => _selectedTraffic;
        set
        {
            Set(ref _selectedTraffic, value);
            TrafficDetail = value?.FormatDetail() ?? "Select an event to inspect its detail.";
        }
    }

    private string _trafficDetail = "Select an event to inspect its detail.";
    public string TrafficDetail { get => _trafficDetail; private set => Set(ref _trafficDetail, value); }

    public async Task StartAsync()
    {
        if (!CanStart) return;
        SetSetupError(null, "");
        StartFailure = "";
        Message = "";
        if (!IPAddress.TryParse(TargetAddress.Trim(), out var address) || !CaptureProxy.IsAllowedTarget(address))
        {
            SetSetupError(CaptureSetupField.ConsoleAddress, "Enter a private IPv4 address or a loopback mock address.");
            return;
        }
        if (!int.TryParse(TargetPort, out var targetPort) || targetPort is < 1 or > 65535)
        {
            SetSetupError(CaptureSetupField.ConsolePort, "Enter a console port from 1 to 65535.");
            return;
        }
        if (!int.TryParse(Port, out var port) || port is < 0 or > 65535)
        {
            SetSetupError(CaptureSetupField.ListenerPort, "Enter a local port from 0 to 65535. Use 0 to choose an available port.");
            return;
        }
        if (!int.TryParse(MaxConnections, out var connections) || connections is < 1 or > 64)
        {
            SetSetupError(CaptureSetupField.ConnectionLimit, "Enter a connection limit from 1 to 64.");
            return;
        }
        if (IPAddress.IsLoopback(address) && targetPort == port)
        {
            SetSetupError(CaptureSetupField.ListenerPort, "For a loopback mock, choose a different local listener port or use 0.");
            return;
        }
        var limits = new TransportLimits { Connections = connections };
        CaptureProxy candidate;
        try
        {
            candidate = new CaptureProxy(new ListenerOptions(port), new IPEndPoint(address, targetPort),
                limits, _capturesDirectory());
        }
        catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
        {
            StartFailure = "Could not start capture. " + ex.Message;
            return;
        }
        if (!candidate.TryStart(out var error))
        {
            await candidate.DisposeAsync();
            StartFailure = $"Could not start capture. {error}";
            return;
        }

        _stopping = null;
        _skipRetentionOnStop = false;
        _listeningPort = candidate.Port;
        _server = candidate;
        _sessionConnectionLimit = candidate.ConnectionLimit;
        _sessionRefusedConnections = 0;
        _capture = candidate.Capture;
        _investigationId = null;
        _investigationName = "";
        _nextIndex = 0;
        SelectedTraffic = null;
        Traffic.Clear();
        Message = "Recording to a local file.";
        NotifyLifecycle();
        Refresh();
    }

    public Task<string?> StopAsync(bool retainFiles = true)
    {
        if (!retainFiles) { _skipRetentionOnStop = true; CancelFileRetention(); }
        if (_stopping is { IsCompleted: false }) return _stopping;
        if (_server is not { } server) return Task.FromResult<string?>(null);
        _isStopping = true;
        // Start the stop before any notification: if a UI reaction to them fails, the recording is
        // still finished and the controls are restored when the stop completes.
        _stopping = FinishStopAsync(server, retainFiles, SaveFileCopies);
        HasLocalClient = false;
        Status = "Saving recording";
        Message = "Stopping and saving the recording…";
        NotifyLifecycle();
        return _stopping;
    }

    /// <summary>Best effort before the app ends after an unhandled error: closes the active capture so its
    /// recording gets its end record. Safe from any thread. Returns false when it did not finish in time.</summary>
    internal bool FinalizeBeforeExit(TimeSpan timeout)
    {
        if (_server is not { } server) return true;
        try
        {
            // Off the UI thread, so a blocked or crashing dispatcher cannot hold up the close.
            return Task.Run(async () => await server.DisposeAsync()).Wait(timeout);
        }
        catch (AggregateException ex)
        {
            System.Diagnostics.Trace.TraceWarning("Could not finish the recording before exit: {0}", ex.InnerException?.Message);
            return false;
        }
    }

    private async Task<string?> FinishStopAsync(CaptureProxy server, bool retainFiles, bool saveFileCopies)
    {
        try
        {
            // Start the work on the next dispatcher turn so _stopping is still in progress when StopAsync
            // returns; otherwise a capture that closes instantly finishes first and a second call cannot share it.
            await Task.Yield();
            await server.DisposeAsync();
            _sessionRefusedConnections = server.RefusedConnections;
            _server = null;
            var usage = server.Capture.Usage;
            LastRecordingPath = usage.JournalPath;
            bool incomplete = usage.LostEvents != 0 || usage.StorageError is not null;
            Message = incomplete
                ? "Recording incomplete. Use Raw events to see what was saved."
                : "Recording saved.";
            if (_investigationId is not null)
            {
                Message += " The open investigation was not finished.";
                _investigationId = null;
                _investigationName = "";
            }
            Refresh();
            if (retainFiles && !saveFileCopies)
                Message += " File copies were not saved.";
            else if (retainFiles && !_skipRetentionOnStop && usage.JournalPath is { } journal)
            {
                using var cancel = new CancellationTokenSource();
                _fileRetention = cancel;
                Status = "Checking file transfers";
                Changed(nameof(IsRetainingFiles));
                NotifyLifecycle();
                var stoppedMessage = Message;
                Message = "Capture stopped. Checking for file transfers to save…";
                try
                {
                    var directory = Path.Combine(_capturesDirectory(), "retained-downloads");
                    var report = await Task.Run(() => AutomaticFileRetention.Run(journal, directory, cancel.Token));
                    Message = stoppedMessage + " " + report.Describe();
                }
                finally
                {
                    _fileRetention = null;
                    Changed(nameof(IsRetainingFiles));
                }
            }
            Status = incomplete ? "Recording incomplete" : "Stopped";
            return usage.JournalPath;
        }
        finally
        {
            _listeningPort = null;
            _isStopping = false;
            // If the stop failed after the proxy closed, don't leave a "saving" status behind.
            if (_server is null && Status is "Saving recording" or "Checking file transfers")
            {
                var usage = server.Capture.Usage;
                Status = usage.LostEvents != 0 || usage.StorageError is not null ? "Recording incomplete" : "Stopped";
            }
            NotifyLifecycle();
        }
    }

    public void Refresh()
    {
        if (_capture is not { } capture) return;

        var batch = capture.ReadRecent(_nextIndex, VisibleLimit);
        _nextIndex = batch.RetainedCount;
        while (Traffic.Count != 0 && Traffic.Count + batch.Entries.Length > VisibleLimit)
            Traffic.RemoveAt(0);
        foreach (var entry in batch.Entries)
            Traffic.Add(new TrafficRow(entry));

        var usage = capture.Usage;
        double pressure = Math.Max((double)usage.Events / usage.EventLimit,
            (double)usage.RawBytes / usage.RawLimit);
        if (usage.JournalPath is not null) pressure = Math.Max(pressure, usage.JournalBytes / (4.0 * 1024 * 1024 * 1024));
        CaptureStorage = $"Raw {usage.RawBytes / 1048576.0:N2}/{usage.RawLimit / 1048576.0:N0} MiB  ·  Events {usage.Events:N0}/{usage.EventLimit:N0}" +
            (usage.JournalPath is null ? "" : $"  ·  Disk {usage.JournalBytes / 1048576.0:N2}/4096 MiB") +
            (pressure >= 0.8 ? "  ·  Approaching limit" : "");
        CaptureProblem = usage.StorageError is { } error ? $"Storage error · {error}" :
            usage.LostEvents != 0 ? $"{usage.LostEvents:N0} capture {(usage.LostEvents == 1 ? "gap" : "gaps")} recorded." : "";
        JournalLocation = usage.JournalPath ?? "";
        _sessionRefusedConnections = _server?.RefusedConnections ?? _sessionRefusedConnections;
        var active = _server?.ActiveConnections ?? 0;
        HasLocalClient = IsRunning && active != 0;
        if (IsRunning)
            Status = HasCaptureProblem ? "Recording incomplete" :
                active == 0 ? "Waiting for Xbox tool" : active == 1 ? "Local client connected" : "Local clients connected";
        Counts = new($"{active}/{_sessionConnectionLimit}", $"{_sessionRefusedConnections:N0}",
            $"{batch.RetainedCount:N0}", $"{batch.LostEvents:N0}");
        Summary = $"{active}/{_sessionConnectionLimit} local clients  ·  {_sessionRefusedConnections} refused  ·  " +
            $"{batch.RetainedCount:N0} retained events  ·  {batch.LostEvents:N0} capture gaps";
    }

    public void Mark()
    {
        if (!IsRunning || _capture is not { } capture) return;
        if (string.IsNullOrWhiteSpace(MarkerNote))
        {
            Message = "Enter a note before adding a marker.";
            return;
        }
        if (!capture.Mark(MarkerNote.Trim()))
        {
            Message = "The recording is full. The marker was not added.";
            Refresh();
            return;
        }
        MarkerNote = "";
        Message = "Marker added.";
        Refresh();
    }

    private void NotifyLifecycle()
    {
        Changed(nameof(CanStart));
        Changed(nameof(CanChangeFileCopies));
        Changed(nameof(IsRunning));
        Changed(nameof(ListenerEndpoint));
        Changed(nameof(ListenerHint));
        Changed(nameof(CaptureRecovery));
        Changed(nameof(HasStoppedRecording));
        NotifyInvestigation();
    }

    private void SetSetupInput(ref string field, string value, [CallerMemberName] string? name = null)
    {
        if (field == value) return;
        Set(ref field, value, name);
        if (InvalidSetupField is not null) SetSetupError(null, "");
        StartFailure = "";
    }

    private void SetSetupError(CaptureSetupField? field, string message)
    {
        InvalidSetupField = field;
        _setupError = message;
        Changed(nameof(ConsoleSetupError));
        Changed(nameof(ListenerSetupError));
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Changed(name);
    }

    private void Changed(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

internal sealed record LiveTrafficCounts(string Clients, string Refused, string Retained, string Gaps);

internal sealed class TrafficRow(CaptureEntry entry)
{
    private const int PreviewBytes = 1024;
    public long Sequence => entry.Sequence;
    public string Time => $"{entry.Elapsed.TotalSeconds:0.000}s";
    public string Connection => entry.Connection.Value == Guid.Empty ? "—" : entry.Connection.ToString()[..8];
    public string Event => entry.Detail is "proxy client-to-console" or "proxy console-to-client" ? entry.Detail : entry.Traffic?.Direction switch
    {
        TrafficDirection.ClientToSimulator => "Received",
        TrafficDirection.SimulatorToClient => "Sent bytes",
        _ => entry.Kind
    };
    public string Summary => entry.Traffic is { } traffic
        ? $"{traffic.Length:N0} bytes at offset {traffic.Offset:N0}"
        : entry.Kind == "request" ? CommandReference.Meaning(entry.Detail) + " · " +
            (entry.Detail is { Length: > 100 } request ? request[..100] + "…" : entry.Detail ?? "")
        : entry.Detail is { Length: > 160 } detail ? detail[..160] + "…" : entry.Detail ?? "";
    public bool Matches(string text, string connectionPrefix) => CaptureSearch.Matches(entry, text, connectionPrefix);

    public string FormatDetail()
    {
        var result = new StringBuilder($"#{Sequence}  ·  {Time}  ·  {Event}");
        result.Append($"\nCaptured  {entry.At:O}");
        if (entry.Connection.Value != Guid.Empty) result.Append($"\nConnection  {entry.Connection}");
        if (entry.Request is { } request) result.Append($"\nRequest  {request}");
        if (entry.Action is { } action) result.Append($"\nAction  {action}");
        if (entry.Kind == "request") result.Append($"\n\n{CommandReference.Explain(entry.Detail)}\nOriginal request:");
        if (entry.Detail is { } detail) result.Append($"\n\n{detail}");
        if (entry.Traffic is { } traffic && entry.Hex is { } hex)
        {
            var preview = hex.AsSpan(0, Math.Min(hex.Length, PreviewBytes * 2));
            var bytes = Convert.FromHexString(preview);
            var ascii = new string(Array.ConvertAll(bytes, value => value is >= 32 and <= 126 ? (char)value : '.'));
            result.Append($"\n{Summary}\n\nHex\n{preview}\n\nASCII\n{ascii}");
            if (traffic.Length > PreviewBytes) result.Append($"\n\nPreview shows the first {PreviewBytes:N0} bytes.");
        }
        return result.ToString();
    }
}
