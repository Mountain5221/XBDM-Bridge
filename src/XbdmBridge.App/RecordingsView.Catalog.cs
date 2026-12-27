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

// Recording catalog: listing, filtering, selection and opening from the catalog.
public partial class RecordingsView
{
    private async void OpenSelected(object sender, RoutedEventArgs e)
    {
        if (FileList.SelectedItem is CaptureCatalogEntry file) await OpenRecordingAsync(file.FullPath);
    }

    private async void FileDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left && e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(FileList, source) is DataGridRow item &&
            item.DataContext is CaptureCatalogEntry file)
            await OpenRecordingAsync(file.FullPath);
    }

    private async void FileKeyDown(object sender, KeyEventArgs e)
    {
        if (FileList.SelectedItem is not CaptureCatalogEntry file) return;
        if (e.Key == Key.Delete)
        {
            e.Handled = true;
            DeleteSelected(sender, e);
            return;
        }
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await OpenRecordingAsync(file.FullPath);
    }

    private async void DeleteSelected(object sender, RoutedEventArgs e)
    {
        if (_closed || _busy || FileList.SelectedItem is not CaptureCatalogEntry file) return;
        var paths = AppResearchPaths.Discover();
        if (RecordingDeletion.Refusal(paths, file.FullPath) is { } reason)
        {
            Feedback.Text = reason;
            return;
        }
        if (!ConfirmationDialog.Ask(Window.GetWindow(this), "Delete recording", "Move this recording to the Recycle Bin?",
            $"{file.Name}\n\nIt leaves the Recordings list, and you can restore it from the Recycle Bin. Notes and saved file copies from this recording are kept.",
            "Delete")) return;
        var neighbor = NeighborOf(file);
        await RunOperation(async token =>
        {
            bool moved = await Task.Run(() => RecordingDeletion.MoveToRecycleBin(paths, file.FullPath), token);
            Feedback.Text = moved ? $"Moved {file.Name} to the Recycle Bin." : "The recording was not deleted.";
            await RefreshLibraryAsync(token, neighbor?.FullPath);
        });
    }

    // Keep the place in the list after a deletion by selecting the next row, or the previous one at the end.
    private CaptureCatalogEntry? NeighborOf(CaptureCatalogEntry file)
    {
        var rows = FileList.Items.OfType<CaptureCatalogEntry>().ToList();
        var index = rows.IndexOf(file);
        return index < 0 ? null : index + 1 < rows.Count ? rows[index + 1] : index > 0 ? rows[index - 1] : null;
    }

    private void CatalogRightClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source &&
            ItemsControl.ContainerFromElement(FileList, source) is DataGridRow row)
            FileList.SelectedItem = row.Item;
    }

    private void CatalogContextOpening(object sender, ContextMenuEventArgs e)
    {
        if (FileList.SelectedItem is not CaptureCatalogEntry || _busy || _closed)
            e.Handled = true;
    }

    private void ToggleCatalogDetails(object sender, RoutedEventArgs e)
    {
        if (CatalogDetailsPanel.Visibility == Visibility.Visible)
        {
            _detailsWidth = CatalogDetailsColumn.Width;
            CatalogDetailsPanel.Visibility = CatalogSplitter.Visibility = Visibility.Collapsed;
            CatalogDetailsColumn.MinWidth = 0;
            CatalogDetailsColumn.Width = CatalogSplitterColumn.Width = new GridLength(0);
            CatalogDetailsToggle.Content = "Show details";
        }
        else
        {
            CatalogSplitterColumn.Width = new GridLength(8);
            CatalogDetailsColumn.MinWidth = 220;
            CatalogDetailsColumn.Width = _detailsWidth;
            CatalogDetailsPanel.Visibility = CatalogSplitter.Visibility = Visibility.Visible;
            CatalogDetailsToggle.Content = "Hide details";
        }
    }

    private async void RefreshCatalog(object sender, RoutedEventArgs e) => await RunOperation(RefreshLibraryAsync);

    private async void BrowseCapture(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Filter = "Captures (*.json;*.jsonl)|*.json;*.jsonl",
            InitialDirectory = AppResearchPaths.Discover().Captures,
            FileName = _externalRecordingPath ?? "",
            Title = "Open recording (browse or enter a full path)",
            CheckFileExists = true
        };
        if (dialog.ShowDialog(Window.GetWindow(this)) == true) await OpenRecordingAsync(dialog.FileName);
    }

    private const string CatalogDetailsHint = "Select a recording to see its source, time and file details.";
    private const string CatalogProvenanceNote =
        "Source and time are read from the filename.";

    private async void FileSelected(object sender, SelectionChangedEventArgs e)
    {
        if (_closed || OpenSelectedButton is null || DeleteSelectedButton is null || CatalogFacts is null || CatalogSelectionTitle is null) return;
        _metadataCancellation?.Cancel();
        _metadataCancellation = null;
        var file = FileList.SelectedItem as CaptureCatalogEntry;
        OpenSelectedButton.IsEnabled = DeleteSelectedButton.IsEnabled = file is not null;
        CatalogSelectionTitle.Text = file?.DisplayName ?? "No recording selected";
        if (file is null)
        {
            CatalogFacts.ItemsSource = null;
            CatalogDetailsNote.Text = CatalogDetailsHint;
            return;
        }

        var facts = new List<CatalogFact>
        {
            new("Source", file.SourceHint),
            new("Format", file.FormatLabel),
            new(file.FilenameStartUtc is null ? "Modified (UTC)" : "Started (UTC, from filename)", $"{file.ListedUtc:yyyy-MM-dd HH:mm:ss}"),
            new("Size", "Reading…"),
            new("Filename", file.Name),
            new("Folder", Path.GetDirectoryName(file.FullPath) ?? "")
        };
        CatalogFacts.ItemsSource = facts;
        CatalogDetailsNote.Text = CatalogProvenanceNote;
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        _metadataCancellation = cancellation;
        try
        {
            // Debounce rapid selection changes. Read only filesystem metadata, never the recording contents.
            await Task.Delay(150, cancellation.Token);
            var metadata = await Task.Run(() =>
            {
                cancellation.Token.ThrowIfCancellationRequested();
                var info = new FileInfo(file.FullPath);
                return (Bytes: info.Length, Modified: info.LastWriteTimeUtc);
            }, cancellation.Token);
            if (_closed || cancellation.IsCancellationRequested || !ReferenceEquals(_metadataCancellation, cancellation)) return;
            facts[3] = new("Size", ByteSize.Format(metadata.Bytes, exact: true));
            if (file.FilenameStartUtc is not null || metadata.Modified != file.ModifiedUtc)
                facts.Insert(4, new("Last modified (UTC)", $"{metadata.Modified:yyyy-MM-dd HH:mm:ss}"));
            CatalogFacts.ItemsSource = facts.ToArray();
            if (metadata.Modified != file.ModifiedUtc)
                CatalogDetailsNote.Text = "The file changed since the list was loaded; refresh the list. " + CatalogProvenanceNote;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (!_closed && !cancellation.IsCancellationRequested && ReferenceEquals(_metadataCancellation, cancellation))
            {
                facts[3] = new("Size", "Unavailable: " + ex.Message);
                CatalogFacts.ItemsSource = facts.ToArray();
            }
        }
        finally
        {
            if (ReferenceEquals(_metadataCancellation, cancellation)) _metadataCancellation = null;
            cancellation.Dispose();
        }
    }

    private sealed record CatalogFact(string Label, string Value);

    // Fixed order and plain explanations for each filename-based source hint.
    private static readonly (string Hint, string Explanation)[] CatalogSources =
    [
        ("Proxy recording", "Recorded in Capture."),
        ("Other recording", "A .jsonl recording without a standard proxy filename, such as a renamed file or an older simulator recording."),
        ("Scripted practice", "Offline practice recordings saved from Help."),
        ("Portable archive", "Portable JSON archives saved or exported from a recording.")
    ];

    /// <summary>Lists only sources present in the catalog, with counts, keeping the current choice when it still exists.</summary>
    private void UpdateCatalogSources()
    {
        var current = (CatalogSource.SelectedItem as ComboBoxItem)?.Tag as string;
        var counts = _catalogRows.GroupBy(file => file.SourceHint).ToDictionary(group => group.Key, group => group.Count());
        var items = new List<ComboBoxItem> { new() { Content = "All sources", ToolTip = "Show every discovered recording." } };
        foreach (var (hint, explanation) in CatalogSources.Concat(counts.Keys
            .Where(hint => CatalogSources.All(known => known.Hint != hint)).Order().Select(hint => (hint, ""))))
        {
            if (!counts.TryGetValue(hint, out var count)) continue;
            items.Add(new ComboBoxItem
            {
                Content = $"{hint} ({count:N0})",
                Tag = hint,
                ToolTip = explanation.Length == 0 ? null : explanation
            });
        }
        _settingCatalogFilters = true;
        try
        {
            CatalogSource.ItemsSource = items;
            CatalogSource.SelectedItem = items.FirstOrDefault(item => item.Tag as string == current) ?? items[0];
        }
        finally { _settingCatalogFilters = false; }
    }

    private Task RefreshLibraryAsync(CancellationToken token) => RefreshLibraryAsync(token, null);

    private async Task RefreshLibraryAsync(CancellationToken token, string? select)
    {
        select ??= (FileList.SelectedItem as CaptureCatalogEntry)?.FullPath ?? _displayedPath;
        _catalogRefreshError = null;
        CatalogStatus.Text = "Loading recordings…";
        CatalogEmptyMessage.Text = "Loading recordings…";
        try
        {
            var (catalog, notice) = await Task.Run(() =>
                (CaptureCatalog.Discover(AppResearchPaths.Discover(), token), AppResearchPaths.EarlierCheckoutNotice()), token);
            if (_closed) return;
            EarlierStorageNotice.Text = notice ?? "";
            _catalogRows.Clear();
            _catalogRows.AddRange(catalog.Entries);
            _catalogLoaded = true;
            _catalogTruncated = catalog.Truncated;
            UpdateCatalogSources();
            LibraryLocation.Text = "Storage: " + AppResearchPaths.Discover().Root +
                (catalog.Truncated ? " (recording list limited; use Open file)" : "");
            FilterCatalog(select);
            if (select is not null && !_catalogRows.Any(file => file.FullPath.Equals(select, StringComparison.OrdinalIgnoreCase)))
                _externalRecordingPath = select;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            if (!_closed)
            {
                _catalogRefreshError = "Could not refresh recordings. " + ex.Message;
                UpdateCatalogStatus();
            }
            throw;
        }
    }

    private void CatalogSearchChanged(object sender, TextChangedEventArgs e)
    {
        if (!_settingCatalogFilters && _catalogView is not null)
            FilterCatalog((FileList.SelectedItem as CaptureCatalogEntry)?.FullPath);
    }

    private void CatalogSourceChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_settingCatalogFilters && _catalogView is not null)
            FilterCatalog((FileList.SelectedItem as CaptureCatalogEntry)?.FullPath);
    }

    private void ClearCatalogFilters(object sender, RoutedEventArgs e)
    {
        var select = (FileList.SelectedItem as CaptureCatalogEntry)?.FullPath;
        _settingCatalogFilters = true;
        try
        {
            CatalogSearch.Clear();
            CatalogSource.SelectedIndex = 0;
        }
        finally { _settingCatalogFilters = false; }
        FilterCatalog(select);
    }

    private void FilterCatalog(string? select)
    {
        if (_catalogView is null) return;
        _catalogTerms = CatalogSearch.Text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        _catalogSource = (CatalogSource.SelectedItem as ComboBoxItem)?.Tag as string;
        // A single view persists so WPF's sort descriptions and header state survive filtering and refresh.
        _catalogView.Refresh();
        var selected = _catalogRows.FirstOrDefault(file => file.FullPath.Equals(select, StringComparison.OrdinalIgnoreCase));
        if (selected is not null && _catalogView.Contains(selected))
        {
            FileList.SelectedItem = selected;
            FileList.ScrollIntoView(selected);
        }
        else FileList.SelectedItem = null;
        UpdateCatalogStatus();
    }

    private void UpdateCatalogStatus()
    {
        var count = FileList.Items.Count;
        CatalogStatus.Text = _catalogRefreshError ??
            $"{count:N0} of {_catalogRows.Count:N0} discovered recordings" + (_catalogTruncated ? " · Discovery limit reached; use Open file for other files." : "");
        CatalogEmptyMessage.Text = _catalogRefreshError is not null ? "The recording list is unavailable. Refresh or use Open file…" :
            !_catalogLoaded ? "Recordings have not been loaded yet." :
            _catalogTerms.Length != 0 || _catalogSource is not null ? "No recordings match your filters. Clear filters to see the discovered recordings." :
            "No local recordings. Start a capture, open a recording, or try offline practice in Help.";
    }
}
