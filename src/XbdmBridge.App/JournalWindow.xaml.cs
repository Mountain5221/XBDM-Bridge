using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Microsoft.Win32;
using XbdmBridge.Server;
using XbdmBridge.Core;

namespace XbdmBridge.App;

public partial class JournalWindow : UserControl
{
    private CancellationTokenSource? _operation;
    // Command analysis runs after opening without blocking navigation; it fills the overview and coverage export.
    private CancellationTokenSource? _analysis;
    private bool _closed;
    private string? _journalPath;
    private ProxyDiscoveryReport? _report;
    private ProxyTransactionView? _inspector;
    private ProxyRawEventView? _raw;
    private ProxyRawEventView? _linkedRaw;
    private UserControl? _sourceOrigin;
    private FileTransferView? _files;
    private ActivityView? _activity;

    private CaptureOverview? _overview;
    private bool _started;

    internal event Action<long, CommandExplanation?>? CommandKnowledgeRequested;
    internal event Action<string>? FirstEventDescribed;
    internal event Action<RetainedRequestLink>? RetainedLibraryRequested;
    internal event Action? RetainedCatalogRequested;

    internal void UpdateRetainedCatalog(RetainedFileCatalogResult? catalog, bool checking) =>
        _files?.UpdateLocalCopies(catalog, checking);

    private TextBlock RecordingStatus => ReaderHeader.Provenance;
    private Button CommandsButton => ReaderHeader.OverviewTab;
    private Button ActivityButton => ReaderHeader.ActivityTab;
    private Button InspectButton => ReaderHeader.TransactionsTab;
    private Button RawButton => ReaderHeader.RawTab;
    private Button FilesButton => ReaderHeader.FilesTab;
    private Button BackButton => ReaderHeader.SourceReturnAction;
    private Button CancelButton => ReaderHeader.WorkCancel;

    public JournalWindow(string path, bool startInActivity = false)
    {
        InitializeComponent();
        CommandsButton.Click += ShowCommands;
        ActivityButton.Click += OpenActivity;
        InspectButton.Click += Inspect;
        RawButton.Click += OpenRaw;
        FilesButton.Click += OpenFiles;
        BackButton.Click += ReturnFromSource;
        CancelButton.Click += Cancel;
        ReaderHeader.DescribeAvailability("Checking the recording before enabling sections…",
            "The recording is still being checked.", "The recording is still being checked.");
        Loaded += async (_, _) =>
        {
            if (_started || _closed) return;
            _started = true;
            await OpenCaptureAsync(path);
            if (startInActivity && !_closed) ShowActivity(selectLatest: true);
            await AnalyzeCommandsAsync();
        };
    }

    internal void StopWork()
    {
        _closed = true;
        _operation?.Cancel();
        _analysis?.Cancel();
        ResetViews();
    }

    private async Task OpenCaptureAsync(string path)
    {
        if (_closed || _operation is not null) return;
        using var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        CancelButton.IsEnabled = true;
        UpdateNavigation();
        Feedback.Text = "Checking the recording…";
        RecordingStatus.Text = Feedback.Text;
        try
        {
            var overview = await Task.Run(() => CaptureOverview.Read(path, cancellation.Token), cancellation.Token);
            if (_closed) return;
            _overview = overview;
            _journalPath = path;
            ShowRecordingStatus(overview);
            ShowOverviewFacts(overview);
            Summary.Text = overview.PracticeName is not null ? DescribeOverview(overview) : "";
            ProxyCountHelp.Visibility = Results.Visibility = overview.IsProxy ? Visibility.Visible : Visibility.Collapsed;
            Feedback.Text = overview.IsProxy ? "" : "Choose Activity & investigations for a summary.";
        }
        catch (OperationCanceledException)
        {
            if (!_closed)
            {
                RecordingStatus.Text = "Recording check canceled";
                Feedback.Text = "Select the recording and open again to retry.";
            }
        }
        catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
        {
            if (!_closed)
            {
                RecordingStatus.Text = "Recording could not be opened";
                Feedback.Text = "Could not open recording. Stop any active recorder and check the file and permissions. " + ex.Message;
            }
        }
        finally
        {
            _operation = null;
            if (!_closed) UpdateNavigation();
        }
    }

