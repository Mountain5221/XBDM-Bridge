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

// Archive reader: evidence views, activity, command knowledge and source navigation.
public partial class RecordingsView
{
    private void AnalyzeProxy(object sender, RoutedEventArgs e)
    {
        if (_openedPath is { } path && _session is { } session &&
            session.Entries.Any(entry => entry.Kind == "proxy-session"))
            ShowJournal(path);
    }

    private async void OpenActivity(object sender, RoutedEventArgs e)
    {
        if (_archiveSourcePosition?.FromActivity == true)
        {
            await ReturnFromArchiveSourceAsync();
            return;
        }
        if (_session is not { } archive || _busy || _activityView is not null) return;
        ClearArchiveSourcePosition();
        _activityView = new ActivityView(archive);
        _activityView.SourceRequested += interval => ShowArchiveSource(interval.FirstSequence);
        ArchiveActivityHost.Content = _activityView;
        ShowArchiveActivity();
    }

    private void ShowArchiveActivity()
    {
        ArchiveOverviewPanel.Visibility = ArchiveEvidencePanel.Visibility = Visibility.Collapsed;
        ArchiveActivityHost.Visibility = Visibility.Visible;
        SelectArchiveNavigation(ArchiveActivityButton);
        Feedback.Text = "Inspect an investigation, or choose another research view above.";
    }

    private void ShowArchiveSource(long sequence)
    {
        if (_archiveSourcePosition is not null || _session is not { } session || _timeline is not { } timeline ||
            sequence < 0 || sequence >= session.Entries.Count) return;
        var fromActivity = ArchiveActivityHost.Visibility == Visibility.Visible;
        _archiveSourcePosition = new(fromActivity, _showTransactions, ArchiveSearch.Text, ArchiveConnection.Text,
            _appliedSearch, _appliedConnection, _pageStart, (EventList.SelectedItem as ArchivedEvent)?.Key);
        ReturnToArchiveSourceButton.Content = fromActivity ? "← Back to activity" : "← Back to transactions";
        ReturnToArchiveSourceButton.Visibility = Visibility.Visible;
        SetArchiveFilterInputs(false, "", "");
        _appliedSearch = _appliedConnection = "";
        ShowEvidence(keepActivity: fromActivity);
        _results = timeline.Find(false, "", "", _notes);
        _pageStart = (int)sequence / PageSize * PageSize;
        ShowPage(EventNoteKey.From(session.Entries[(int)sequence]));
        Feedback.Text = $"Opened source event #{sequence}.";
        ReturnToArchiveSourceButton.Focus();
    }

    private async void ReturnFromArchiveSource(object sender, RoutedEventArgs e) => await ReturnFromArchiveSourceAsync();

    private async Task ReturnFromArchiveSourceAsync()
    {
        if (_busy || _archiveSourcePosition is not { } prior || _timeline is not { } timeline) return;
        await RunOperation(async token =>
        {
            var matches = await Task.Run(() => timeline.Find(prior.Transactions, prior.AppliedSearch,
                prior.AppliedConnection, _notes, token), token);
            if (_closed) return;
            ClearArchiveSourcePosition();
            SetArchiveFilterInputs(prior.Transactions, prior.Search, prior.Connection);
            _appliedSearch = prior.AppliedSearch;
            _appliedConnection = prior.AppliedConnection;
            _results = matches;
            _pageStart = prior.PageStart;
            ShowPage(prior.Selection);
            if (prior.FromActivity) ShowArchiveActivity();
            else
            {
                ShowEvidence();
                Feedback.Text = "";
            }
        });
        if (_closed || _archiveSourcePosition is not null) return;
        if (prior.FromActivity && _activityView?.FindName("SourceButton") is Button source)
            source.Focus();
        else ShowRequestButton.Focus();
    }

    private void ClearArchiveSourcePosition()
    {
        _archiveSourcePosition = null;
        ReturnToArchiveSourceButton.Visibility = Visibility.Collapsed;
    }

    private void SetArchiveFilterInputs(bool transactions, string search, string connection)
    {
        ArchiveSearch.Text = search;
        ArchiveConnection.Text = connection;
        _settingFilters = true;
        TransactionToggle.IsChecked = transactions;
        _settingFilters = false;
        SetView(transactions);
    }

    private void ShowJournal(string path, bool startInActivity = false)
    {
        StopDetail();
        _journalView = new JournalWindow(path, startInActivity);
        _journalView.CommandKnowledgeRequested += ShowCommandKnowledge;
        _journalView.FirstEventDescribed += first => OpenedTimestamp.Text = $"First event {first}";
        _journalView.RetainedLibraryRequested += link => RetainedLibraryRequested?.Invoke(link);
        _journalView.RetainedCatalogRequested += () => RetainedCatalogRequested?.Invoke();
        ShowDetail(_journalView);
    }

    private void OpenArchiveKnowledge(object sender, RoutedEventArgs e)
    {
        if (EventList.SelectedItem is ArchivedEvent { Transaction: { } row })
            ShowCommandKnowledge(row.Sequence, CommandReference.Find(row.Command));
    }

