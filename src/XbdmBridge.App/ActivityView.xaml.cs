using System.IO;
using System.Windows;
using System.Windows.Controls;
using XbdmBridge.Server;
using XbdmBridge.Core;

namespace XbdmBridge.App;

public partial class ActivityView : UserControl
{
    private CancellationTokenSource? _operation;
    private GuidedActivityReport? _report;
    private bool _closed, _started;
    internal event Action<ActivityInterval>? SourceRequested;

    public ActivityView(string path, bool selectLatest = false) : this(token => GuidedActivity.Read(path, token), selectLatest) { }

    public ActivityView(ResearchSession archive) : this(token => GuidedActivity.FromArchive(archive, token), false) { }

    private ActivityView(Func<CancellationToken, GuidedActivityReport> read, bool selectLatest)
    {
        InitializeComponent();
        Loaded += async (_, _) =>
        {
            if (_started || _closed) return;
            _started = true;
            using var cancel = new CancellationTokenSource();
            _operation = cancel;
            CancelButton.IsEnabled = true;
            Feedback.Text = "Reading recording…";
            try
            {
                var report = await Task.Run(() => read(cancel.Token), cancel.Token);
                if (_closed) return;
                _report = report;
                Scopes.ItemsSource = new[] { report.Whole }.Concat(report.Investigations).ToArray();
                Scopes.SelectedIndex = selectLatest ? report.Investigations.Count : 0;
                Scopes.ScrollIntoView(Scopes.SelectedItem);
                if (report.Investigations.Count == 0) HideScopeList();
                var investigationSummary = report.Truncated
                    ? $"Showing the first {GuidedActivity.MaxInvestigations - 1} investigations and the latest. Intermediate entries omitted."
                    : report.Investigations.Count == 0 ? "No named investigations; showing the whole recording."
                    : $"{report.Investigations.Count:N0} named investigation{(report.Investigations.Count == 1 ? "" : "s")}";
                Feedback.Text = investigationSummary +
                    (report.ProxyAnalysisNotice is { } notice ? "\n" + notice : "") +
                    (report.SimulatorAnalysisNotice is { } simulatorNotice ? "\n" + simulatorNotice : "");
            }
            catch (OperationCanceledException) { if (!_closed) Feedback.Text = "Canceled. Reopen Activity to retry."; }
            catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
            { if (!_closed) Feedback.Text = "Could not summarize recording: " + ex.Message; }
            finally { _operation = null; if (!_closed) CancelButton.IsEnabled = false; }
        };
    }

    internal void StopWork() { _closed = true; _operation?.Cancel(); }

    // With only the whole recording to choose, the scope list would take space without offering a choice.
    private void HideScopeList()
    {
        Scopes.Visibility = ScopeSplitter.Visibility = Visibility.Collapsed;
        ScopeColumn.MinWidth = 0;
        ScopeColumn.Width = new GridLength(0);
        ScopeSplitterColumn.Width = new GridLength(0);
    }
    private void Cancel(object sender, RoutedEventArgs e) => _operation?.Cancel();

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        var interval = Scopes.SelectedItem as ActivityInterval;
        SourceButton.IsEnabled = interval is not null && _report is { } current &&
            (interval.Events > 0 || !ReferenceEquals(interval, current.Whole));
        Detail.Text = "";
        ReportContent.Visibility = Visibility.Collapsed;
        if (interval is null || _report is not { } report) return;
        ScopeTitle.Text = interval.Name;
        ScopeRange.Text = $"Source events #{interval.FirstSequence}–{interval.LastSequence}";
        var counts = new List<EvidenceFact>
        {
            EvidenceFact.Count("Recorded events", interval.Events),
            EvidenceFact.Count("Raw chunks", interval.RawChunks),
            EvidenceFact.Count("Raw bytes", interval.RawBytes),
            EvidenceFact.Count("Recording gaps", report.RecordedGaps)
        };
        if (!report.IsProxy)
        {
            counts.Add(EvidenceFact.Count("Recorded requests", interval.RequestEvents));
            counts.Add(EvidenceFact.Count("Send outcomes", interval.SentEvents));
            counts.Add(EvidenceFact.Count("Other events", interval.OtherTerminalEvents));
        }
        EvidenceCounts.ItemsSource = counts;
        var warnings = new List<string>();
        if (!interval.Finished) warnings.Add("No finish marker was recorded, so this investigation is unfinished.");
        if (report.StorageFault) warnings.Add("The recording had a storage error.");
        if (report.TrailingPartial) warnings.Add("The last record was incomplete and is left out.");
        if (report.RecordedGaps is > 0) warnings.Add("The recording has gaps; this investigation may be incomplete.");
        if (report.RecordedGaps is null) warnings.Add("The number of recording gaps is unknown.");
        ScopeWarning.Text = string.Join(" ", warnings);
        ScopeWarning.Visibility = warnings.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        IReadOnlyList<ActivityCommand> commands = interval.Commands;
        if (report.IsProxy && interval.Decoded is { } decoded)
        {
            OutcomeCounts.ItemsSource = new[]
            {
                EvidenceFact.Count("Requests", decoded.Requests), EvidenceFact.Count("Successful replies", decoded.Framed),
                EvidenceFact.Count("Error replies", decoded.Errors), EvidenceFact.Count("Unresolved", decoded.Unresolved),
                EvidenceFact.Count("Spans investigations", decoded.CrossBoundary)
            };
            commands = decoded.Commands;
            OutcomeLimit.Text = "";
        }
        else if (!report.IsProxy && interval.SimulatorOutcomes is { } outcomes)
        {
            OutcomeCounts.ItemsSource = new[]
            {
                EvidenceFact.Count("Sent replies", outcomes.Sent), EvidenceFact.Count("Error replies", outcomes.SentWithErrorStatus),
                EvidenceFact.Count("Failed", outcomes.Failed), EvidenceFact.Count("Timed out", outcomes.TimedOut),
                EvidenceFact.Count("Canceled", outcomes.Canceled), EvidenceFact.Count("Disconnected", outcomes.Disconnected),
                EvidenceFact.Count("Unmatched", outcomes.Unmatched), EvidenceFact.Count("No reply recorded", outcomes.WithoutCorrelatedTerminal),
                EvidenceFact.Count("Reply after this step", outcomes.AcrossBoundary)
            };
            OutcomeLimit.Text = "Some outcomes may be unknown if the recording has gaps.";
        }
        else
        {
            OutcomeCounts.ItemsSource = null;
            OutcomeLimit.Text = report.IsProxy ? "Request outcomes are not available for this recording." :
                "Request outcomes are not available; event counts are shown above.";
            if (report.IsProxy) commands = Array.Empty<ActivityCommand>();
        }
        Commands.ItemsSource = commands;
        CommandEmpty.Text = commands.Count == 0 ? "No requests found here." : "";
        CommandEmpty.Visibility = commands.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Detail.Text = interval.Describe(report.IsProxy);
        ReportContent.Visibility = Visibility.Visible;
        ReportScroll.ScrollToTop();
    }

    private void OpenSource(object sender, RoutedEventArgs e)
    {
        if (Scopes.SelectedItem is ActivityInterval interval)
            SourceRequested?.Invoke(interval);
    }
}