    private void ShowOverviewFacts(CaptureOverview overview)
    {
        var facts = new List<EvidenceFact>
        {
            EvidenceFact.Count("Recorded events", overview.Journal.Events),
            EvidenceFact.Count("Raw bytes", overview.Journal.RawBytes),
            EvidenceFact.Count("Action markers", overview.MarkerCount),
            EvidenceFact.Count("Reported capture gaps", overview.Journal.LostEvents),
            EvidenceFact.Count("Analyzed connections", _report?.Connections),
            EvidenceFact.Count("Unreadable connections", _report?.UnsupportedStreams),
            EvidenceFact.Count("Bytes not forwarded", _report?.UnconfirmedForwardBytes)
        };
        JournalFacts.ItemsSource = facts;
    }

    private static string DescribeOverview(CaptureOverview overview) => overview.PracticeName is not null
        ? overview.Describe()
        : $"{overview.Journal.Events:N0} events · {overview.Journal.RawBytes:N0} raw bytes · {overview.MarkerCount:N0} action markers";

    private void ShowRecordingStatus(CaptureOverview overview)
    {
        var journal = overview.Journal;
        var source = overview.IsProxy ? "XBDM proxy" :
            overview.PracticeName is { } practice ? $"Practice recording · {practice}" : "Older simulator recording";
        var finalization = !overview.IsJournal ? "Portable archive" :
            journal.Finalized ? "Complete recording" : "Incomplete recording (not stopped normally)";
        var first = overview.FirstObserved?.ToUniversalTime().ToString("yyyy-MM-dd HH:mm:ss 'UTC'") ?? "unknown";
        var gaps = journal.LostEvents switch
        {
            null => "Capture gaps unknown",
            1 => "1 capture gap",
            var count => $"{count:N0} capture gaps"
        };
        FirstEventDescribed?.Invoke(first);
        RecordingStatus.Text = $"{source} · {finalization} · {gaps}" +
            (journal.StorageError is null ? "" : " · Storage fault recorded") +
            (journal.TrailingPartialRecord ? " · Partial trailing record excluded" : "");
        if ((overview.IsJournal && !journal.Finalized) || journal.LostEvents > 0 ||
            journal.StorageError is not null || journal.TrailingPartialRecord)
        {
            RecordingStatus.SetResourceReference(TextBlock.ForegroundProperty, "EvidenceWarning");
            RawButton.Content = "View raw events";
            RawButton.SetResourceReference(StyleProperty, "RecoveryNavigationButton");
        }
    }

    private async Task AnalyzeCommandsAsync()
    {
        if (_closed || _operation is not null || _analysis is not null || _report is not null ||
            _overview is not { IsProxy: true } overview || _journalPath is not { } path) return;
        using var cancellation = new CancellationTokenSource();
        _analysis = cancellation;
        UpdateNavigation();
        try
        {
            var report = await Task.Run(() => ProxyDiscovery.Analyze(path, cancellation.Token), cancellation.Token);
            if (_closed) return;
            if (report.Journal != overview.Journal)
                throw new InvalidDataException("The recording changed since opening. Select and open it again.");
            _report = report;
            Results.ItemsSource = report.Commands;
            DecoderStopsList.ItemsSource = report.DecoderStops;
            DecoderStopsPanel.Visibility = report.DecoderStops.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            DecoderStopsPanel.Header = $"Connections that couldn't be read · {report.DecoderStops.Count:N0} of {report.UnsupportedStreams:N0} shown";
            ShowOverviewFacts(overview);
            Feedback.Text = report.Journal.TrailingPartialRecord
                ? "The last record was incomplete and is left out of the analysis." : "";
        }
        catch (OperationCanceledException)
        { if (!_closed) Feedback.Text = "Command analysis canceled. Export command coverage from Transactions runs it again."; }
        catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
        { if (!_closed) Feedback.Text = "Command analysis failed. Raw events still shows everything recorded. " + ex.Message; }
        finally
        {
            _analysis = null;
            if (!_closed) UpdateNavigation();
        }
    }

