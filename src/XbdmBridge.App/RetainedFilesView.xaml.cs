using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using XbdmBridge.Core;
using XbdmBridge.Server;

namespace XbdmBridge.App;

public partial class RetainedFilesView : UserControl
{
    private readonly string _directory = Path.Combine(AppResearchPaths.Discover().Captures, "retained-downloads");
    private RetainedFileCatalogResult? _catalog;
    private SavedCapture[] _captures = [];
    private RetainedCaptureKey? _capture;
    private RetainedRequestLink? _link;
    private CancellationTokenSource? _operation;
    private bool _closed, _checking, _catalogCurrent, _settingFilters;

    internal event Action<RetainedFileCatalogResult?, bool>? CatalogChanged;
    internal event Action<Action>? ReturnToRequests;

    public RetainedFilesView()
    {
        InitializeComponent();
        EvidenceInspectorLayout.AttachToSelection(EvidenceLayout, Results, InspectorToggle, InspectorSplitter, InspectorPanel,
            allowSidePane: true);
    }

    internal void StopWork()
    {
        _closed = true;
        _operation?.Cancel();
    }

    internal void ShowCaptures()
    {
        var previous = _capture;
        _capture = null;
        _link = null;
        SetScope();
        Captures.SelectedItem = _captures.FirstOrDefault(capture => capture.Key == previous);
    }

    internal void ShowRequest(RetainedRequestLink link)
    {
        _link = link;
        _capture = link.Capture;
        SetScope();
        ReturnButton.Focus();
    }

    private void SetScope()
    {
        Results.SelectedItem = null;
        CapturesButton.Visibility = PayloadFilter.Visibility = _capture.HasValue ? Visibility.Visible : Visibility.Collapsed;
        OpenFolderButton.Visibility = _capture.HasValue ? Visibility.Collapsed : Visibility.Visible;
        ReturnButton.Visibility = LinkedActions.Visibility = _link is null ? Visibility.Collapsed : Visibility.Visible;
        Feedback.Text = "";
        ResetFilters();
    }

    private void BackToCaptures(object sender, RoutedEventArgs e)
    {
        ShowCaptures();
        if (Captures.IsVisible) Captures.Focus();
        else SearchBox.Focus();
    }

    private void BackToRequests(object sender, RoutedEventArgs e)
    {
        if (_link is { } link) ReturnToRequests?.Invoke(link.RestoreFocus);
    }

    private void OpenCapture(object sender, RoutedEventArgs e) => OpenSelectedCapture();

