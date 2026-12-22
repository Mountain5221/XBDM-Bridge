using System.IO;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using XbdmBridge.Core;
using XbdmBridge.Server;

namespace XbdmBridge.App;

public partial class RecordingsView : UserControl
{
    private const int PageSize = 200;
    private readonly Func<ResearchSession?> _capture;
    private readonly string _library = AppResearchPaths.Discover().Sessions;
    private readonly SessionAnnotations _annotationStore = new(Path.Combine(AppResearchPaths.Discover().Data, "session-annotations"));
    private readonly CancellationTokenSource _lifetime = new();
    private bool _closed;
    private bool _busy;
    private Task _operation = Task.CompletedTask;
    private ResearchSession? _session;
    private string? _openedPath;
    private string? _displayedPath;
    private JournalWindow? _journalView;
    private ActivityView? _activityView;
    private ArchiveTimeline? _timeline;
    private readonly List<CaptureCatalogEntry> _catalogRows = [];
    private ListCollectionView? _catalogView;
    private string[] _catalogTerms = [];
    private string? _catalogSource;
    private bool _settingCatalogFilters;
    private bool _catalogTruncated;
    private bool _catalogLoaded;
    private string? _catalogRefreshError;
    private string? _externalRecordingPath;
    private CancellationTokenSource? _metadataCancellation;
    private GridLength _detailsWidth = new(3, GridUnitType.Star);
    private IReadOnlyList<ArchiveTimelineItem> _results = [];
    private string _appliedSearch = "";
    private string _appliedConnection = "";
    private bool _showTransactions;
    private bool _settingFilters;
    private IReadOnlyDictionary<EventNoteKey, string>? _notes;
    private readonly Dictionary<EventNoteKey, string> _drafts = [];
    private bool _settingNote;
    private int _pageStart;
    private ArchiveSourcePosition? _archiveSourcePosition;
    private UIElement? _knowledgeOrigin;

    internal event Action<RetainedRequestLink>? RetainedLibraryRequested;
    internal event Action? RetainedCatalogRequested;

    internal void UpdateRetainedCatalog(RetainedFileCatalogResult? catalog, bool checking) =>
        _journalView?.UpdateRetainedCatalog(catalog, checking);

    // Existing reader handlers retain ownership of navigation and source-return state.
    private TextBlock ArchiveModeLabel => ArchiveHeader.Provenance;
    private Button ArchiveOverviewButton => ArchiveHeader.OverviewTab;
    private Button ArchiveActivityButton => ArchiveHeader.ActivityTab;
    private Button ArchiveTransactionsButton => ArchiveHeader.TransactionsTab;
    private Button ArchiveRawButton => ArchiveHeader.RawTab;
    private Button AnalyzeProxyButton => ArchiveHeader.ArchiveAnalysisAction;
    private Button ReturnToArchiveSourceButton => ArchiveHeader.SourceReturnAction;

    internal RecordingsView(Func<ResearchSession?> capture)
    {
        _capture = capture;
        InitializeComponent();
        EvidenceInspectorLayout.Attach(ArchiveInspectorToggle, ArchiveSplitterRow, ArchiveDetailRow, ArchiveSplitter, ArchiveInspector);
        ArchiveOverviewButton.Click += ShowArchiveOverview;
        ArchiveActivityButton.Click += OpenActivity;
        ArchiveTransactionsButton.Click += ShowArchiveTransactions;
        ArchiveRawButton.Click += ShowArchiveRaw;
        AnalyzeProxyButton.Click += AnalyzeProxy;
        ReturnToArchiveSourceButton.Click += ReturnFromArchiveSource;
        ArchiveHeader.DescribeAvailability("File requests aren't available for portable archives. Notes and Export copy are.",
            null, "File requests aren't available for portable archives.");
        _catalogView = new ListCollectionView(_catalogRows);
        _catalogView.Filter = item => item is CaptureCatalogEntry file &&
            (_catalogSource is null || file.SourceHint == _catalogSource) &&
            _catalogTerms.All(file.Matches);
        _catalogView.SortDescriptions.Add(new SortDescription(nameof(CaptureCatalogEntry.ListedUtc), ListSortDirection.Descending));
        FileList.ItemsSource = _catalogView;
        CatalogTimeColumn.SortDirection = ListSortDirection.Descending;
        UpdateCatalogSources();
        FilterCatalog(null);
        LibraryLocation.Text = "Storage: " + AppResearchPaths.Discover().Root;
        LibraryLocation.ToolTip = $"Storage: {AppResearchPaths.Discover().Root}\nRecordings: {AppResearchPaths.Discover().Captures}\nArchives: {_library}";
    }

