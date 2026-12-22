using System.IO;
using System.Windows;
using System.Windows.Controls;
using XbdmBridge.Server;
using XbdmBridge.Core;

namespace XbdmBridge.App;

public partial class FileTransferView : UserControl
{
    private readonly string _path;
    private FileTransferPage? _page;
    private CancellationTokenSource? _operation;
    private bool _closed, _started;
    private RetainedFileCatalogResult? _catalog;
    private bool _checkingCopies;

    private sealed record RequestDisplay(FileTransferRow Row, string LocalCopy);

    internal event Action<ProxyEventFilter>? SourceRequested;
    internal event Action<RetainedRequestLink>? LibraryRequested;

    public FileTransferView(string path)
    {
        _path = path;
        InitializeComponent();
        EvidenceInspectorLayout.AttachToSelection(EvidenceLayout, Results, InspectorToggle, InspectorSplitter, InspectorPanel,
            allowSidePane: false);
        Loaded += async (_, _) =>
        {
            if (_started || _closed) return;
            _started = true;
            await LoadPage(0);
        };
    }

    internal void StopWork()
    {
        if (_closed) return;
        _closed = true;
        _operation?.Cancel();
    }

    internal void UpdateLocalCopies(RetainedFileCatalogResult? catalog, bool checking)
    {
        if (_closed) return;
        _catalog = catalog;
        _checkingCopies = checking;
        ApplyPageSearch();
    }