    private void ShowCommandKnowledge(long sequence, CommandExplanation? explanation)
    {
        _knowledgeOrigin = Keyboard.FocusedElement as UIElement;
        InspectorKnowledge.ShowTransaction(sequence, explanation);
        KnowledgePane.Visibility = Visibility.Visible;
        InspectorKnowledge.FocusSearch();
    }

    private void CloseCommandKnowledge(object sender, RoutedEventArgs e)
    {
        var origin = _knowledgeOrigin;
        HideCommandKnowledge();
        if (origin is { IsVisible: true, IsEnabled: true }) origin.Focus();
        else ReturnButton.Focus();
    }

    private void HideCommandKnowledge()
    {
        if (KnowledgePane.Visibility == Visibility.Collapsed) return;
        KnowledgePane.Visibility = Visibility.Collapsed;
        InspectorKnowledge.ShowCatalog();
        _knowledgeOrigin = null;
    }

    private void ShowDetail(UserControl view)
    {
        ShowReader();
        ArchivePanel.Visibility = Visibility.Collapsed;
        JournalHost.Visibility = Visibility.Visible;
        BackToArchiveButton.Visibility = _session is null ? Visibility.Collapsed : Visibility.Visible;
        ExportButton.Visibility = Visibility.Collapsed;
        JournalHost.Content = view;
        Feedback.Text = "";
    }

    private void ShowReader()
    {
        CatalogPanel.Visibility = Visibility.Collapsed;
        ReaderPanel.Visibility = Visibility.Visible;
    }

    private void ShowArchiveOverview(object sender, RoutedEventArgs e)
    {
        if (!_busy && ArchiveOverviewPanel.Visibility != Visibility.Visible) ShowArchiveOverview();
    }

    private void ShowArchiveOverview()
    {
        ClearArchiveSourcePosition();
        StopArchiveActivity();
        ArchiveActivityButton.IsEnabled = true;
        ArchiveOverviewPanel.Visibility = Visibility.Visible;
        ArchiveEvidencePanel.Visibility = Visibility.Collapsed;
        SelectArchiveNavigation(ArchiveOverviewButton);
    }

    private void ShowEvidence(bool keepActivity = false)
    {
        if (keepActivity) ArchiveActivityHost.Visibility = Visibility.Collapsed;
        else StopArchiveActivity();
        ArchiveActivityButton.IsEnabled = true;
        ArchiveOverviewPanel.Visibility = Visibility.Collapsed;
        ArchiveEvidencePanel.Visibility = Visibility.Visible;
        SelectArchiveNavigation(_showTransactions ? ArchiveTransactionsButton : ArchiveRawButton);
    }

    private void SelectArchiveNavigation(Button selected)
    {
        foreach (var button in new[] { ArchiveOverviewButton, ArchiveActivityButton, ArchiveRawButton, ArchiveTransactionsButton })
        {
            NavigationState.SetIsSelected(button, ReferenceEquals(button, selected));
            button.IsEnabled = true; // The existing Controls host still disables all actions during work.
        }
    }

    private async void ShowArchiveRaw(object sender, RoutedEventArgs e) => await ShowArchiveEvidenceAsync(false);
    private async void ShowArchiveTransactions(object sender, RoutedEventArgs e) => await ShowArchiveEvidenceAsync(true);

    private async Task ShowArchiveEvidenceAsync(bool transactions)
    {
        if (_session is null || _busy) return;
        if (_archiveSourcePosition is { FromActivity: false } prior && prior.Transactions == transactions)
        {
            await ReturnFromArchiveSourceAsync();
            return;
        }
        if (ArchiveEvidencePanel.Visibility == Visibility.Visible && _showTransactions == transactions) return;
        ClearArchiveSourcePosition();
        _settingFilters = true;
        TransactionToggle.IsChecked = transactions;
        _settingFilters = false;
        await ApplyFiltersAsync();
        if (!_closed) ShowEvidence();
    }

    private void EventSelected(object sender, SelectionChangedEventArgs e) => UpdateSelection();

    private void UpdateSelection()
    {
        var selected = EventList.SelectedItem as ArchivedEvent;
        EventDetail.Text = selected?.Transaction?.FormatDetail(_session?.LostEvents ?? 0) ??
            selected?.Traffic.FormatDetail() ?? (_showTransactions
                ? "Select a transaction to inspect its request and response."
                : "Select an event to inspect its detail.");
        ShowRequestButton.IsEnabled = ArchiveKnowledgeButton.IsEnabled = selected?.Transaction is not null;
        NoteLabel.Content = _showTransactions ? "Local request event _note" : "Local event _note";
        // Use the actual selection capability, not inherited WPF IsEnabled while Controls is busy.
        var canNote = selected is not null && _notes is not null;
        ArchiveNotesTab.IsEnabled = NotePanel.IsEnabled = canNote;
        if (!canNote) ArchiveDetailsTab.IsSelected = true;
        _settingNote = true;
        NoteDraft.Text = selected is null ? "" : _drafts.GetValueOrDefault(selected.Key) ?? selected.Note ?? "";
        _settingNote = false;
        var hasDraft = selected is not null && _drafts.ContainsKey(selected.Key);
        SaveNoteButton.IsEnabled = hasDraft;
        ArchiveNotesTab.Header = hasDraft ? "Local notes (draft)" : "Local notes";
    }
}