    internal void StopWork()
    {
        _closed = true;
        _metadataCancellation?.Cancel();
        _lifetime.Cancel();
        _lifetime.Dispose();
        StopDetail();
    }

    internal Task RefreshCatalogWhenVisibleAsync() =>
        CatalogPanel.Visibility == Visibility.Visible ? RunOperation(RefreshLibraryAsync) : Task.CompletedTask;

    internal async Task<bool> OpenStoppedRecordingAsync(string path)
    {
        while (!_closed && _busy) await _operation;
        if (_closed || !ConfirmDiscardDrafts()) return false;
        OpenJournal(path, startInActivity: true);
        return true;
    }

    internal void FocusRecording() => ReturnButton.Focus();

    private async void SaveCurrent(object sender, RoutedEventArgs e)
    {
        await RunOperation(async token =>
        {
            var session = await Task.Run(_capture, token);
            if (session is null)
            {
                Feedback.Text = "Start a capture in Capture first.";
                return;
            }
            var stem = $"capture-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{session.Id.ToString()[..8]}";
            var path = Path.Combine(_library, stem + ".json");
            await Task.Run(() =>
            {
                Directory.CreateDirectory(_library);
                SessionArchive.SaveNew(path, session, token);
            }, token);
            if (_closed) return;
            await RefreshLibraryAsync(token, path);
            if (!_closed) Feedback.Text = $"Saved {session.Entries.Count:N0} events to {Path.GetFileName(path)}.";
        });
    }

    internal async Task<bool> CreatePracticeAsync(Action showRecordings)
    {
        if (_closed || _busy || !ConfirmDiscardDrafts()) return false;
        showRecordings();
        string? created = null;
        await RunOperation(async token =>
        {
            var sample = PracticeCapture.Create();
            var path = Path.Combine(_library, $"practice-v1-{sample.Id}.json");
            await Task.Run(() =>
            {
                Directory.CreateDirectory(_library);
                SessionArchive.SaveNew(path, sample, token);
            }, token);
            created = path;
            if (!_closed) await RefreshLibraryAsync(token, path);
        });
        if (!_closed && created is { } saved)
            await OpenRecordingAsync(saved, confirmDiscard: false);
        return true;
    }

    private async Task OpenRecordingAsync(string path, bool confirmDiscard = true)
    {
        if (_closed || _busy || (confirmDiscard && !ConfirmDiscardDrafts())) return;
        if (Path.GetExtension(path).Equals(".jsonl", StringComparison.OrdinalIgnoreCase))
        {
            OpenJournal(path);
            return;
        }
        await OpenAsync(path);
    }

    private void OpenJournal(string path, bool startInActivity = false)
    {
        ClearArchive();
        SetDisplayedPath(path);
        ShowJournal(path, startInActivity);
    }

    private void SetDisplayedPath(string path)
    {
        _displayedPath = path;
        var entry = new CaptureCatalogEntry(path, default);
        OpenedLabel.Text = entry.DisplayName;
        OpenedFilename.Text = entry.Name;
        RecordingDetails.IsChecked = false;
        OpenedTimestamp.Text = "";
        OpenedLabel.ToolTip = path;
        var match = _catalogRows.FirstOrDefault(file => file.FullPath.Equals(path, StringComparison.OrdinalIgnoreCase));
        if (match is null) _externalRecordingPath = path;
        if (match is not null && _catalogView?.Contains(match) == true)
        {
            FileList.SelectedItem = match;
            FileList.ScrollIntoView(match);
        }
    }

    private void StopArchiveActivity()
    {
        _activityView?.StopWork();
        _activityView = null;
        ArchiveActivityHost.Content = null;
        ArchiveActivityHost.Visibility = Visibility.Collapsed;
    }

    private void StopDetail()
    {
        HideCommandKnowledge();
        ClearArchiveSourcePosition();
        _journalView?.StopWork();
        _journalView = null;
        StopArchiveActivity();
        JournalHost.Content = null;
        JournalHost.Visibility = BackToArchiveButton.Visibility = Visibility.Collapsed;
    }

    private void ClearArchive()
    {
        StopDetail();
        _session = null;
        _openedPath = null;
        _timeline = null;
        _notes = null;
        _drafts.Clear();
        _results = [];
        EventList.ItemsSource = null;
        UpdateSelection();
        ExportButton.IsEnabled = false;
    }

    private async void ReturnToRecordings(object sender, RoutedEventArgs e)
    {
        if (!ConfirmDiscardDrafts()) return;
        var returningPath = _displayedPath;
        ClearArchive();
        _displayedPath = null;
        ReaderPanel.Visibility = Visibility.Collapsed;
        CatalogPanel.Visibility = Visibility.Visible;
        Feedback.Text = "";
        await RunOperation(token => RefreshLibraryAsync(token, returningPath));
        if (!_closed) FileList.Focus();
    }