    private void CaptureDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && ItemsControl.ContainerFromElement(Captures, source) is DataGridRow)
            OpenSelectedCapture();
    }

    private void CaptureKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Captures.SelectedItem is null) return;
        e.Handled = true;
        OpenSelectedCapture();
    }

    private void OpenSelectedCapture()
    {
        if (Captures.SelectedItem is not SavedCapture capture) return;
        _capture = capture.Key;
        SetScope();
        CapturesButton.Focus();
    }

    private void CaptureSelected(object sender, SelectionChangedEventArgs e) => UpdateCaptureAction();

    private void UpdateCaptureAction() => OpenCaptureButton.Visibility = _capture is null && Captures.SelectedItem is SavedCapture
        ? Visibility.Visible : Visibility.Collapsed;

    internal async Task RefreshAsync()
    {
        if (_closed) return;
        if (_operation is not null)
        {
            CatalogChanged?.Invoke(_catalogCurrent ? _catalog : null, _checking);
            return;
        }

        using var cancel = new CancellationTokenSource();
        _operation = cancel;
        _checking = true;
        _catalogCurrent = false;
        ScanNotice.Text = "Checking local copies…";
        CatalogChanged?.Invoke(null, true);
        Render();
        try
        {
            var catalog = await Task.Run(() => RetainedFileCatalog.Browse(_directory, cancel.Token), cancel.Token);
            if (_closed) return;
            _catalog = catalog;
            _captures = SavedCapture.Group(catalog.Rows);
            _catalogCurrent = true;
            ScanNotice.Text = (catalog.InvalidArtifacts > 0 ? $"{catalog.InvalidArtifacts:N0} invalid or unreadable artifacts excluded. " : "") +
                (catalog.Limited ? "Scan limit reached. Results are incomplete." : "");
        }
        catch (OperationCanceledException)
        {
            if (!_closed) ScanNotice.Text = _catalog is null ? "Scan canceled. Refresh to retry." :
                "Scan canceled. Showing results from the previous scan.";
        }
        catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
        {
            if (!_closed) ScanNotice.Text = (_catalog is null ? "Scan failed. " : "Scan failed. Showing results from the previous scan. ") + ex.Message;
        }
        finally
        {
            _operation = null;
            _checking = false;
            if (!_closed)
            {
                Render();
                CatalogChanged?.Invoke(_catalogCurrent ? _catalog : null, false);
            }
        }
    }

    private async void Refresh(object sender, RoutedEventArgs e) => await RefreshAsync();
    private void Cancel(object sender, RoutedEventArgs e) => _operation?.Cancel();

    private void OpenFolder(object sender, RoutedEventArgs e)
    {
        try { AppResearchPaths.OpenFolder(_directory); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        { Feedback.Text = ex.Message; }
    }

    private void ControlsChanged()
    {
        bool idle = !_closed && _operation is null;
        RefreshButton.IsEnabled = idle;
        ClearButton.IsEnabled = SearchBox.Text.Length > 0 || PayloadFilter.SelectedIndex > 0;
        ClearButton.Content = PayloadFilter.Visibility == Visibility.Visible ? "Clear filters" : "Clear search";
        ExportButton.IsEnabled = idle && Copies.SelectedItem is RetainedFileRow;
        SaveButton.IsEnabled = RetryButton.IsEnabled = idle && _catalogCurrent && _catalog is { Limited: false };
        CancelButton.Visibility = !idle && !_closed ? Visibility.Visible : Visibility.Collapsed;
        UpdateCaptureAction();
    }

    private void SearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingFilters) Render();
    }

    private void PayloadChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_settingFilters) Render();
    }

    private void ClearFilters(object sender, RoutedEventArgs e) => ResetFilters();

    private void ResetFilters()
    {
        _settingFilters = true;
        try { SearchBox.Clear(); PayloadFilter.SelectedIndex = 0; }
        finally { _settingFilters = false; }
        Render();
    }

    private void Render()
    {
        if (Copies is null) return; // Selection events can fire during InitializeComponent.
        var query = SearchBox.Text.Trim();
        var capture = _captures.FirstOrDefault(item => item.Key == _capture);
        EmptyPanel.Visibility = Visibility.Collapsed;

        if (_capture is null)
        {
            LibraryTitle.Text = "Saved files";
            ScopeLabel.Text = "Recordings with saved files";
            Results.ItemsSource = null;
            Results.Visibility = Visibility.Collapsed;
            var previous = (Captures.SelectedItem as SavedCapture)?.Key;
            var visible = _captures.Where(item => Matches(query, item.Filename, item.Display) ||
                item.Transfers.Any(transfer => transfer.Copies.Any(copy => MatchesCopy(copy, query)))).ToArray();
            Captures.ItemsSource = visible;
            Captures.SelectedItem = visible.FirstOrDefault(item => item.Key == previous);
            CountLabel.Text = FormatCount(visible.Length, _captures.Length, "recording");
            Captures.Visibility = visible.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (visible.Length == 0) ShowEmpty(_captures.Length > 0, "No recordings with saved files", "Saved copies from stopped recordings appear here.");
        }
        else
        {
            var filename = capture?.Filename ?? Path.GetFileName(_link?.JournalPath) ?? "";
            LibraryTitle.Text = capture?.Display ?? (filename.Length > 0
                ? new CaptureCatalogEntry(filename, default).DisplayName : "Capture");
            ScopeLabel.Text = filename;
            Captures.Visibility = Visibility.Collapsed;
            var previous = (Results.SelectedItem as SavedTransfer)?.Key;
            var selectedCopy = Copies.SelectedItem as RetainedFileRow;
            var transfers = capture?.Transfers ?? [];
            var payload = PayloadFilter.SelectedIndex;
            var visible = transfers.Where(transfer =>
                (payload != 1 || transfer.Copies.Any(copy => copy.Complete)) &&
                (payload != 2 || transfer.Copies.Any(copy => !copy.Complete)) &&
                transfer.Copies.Any(copy => MatchesCopy(copy, query))).ToArray();
            Results.ItemsSource = visible;
            Results.SelectedItem = visible.FirstOrDefault(transfer => transfer.Key == (previous ?? _link?.Transfer));
            if (Results.SelectedItem is SavedTransfer current && selectedCopy is not null)
                Copies.SelectedItem = current.Copies.FirstOrDefault(copy => copy.ArtifactId == selectedCopy.ArtifactId &&
                    copy.LocalPath == selectedCopy.LocalPath) ?? current.Copies[0];
            CountLabel.Text = FormatCount(visible.Length, transfers.Length, "transfer");
            OffsetColumn.Visibility = transfers.Any(transfer => transfer.Key.Offset is not (null or 0))
                ? Visibility.Visible : Visibility.Collapsed;
            CopiesColumn.Visibility = transfers.Any(transfer => transfer.CopyCount != 1) ? Visibility.Visible : Visibility.Collapsed;
            Results.Visibility = visible.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (visible.Length > 0)
            {
                if (Results.SelectedItem is not null) Results.ScrollIntoView(Results.SelectedItem);
            }
            else ShowEmpty(transfers.Length > 0, "No saved files for this recording",
                _link?.Request.CanRetain == true ? "Choose Save local copy to save this file." : "Saved transfers from this recording appear here.");
        }

        if (_link is { } link)
        {
            bool hasCopy = capture?.Transfers.Any(transfer => transfer.Key == link.Transfer) == true;
            var condition = link.Transfer is null ? "" : _checking ? " · Checking local copies…" :
                hasCopy ? " · Saved locally" : _catalogCurrent && _catalog is { Limited: false } ? " · Not saved" : " · Local copy status unknown";
            LinkedRequest.Text = $"Request #{link.Request.RequestSequence} · {link.Request.Operation}{condition} · {link.Request.PathLabel}";
            SaveButton.Visibility = link.Request.CanRetain && !hasCopy ? Visibility.Visible : Visibility.Collapsed;
        }
        else SaveButton.Visibility = Visibility.Collapsed;
        ControlsChanged();
    }

    private static bool MatchesCopy(RetainedFileRow copy, string query) =>
        Matches(query, copy.RemotePath, copy.Direction, copy.ArtifactId.ToString());

    private static bool Matches(string query, params string[] fields) => query.Length == 0 ||
        fields.Any(field => field.Contains(query, StringComparison.OrdinalIgnoreCase));

    private static string FormatCount(int visible, int total, string label) => visible switch
    {
        0 => "",
        _ when visible != total => $"{visible:N0} of {total:N0} {label}s",
        1 => $"1 {label}",
        _ => $"{visible:N0} {label}s"
    };

    private void ShowEmpty(bool filtered, string title, string message)
    {
        EmptyTitle.Text = _checking ? "Checking for saved files…" : !_catalogCurrent ? "Saved file status unavailable" :
            filtered ? "No matches" : _catalog is { Limited: true } or { InvalidArtifacts: > 0 } ? "No saved files found in this scan" : title;
        EmptyMessage.Text = _checking ? "Checking saved files…" :
            !_catalogCurrent ? "Refresh to check the library." :
            filtered ? "Clear filters to see the saved files in this view." :
            _catalog is { Limited: true } ? "Some saved files were not checked because the scan limit was reached." :
            _catalog is { InvalidArtifacts: > 0 } ? "Some saved files could not be read and are not shown." : message;
        EmptyPanel.Visibility = Visibility.Visible;
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (Copies is null) return;
        Copies.ItemsSource = (Results.SelectedItem as SavedTransfer)?.Copies;
        Copies.SelectedIndex = Copies.Items.Count > 0 ? 0 : -1;
    }

    private void CopySelected(object sender, SelectionChangedEventArgs e)
    {
        if (Detail is null) return;
        ControlsChanged();
        if (Copies.SelectedItem is not RetainedFileRow row) { Detail.Clear(); return; }
        Detail.Text = DescribeCopy(row);
    }

    internal static string DescribeCopy(RetainedFileRow row)
    {
        var recording = string.Join(" · ",
            row.CaptureFinalized ? "Complete" : "Not stopped normally",
            row.CaptureLostEvents switch { null => "capture gaps unknown", 0 => "no capture gaps", 1 => "1 capture gap", var gaps => $"{gaps:N0} capture gaps" },
            row.CaptureStorageError ? "storage fault recorded" : "no storage fault");
        return $"{row.Direction} · {row.RemotePath}\n" +
            $"{(row.Complete ? "Complete copy" : "Partial copy")}: {row.RetainedLength:N0} of {row.DeclaredLength:N0} bytes ({ByteSize.Format(row.DeclaredLength)})\n" +
            $"Outcome: {OutcomeText.Plain(row.Outcome)}\n\n" +
            $"SHA-256\n{row.Sha256}\n\n" +
            $"Recording · {(row.Mode == "proxy" ? "proxy recording" : row.Mode)}\n{row.CaptureFile}\n{recording}\n" +
            $"Request event #{row.RequestSequence}" + (row.RequestOffset is { } offset ? $" · offset {offset:N0}" : "") + "\n" +
            $"Session {row.Session}\n\n" +
            $"Saved copy\nCopy ID {row.ArtifactId}\n{row.LocalPath}\n\n" +
            "The hash checks the saved copy; it doesn't reflect the file on the console now.";
    }

    private async void Save(object sender, RoutedEventArgs e)
    {
        if (_link is not { Request.CanRetain: true } link || link.Transfer is not { } transfer) return;
        await RunRetention(token =>
        {
            var current = RetainedFileCatalog.Browse(_directory, token);
            if (current.Limited) return "The scan limit prevented checking whether a copy already exists.";
            if (current.Rows.Any(row => RetainedCaptureKey.From(row) == link.Capture && RetainedTransferKey.From(row) == transfer))
                return "A saved copy already exists.";
            var saved = FileTransferExplorer.Retain(link.JournalPath, link.Page, link.Request, _directory, token);
            return $"Saved {saved.RetainedLength:N0} of {saved.DeclaredLength:N0} bytes locally.";
        });
    }

    private async void Retry(object sender, RoutedEventArgs e)
    {
        if (_link is not { } link) return;
        await RunRetention(token =>
        {
            using var lease = new FileStream(link.JournalPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (lease.Length > AutomaticFileRetention.MaxJournalBytes)
                return "This recording is too large to scan automatically. Open a single request to save its file.";
            if (CaptureOverview.Read(link.JournalPath, token).Journal != link.Page.Journal)
                throw new InvalidDataException("The source recording changed. Reopen it from Recordings.");
            return AutomaticFileRetention.Run(link.JournalPath, _directory, token).Describe();
        });
    }

    private async Task RunRetention(Func<CancellationToken, string> save)
    {
        if (_closed || _operation is not null || !_catalogCurrent || _catalog is not { Limited: false }) return;
        using var cancel = new CancellationTokenSource();
        _operation = cancel;
        ControlsChanged();
        Feedback.Text = "Checking source evidence and local copies…";
        try
        {
            var result = await Task.Run(() => save(cancel.Token), cancel.Token);
            if (!_closed) Feedback.Text = result;
        }
        catch (OperationCanceledException) { if (!_closed) Feedback.Text = "Saving canceled."; }
        catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
        { if (!_closed) Feedback.Text = ex.Message; }
        finally { _operation = null; }
        if (!_closed) await RefreshAsync();
    }

    private async void Export(object sender, RoutedEventArgs e)
    {
        if (_closed || _operation is not null || Copies.SelectedItem is not RetainedFileRow row ||
            Window.GetWindow(this) is not { } owner) return;
        if (!ConfirmationDialog.Ask(owner, "Private file evidence", "Export this file without removing private data?",
            "The file may contain sensitive data. A partial copy is not a complete file. Don't run exported files.",
            "Export")) return;
        var dialog = new SaveFileDialog { Filter = "Inert binary (*.bin)|*.bin", FileName = row.SuggestedName,
            AddExtension = true, DefaultExt = ".bin", OverwritePrompt = false };
        if (dialog.ShowDialog(owner) != true) return;
        var destination = dialog.FileName;
        if (Path.GetPathRoot(destination) is not { Length: 3 })
        { Feedback.Text = "Choose a new local drive destination."; return; }
        using var cancel = new CancellationTokenSource();
        _operation = cancel;
        ControlsChanged();
        try
        {
            await Task.Run(() => RetainedFileCatalog.ExportNew(row, destination, cancel.Token), cancel.Token);
            if (!_closed) Feedback.Text = $"Exported {row.RetainedLength:N0} bytes. The saved copy is unchanged.";
        }
        catch (OperationCanceledException) { if (!_closed) Feedback.Text = "Export canceled."; }
        catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
        { if (!_closed) Feedback.Text = ex.Message; }
        finally { _operation = null; if (!_closed) ControlsChanged(); }
    }
}