    private void ResetViews()
    {
        _inspector?.StopWork();
        _raw?.StopWork();
        _linkedRaw?.StopWork();
        _files?.StopWork();
        _activity?.StopWork();
        _activity = null;
        DetailHost.Content = null;
        _inspector = null;
        _raw = null;
        _linkedRaw = null;
        _sourceOrigin = null;
        _files = null;
    }

    private void Navigate(UserControl? view)
    {
        if (_linkedRaw is not null && view != _linkedRaw)
        {
            _linkedRaw.StopWork();
            _linkedRaw = null;
            _sourceOrigin = null;
        }
        if (_files is not null && view != _files && _sourceOrigin != _files)
        {
            _files.StopWork();
            _files = null;
        }
        if (_activity is not null && view != _activity && _sourceOrigin != _activity)
        {
            _activity.StopWork();
            _activity = null;
        }
        DetailHost.Content = view;
        Overview.Visibility = view is null ? Visibility.Visible : Visibility.Collapsed;
        DetailHost.Visibility = view is null ? Visibility.Collapsed : Visibility.Visible;
        UpdateNavigation();
    }

    private void UpdateNavigation()
    {
        var view = DetailHost.Content;
        var idle = !_closed && _operation is null;
        NavigationState.SetIsSelected(CommandsButton, view is null);
        NavigationState.SetIsSelected(ActivityButton, view is ActivityView);
        NavigationState.SetIsSelected(InspectButton, view is ProxyTransactionView);
        NavigationState.SetIsSelected(RawButton, view is ProxyRawEventView);
        NavigationState.SetIsSelected(FilesButton, view is FileTransferView);
        var proxy = _journalPath is not null && _overview?.IsProxy == true;
        CommandsButton.IsEnabled = idle && _journalPath is not null;
        ActivityButton.IsEnabled = idle && _journalPath is not null;
        InspectButton.IsEnabled = idle && proxy;
        _inspector?.DescribeCoverage(idle && proxy && _analysis is null,
            _analysis is not null ? "Command analysis is still running." : null);
        CancelButton.IsEnabled = !_closed && (_operation is not null || _analysis is not null);
        RawButton.IsEnabled = idle && _journalPath is not null;
        var supportsFiles = _journalPath is { } path &&
            Path.GetExtension(path).Equals(".jsonl", StringComparison.OrdinalIgnoreCase);
        FilesButton.IsEnabled = idle && supportsFiles;

        var transactionReason = _journalPath is null ? "The recording is still being checked." :
            proxy ? null : "Transactions are not available for this recording.";
        var filesReason = _journalPath is null ? "The recording is still being checked." :
            supportsFiles ? null : "File requests aren't available for portable archives.";
        var availability = _operation is not null ? "Checking the recording; sections open when it finishes." :
            _journalPath is null ? "Recording unavailable. Return to Recordings and reopen to retry." :
            _analysis is not null ? "Analyzing commands…" :
            "";
        ReaderHeader.DescribeAvailability(availability,
            idle ? transactionReason : "Still working…",
            idle ? filesReason : "Still working…");
        BackButton.Visibility = _linkedRaw is null ? Visibility.Collapsed : Visibility.Visible;
        BackButton.Content = _sourceOrigin switch
        {
            ActivityView => "← Back to activity",
            ProxyTransactionView => "← Back to transactions",
            FileTransferView => "← Back to file requests",
            _ => "← Back to overview"
        };
    }

    private void ShowCommands(object sender, RoutedEventArgs e)
    {
        if (DetailHost.Content is not null) Navigate(null);
    }

    private void OpenActivity(object sender, RoutedEventArgs e)
    {
        if (DetailHost.Content is not ActivityView) ShowActivity();
    }