    private void BackToArchive(object sender, RoutedEventArgs e)
    {
        StopDetail();
        if (_session is null) return;
        ArchivePanel.Visibility = Visibility.Visible;
        ShowArchiveOverview();
        ExportButton.Visibility = Visibility.Visible;
        ExportButton.IsEnabled = true;
        Feedback.Text = "Returned to the opened archive.";
    }

    private async Task OpenAsync(string path)
    {
        await RunOperation(async token =>
        {
            var (session, timeline) = await Task.Run(() =>
            {
                var opened = SessionArchive.Load(path, token);
                return (opened, new ArchiveTimeline(opened, token));
            }, token);
            IReadOnlyDictionary<EventNoteKey, string>? notes = null;
            string? warning = null;
            try { notes = await Task.Run(() => _annotationStore.Load(session.Id), token); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                warning = $"Recording opened. Notes could not be loaded. {ex.Message}";
            }
            if (_closed) return;
            ClearArchive();
            _session = session;
            _openedPath = path;
            SetDisplayedPath(path);
            ShowReader();
            ArchivePanel.Visibility = Visibility.Visible;
            ShowArchiveOverview();
            _timeline = timeline;
            _notes = notes;
            _drafts.Clear();
            _pageStart = 0;
            SessionSummary.ToolTip = $"Session {session.Id}";
            UpdateSessionSummary();
            ExportButton.Visibility = Visibility.Visible;
            ExportButton.IsEnabled = true;
            ArchiveActivityButton.IsEnabled = true;
            var isProxy = session.Entries.Any(e => e.Kind == "proxy-session");
            AnalyzeProxyButton.IsEnabled = isProxy;
            AnalyzeProxyButton.Visibility = isProxy ? Visibility.Visible : Visibility.Collapsed;
            FilterPanel.IsEnabled = true;
            ArchiveSearch.Clear();
            ArchiveConnection.Clear();
            _appliedSearch = _appliedConnection = "";
            _settingFilters = true;
            TransactionToggle.IsChecked = false;
            _settingFilters = false;
            SetView(false);
            _results = timeline.Find(false, "", "", notes, token);
            ShowPage();
            Feedback.Text = warning ?? (IsPractice(session)
                ? "Offline practice: choose Activity & investigations, then Read console information. Help explains the expected results."
                : "Recording opened.");
        });
    }

    private async void ExportCopy(object sender, RoutedEventArgs e)
    {
        if (_journalView is not null || _session is not { } session) return;
        if (session.Entries.Any(e => e.Kind == "proxy-session") &&
            !ConfirmationDialog.Ask(Window.GetWindow(this), "Private console recording", "Export a copy without removing private data?",
                "The copy may contain console keys, identifiers and memory. Review it before sharing.",
                "Export")) return;
        var dialog = new SaveFileDialog
        {
            Filter = "Portable JSON archive (*.json)|*.json",
            FileName = "capture-copy.json",
            AddExtension = true,
            DefaultExt = ".json",
            OverwritePrompt = false
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var path = dialog.FileName;
        if (!Path.IsPathFullyQualified(path) || Path.GetPathRoot(path) is not { Length: 3 } ||
            !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            Feedback.Text = "Choose a new .json file on a local drive.";
            return;
        }
        await RunOperation(async token =>
        {
            await Task.Run(() => SessionArchive.SaveNew(path, session, token), token);
            if (!_closed) Feedback.Text = $"Exported {session.Entries.Count:N0} events to {path}.";
        });
    }

    private Task RunOperation(Func<CancellationToken, Task> operation)
    {
        if (_closed || _busy) return Task.CompletedTask;
        _busy = true;
        return _operation = RunOperationAsync(operation);
    }

    private async Task RunOperationAsync(Func<CancellationToken, Task> operation)
    {
        Controls.IsEnabled = false;
        try { await operation(_lifetime.Token); }
        catch (OperationCanceledException) when (_closed) { }
        catch (Exception ex) when (ExpectedFailures.IsLocalDataOrUnsupportedPath(ex))
        {
            if (!_closed) Feedback.Text = ex.Message;
        }
        finally
        {
            _busy = false;
            if (!_closed) Controls.IsEnabled = true;
        }
    }

    private sealed record ArchivedEvent(EventNoteKey Key, TrafficRow Traffic, TransactionRow? Transaction, string? Note)
    {
        public string NoteLabel => Note is null ? "" : "Yes";
    }

    private sealed record ArchiveSourcePosition(bool FromActivity, bool Transactions, string Search, string Connection,
        string AppliedSearch, string AppliedConnection, int PageStart, EventNoteKey? Selection);
}
