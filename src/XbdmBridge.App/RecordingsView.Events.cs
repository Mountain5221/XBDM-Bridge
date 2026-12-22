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

// Event table: notes, paging, filters and session summary.
public partial class RecordingsView
{
    private void NoteEdited(object sender, TextChangedEventArgs e)
    {
        if (_settingNote || EventList.SelectedItem is not ArchivedEvent selected || _notes is null) return;
        var text = NoteDraft.Text;
        if ((string.IsNullOrWhiteSpace(text) ? null : text) == selected.Note)
            _drafts.Remove(selected.Key);
        else
            _drafts[selected.Key] = text;
        var hasDraft = _drafts.ContainsKey(selected.Key);
        SaveNoteButton.IsEnabled = hasDraft;
        ArchiveNotesTab.Header = hasDraft ? "Local notes (draft)" : "Local notes";
    }

    private async void SaveNote(object sender, RoutedEventArgs e)
    {
        if (_session is not { } session || _timeline is not { } timeline || _notes is null ||
            EventList.SelectedItem is not ArchivedEvent selected ||
            !_drafts.TryGetValue(selected.Key, out var draft)) return;
        await RunOperation(async token =>
        {
            var (saved, results) = await Task.Run(() =>
            {
                var notes = _annotationStore.SaveNote(session, selected.Key.Sequence, selected.Note, draft, token);
                return (notes, timeline.Find(_showTransactions, _appliedSearch, _appliedConnection, notes, token));
            }, token);
            if (_closed) return;
            _notes = saved;
            _results = results;
            _drafts.Remove(selected.Key);
            UpdateSessionSummary();
            ShowPage(selected.Key);
            Feedback.Text = saved.ContainsKey(selected.Key) ? "Local note saved." : "Local note cleared.";
        });
    }

    internal bool ConfirmDiscardDrafts() => _drafts.Count == 0 ||
        MessageBox.Show(Window.GetWindow(this), "Discard unsaved event notes?", "Unsaved notes", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private static bool IsPractice(ResearchSession session) =>
        session.Entries.Count > 0 && session.Entries[0].Detail == PracticeCapture.Provenance;

    private void UpdateSessionSummary()
    {
        if (_session is not { } session) return;
        var notes = _notes?.Keys.Count(key => key.Sequence < session.Entries.Count &&
            key == EventNoteKey.From(session.Entries[(int)key.Sequence]));
        var proxy = session.Entries.Any(e => e.Kind == "proxy-session");
        var first = session.Entries.Count == 0 ? "unknown" : session.Entries[0].At.ToString("u");
        var source = IsPractice(session) ? "Practice recording" :
            proxy ? "XBDM proxy" :
            session.Entries.Any(entry => entry.Kind == "simulator-session") ? "Older simulator recording" : "Archive source unknown";
        OpenedTimestamp.Text = $"First event {first}";
        ArchiveModeLabel.Text = $"{source} · Portable archive · finalization unknown · {session.LostEvents:N0} capture gaps";
        ArchiveModeLabel.SetResourceReference(TextBlock.ForegroundProperty, session.LostEvents > 0 ? "EvidenceWarning" : "Muted");
        ArchiveRawButton.Content = session.LostEvents > 0 ? "View raw events" : "Raw events";
        ArchiveRawButton.SetResourceReference(StyleProperty, session.LostEvents > 0 ? "RecoveryNavigationButton" : "ResearchNavigationButton");
        ArchiveFacts.ItemsSource = new[]
        {
            EvidenceFact.Count("Recorded events", session.Entries.Count),
            EvidenceFact.Count("Local notes", notes),
            EvidenceFact.Count("Reported capture gaps", session.LostEvents),
            new EvidenceFact("Finalization", "Unknown")
        };
        SessionSummary.Text = "Recordings open read-only. File requests are available for proxy recordings, not portable archives.";
    }

    private void PreviousPage(object sender, RoutedEventArgs e)
    {
        if (_pageStart == 0) return;
        _pageStart -= PageSize;
        ShowPage();
    }

    private void NextPage(object sender, RoutedEventArgs e)
    {
        if (_pageStart + PageSize >= _results.Count) return;
        _pageStart += PageSize;
        ShowPage();
    }

    private void ShowPage(EventNoteKey? select = null)
    {
        if (_session is null) return;
        var count = _results.Count;
        _pageStart = count == 0 ? 0 : Math.Min(_pageStart, (count - 1) / PageSize * PageSize);
        var end = Math.Min(_pageStart + PageSize, count);
        var rows = new ArchivedEvent[end - _pageStart];
        for (var index = 0; index < rows.Length; index++)
        {
            var item = _results[_pageStart + index];
            var key = item.NoteKey;
            rows[index] = new ArchivedEvent(key, new TrafficRow(item.Event),
                item.Transaction is { } transaction ? new TransactionRow(transaction) : null,
                _notes?.GetValueOrDefault(key));
        }
        EventList.ItemsSource = rows;
        if (rows.Length != 0)
        {
            EventList.SelectedItem = Array.Find(rows, row => row.Key == select);
            EventList.ScrollIntoView(EventList.SelectedItem ?? rows[0]);
        }
        PreviousButton.IsEnabled = _pageStart != 0;
        NextButton.IsEnabled = end < count;
        var label = _showTransactions ? "Transactions" : "Events";
        RangeText.Text = count == 0 ? $"No matching {label.ToLowerInvariant()}" : $"{label} {_pageStart + 1:N0}–{end:N0} of {count:N0}";
        if (EventList.SelectedItem is null) UpdateSelection();
    }

    private async void ApplyFilters(object sender, RoutedEventArgs e) => await ApplyFiltersAsync();

    private async void FilterKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        await ApplyFiltersAsync();
    }

    private async void ViewChanged(object sender, RoutedEventArgs e)
    {
        if (!_settingFilters) await ApplyFiltersAsync();
    }

    private async void ClearFilters(object sender, RoutedEventArgs e)
    {
        ArchiveSearch.Clear();
        ArchiveConnection.Clear();
        await ApplyFiltersAsync();
    }

    private Task ApplyFiltersAsync()
    {
        if (_timeline is not { } timeline) return Task.CompletedTask;
        var transactions = TransactionToggle.IsChecked == true;
        var search = ArchiveSearch.Text;
        var connection = ArchiveConnection.Text;
        return RunOperation(async token =>
        {
            var matches = await Task.Run(() => timeline.Find(transactions, search, connection, _notes, token), token);
            if (_closed) return;
            _appliedSearch = search;
            _appliedConnection = connection;
            _results = matches;
            _pageStart = 0;
            SetView(transactions);
            ShowPage();
        });
    }

    private void ShowRequestEvent(object sender, RoutedEventArgs e)
    {
        if (EventList.SelectedItem is ArchivedEvent { Transaction: not null } row)
            ShowArchiveSource(row.Key.Sequence);
    }

    private void SetView(bool transactions)
    {
        _showTransactions = transactions;
        var rawVisibility = transactions ? Visibility.Collapsed : Visibility.Visible;
        var transactionVisibility = transactions ? Visibility.Visible : Visibility.Collapsed;
        ElapsedColumn.Visibility = EventColumn.Visibility = SummaryColumn.Visibility = rawVisibility;
        CommandColumn.Visibility = ResponseColumn.Visibility = OutcomeColumn.Visibility = DurationColumn.Visibility = transactionVisibility;
        ShowRequestButton.Visibility = ArchiveKnowledgeButton.Visibility = transactionVisibility;
    }
}