    private void ShowActivity(bool selectLatest = false)
    {
        if (_operation is not null || _journalPath is not { } path) return;
        if (_activity is null)
        {
            _activity = new ActivityView(path, selectLatest);
            _activity.SourceRequested += interval => ShowSource(path, new ProxyEventFilter(
                FirstSequence: interval.FirstSequence, LastSequence: interval.LastSequence));
        }
        Navigate(_activity);
    }

    private void Inspect(object sender, RoutedEventArgs e)
    {
        if (DetailHost.Content is ProxyTransactionView || _operation is not null ||
            _overview?.IsProxy != true || _journalPath is not { } path) return;
        if (_inspector is null)
        {
            _inspector = new ProxyTransactionView(path);
            _inspector.CoverageExportRequested += ExportCoverage;
            _inspector.SourceRequested += filter => ShowSource(path, filter);
            _inspector.CommandKnowledgeRequested += (sequence, entry) => CommandKnowledgeRequested?.Invoke(sequence, entry);
        }
        Navigate(_inspector);
    }

    private void OpenDecoderStop(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || _journalPath is not { } path ||
            sender is not FrameworkElement { DataContext: ProxyDecoderStop stop }) return;
        ShowSource(path, new ProxyEventFilter(Connection: stop.Connection.ToString(),
            FirstSequence: stop.SourceSequence, LastSequence: stop.SourceSequence));
    }

    private void ShowSource(string path, ProxyEventFilter filter)
    {
        if (_linkedRaw is not null) return;
        _sourceOrigin = DetailHost.Content as UserControl;
        _linkedRaw = new ProxyRawEventView(path, filter);
        Navigate(_linkedRaw);
        BackButton.Focus();
    }

    private void ReturnFromSource(object sender, RoutedEventArgs e)
    {
        var origin = _sourceOrigin;
        Navigate(origin);
        if (origin?.FindName("SourceButton") is Button source)
        {
            // The returning content must be attached before WPF can restore keyboard focus.
            Dispatcher.InvokeAsync(() =>
            {
                if (source.IsVisible && source.IsEnabled) source.Focus();
            }, DispatcherPriority.Input);
        }
        else if (origin is null) DecoderStopsPanel.Focus();
    }

    private void OpenFiles(object sender, RoutedEventArgs e)
    {
        if (DetailHost.Content is FileTransferView || _operation is not null || _journalPath is not { } path ||
            !Path.GetExtension(path).Equals(".jsonl", StringComparison.OrdinalIgnoreCase)) return;
        if (_files is null)
        {
            _files = new FileTransferView(path);
            _files.SourceRequested += filter => ShowSource(path, filter);
            _files.LibraryRequested += link => RetainedLibraryRequested?.Invoke(link);
        }
        Navigate(_files);
        RetainedCatalogRequested?.Invoke();
    }

    private void OpenRaw(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || _journalPath is not { } path) return;
        // Linked source raw remains distinct from the general raw-event browser.
        if (_raw is not null && ReferenceEquals(DetailHost.Content, _raw)) return;
        _raw ??= new ProxyRawEventView(path);
        Navigate(_raw);
    }

    private async void ExportCoverage()
    {
        if (_operation is not null || _analysis is not null || _closed) return;
        if (_report is null)
        {
            await AnalyzeCommandsAsync();
            if (_report is null || _closed) return;
        }
        var report = _report;
        var dialog = new SaveFileDialog
        {
            Filter = "Coverage summary (*.json)|*.json",
            FileName = "proxy-coverage.json",
            AddExtension = true,
            DefaultExt = ".json"
        };
        if (Window.GetWindow(this) is not { } owner || dialog.ShowDialog(owner) != true) return;
        try
        {
            ProxyCoverageExport.SaveNew(dialog.FileName, report);
            ShowExportResult("Command coverage exported. Check the counts before sharing; the recording is unchanged.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        { ShowExportResult(ex.Message + " Choose a new filename if the destination exists."); }
    }

    private void ShowExportResult(string message)
    {
        if (_inspector is not null) _inspector.ShowFeedback(message);
        else Feedback.Text = message;
    }

    private void Cancel(object sender, RoutedEventArgs e)
    {
        _operation?.Cancel();
        _analysis?.Cancel();
    }
}