    private void BrowseLibrary(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || _page is not { } page || Results.SelectedItem is not RequestDisplay selected) return;
        LibraryRequested?.Invoke(new RetainedRequestLink(_path, page, selected.Row, () =>
        {
            if (!_closed && LibraryButton.IsVisible) LibraryButton.Focus();
        }));
    }

    private async void Refresh(object sender, RoutedEventArgs e) => await LoadPage(0);
    private async void Next(object sender, RoutedEventArgs e) =>
        await LoadPage((_page?.Skip ?? 0) + FileTransferExplorer.PageSize);
    private async void Previous(object sender, RoutedEventArgs e) =>
        await LoadPage(Math.Max(0, (_page?.Skip ?? 0) - FileTransferExplorer.PageSize));
    private void Cancel(object sender, RoutedEventArgs e) => _operation?.Cancel();

    private void UpdateControls()
    {
        bool idle = !_closed && _operation is null;
        var selected = Results.SelectedItem as RequestDisplay;
        RefreshButton.IsEnabled = Results.IsEnabled = PageSearch.IsEnabled = idle;
        ClearSearchButton.IsEnabled = idle && PageSearch.Text.Length > 0;
        PreviousButton.IsEnabled = idle && _page is { Skip: > 0 };
        NextButton.IsEnabled = idle && _page is { } page &&
            page.Skip + FileTransferExplorer.PageSize < page.MatchingCount;
        PreviousButton.Visibility = NextButton.Visibility = _page is { MatchingCount: > FileTransferExplorer.PageSize }
            ? Visibility.Visible : Visibility.Collapsed;
        SourceButton.Visibility = LibraryButton.Visibility = selected is null
            ? Visibility.Collapsed : Visibility.Visible;
        SourceButton.IsEnabled = idle && selected is not null;
        LibraryButton.IsEnabled = idle && selected is not null && _page is not null;
        CancelButton.Visibility = !_closed && !idle ? Visibility.Visible : Visibility.Collapsed;
    }

    private async Task LoadPage(long skip)
    {
        if (_closed || _operation is not null) return;
        using var cancellation = new CancellationTokenSource();
        _operation = cancellation;
        UpdateControls();
        Feedback.Text = "Reading recording…";
        if (!Results.HasItems) ShowEmpty("Reading recording…", "Checking file requests.");
        try
        {
            var page = await Task.Run(() => FileTransferExplorer.BrowseLifecycle(_path, skip, cancellation.Token),
                cancellation.Token);
            if (_closed) return;
            _page = page;
            Results.SelectedItem = null;
            ApplyPageSearch();
            PageLabel.Text = page.Rows.Count == 0 ? "" :
                $"{page.Skip + 1:N0}–{page.Skip + page.Rows.Count:N0} of {page.MatchingCount:N0}";
            var j = page.Journal;
            Feedback.Text = (j.Finalized && j.LostEvents == 0 && j.StorageError is null && !j.TrailingPartialRecord
                ? "" : "Incomplete recording; some requests may be missing. ") +
                (page.UnsupportedStreams is > 0 and var unsupported
                    ? $"{unsupported:N0} unsupported streams. Some transfers may be missing." : "");
        }
        catch (OperationCanceledException)
        {
            if (!_closed)
            {
                Feedback.Text = "Browsing canceled; refresh to retry.";
                if (!Results.HasItems) ShowEmpty("Browsing canceled", "Refresh to retry or change the current-page search.");
            }
        }
        catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
        {
            if (!_closed)
            {
                _page = null;
                Results.ItemsSource = null;
                VisibleCount.Text = "";
                ShowEmpty("File requests unavailable", "Refresh to retry; see the error below.");
                PageLabel.Text = "";
                Feedback.Text = ex.Message;
            }
        }
        finally
        {
            _operation = null;
            if (!_closed) UpdateControls();
        }
    }

    private void ShowEmpty(string title, string message)
    {
        EmptyTitle.Text = title;
        EmptyMessage.Text = message;
        EmptyPanel.Visibility = Visibility.Visible;
        Results.Visibility = Visibility.Collapsed;
    }

    private void PageSearchChanged(object sender, TextChangedEventArgs e) => ApplyPageSearch();
    private void ClearSearch(object sender, RoutedEventArgs e) => PageSearch.Clear();

    private void ApplyPageSearch()
    {
        if (_page is not { } page) return;
        var query = PageSearch.Text.Trim();
        var selected = (Results.SelectedItem as RequestDisplay)?.Row;
        var rows = page.Rows.Where(row => query.Length == 0 ||
            new[] { row.PathLabel, row.Operation, OutcomeText.Plain(row.Outcome) }.Any(value =>
                value.Contains(query, StringComparison.OrdinalIgnoreCase))).ToArray();
        var capture = RetainedCaptureKey.From(page);
        var copies = (_catalog?.Rows ?? []).Where(row => RetainedCaptureKey.From(row) == capture)
            .ToLookup(RetainedTransferKey.From);
        var displayed = rows.Select(row => new RequestDisplay(row, RetainedTransferKey.From(row) switch
        {
            null => "—",
            _ when _checkingCopies => "Checking…",
            { } key when copies[key].Any(copy => copy.Complete) => "Saved locally",
            { } key when copies.Contains(key) => "Partial copy",
            _ when _catalog is null || _catalog.Limited => "Unknown",
            _ => "Not saved"
        })).ToArray();
        Results.ItemsSource = displayed;
        if (selected is not null)
        {
            Results.SelectedItem = displayed.FirstOrDefault(item => item.Row == selected);
            if (Results.IsVisible && Results.SelectedItem is not null) Results.ScrollIntoView(Results.SelectedItem);
        }
        var copyCount = copies.Sum(group => group.Count());
        SavedSummary.Text = _checkingCopies ? "Checking for saved copies…" : _catalog is null ? "Local copies unavailable" :
            $"{copyCount:N0} saved {(copyCount == 1 ? "copy" : "copies")} in this recording" +
            (_catalog.Limited ? " · Scan incomplete" : "") + (_catalog.InvalidArtifacts > 0 ? " · Invalid artifacts excluded" : "");
        VisibleCount.Text = query.Length == 0 ? "" : $"{rows.Length:N0} of {page.Rows.Count:N0} on this page";
        if (rows.Length > 0)
        {
            EmptyPanel.Visibility = Visibility.Collapsed;
            Results.Visibility = Visibility.Visible;
        }
        else if (page.MatchingCount == 0)
            ShowEmpty("No decoded file requests", "Open Raw events to see all recorded traffic, including transfers that could not be read.");
        else if (page.Rows.Count == 0)
            ShowEmpty("No requests on this page", "Refresh or navigate to another page.");
        else
            ShowEmpty("No matches on this page", "Clear the search or go to another page.");
        UpdateControls();
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        UpdateControls();
        if (Results.SelectedItem is not RequestDisplay { Row: var row }) { Detail.Clear(); return; }
        Detail.Text = $"Connection: {row.Connection}\nRequest event: {row.RequestSequence}\n" +
            $"Request offset: {row.RequestOffset?.ToString() ?? "not applicable"}\n" +
            $"Source events: {row.RequestSequence}–{row.LastSequence}\nMarker: {row.Marker}\n" +
            $"Request preview (bounded): {row.RequestPreview}\n" +
            $"Observed {(_page?.Mode == "simulator" ? "initial " : "")}status: {row.Status?.ToString() ?? "unknown"}; {OutcomeText.Plain(row.Outcome)}\n" +
            (row.Command == "rename"
                ? $"Rename requested: {row.PathLabel}. Saved copies retain their recorded paths."
                : row.Command == "delete"
                ? "Deletion requested. Saved copies remain available in Saved files."
                : $"Observed payload bytes: {row.PayloadBytes?.ToString("N0") ?? "unknown"}") +
            "\nReplies show what happened during the recording, not the console's current state.";
    }

    private void OpenSource(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || Results.SelectedItem is not RequestDisplay { Row: var row }) return;
        SourceRequested?.Invoke(new ProxyEventFilter(Connection: row.Connection.ToString(),
            FirstSequence: row.RequestSequence, LastSequence: row.LastSequence));
    }
}
