using System.IO;
using System.Windows;
using System.Windows.Controls;
using XbdmBridge.Server;
using XbdmBridge.Core;

namespace XbdmBridge.App;

public partial class ProxyTransactionView : UserControl
{
    private const int PageSize = 200;
    private readonly string _path;
    private string _command = "", _marker = "";
    private long _skip, _total;
    private CancellationTokenSource? _operation;
    private bool _closed;
    private bool _started;

    internal void StopWork()
    {
        if (_closed) return;
        _closed = true;
        _operation?.Cancel();
    }
    internal event Action<ProxyEventFilter>? SourceRequested;
    internal event Action<long, CommandExplanation?>? CommandKnowledgeRequested;
    internal event Action? CoverageExportRequested;

    /// <summary>Shows the coverage export when an owner offers it; the owner keeps the analysis report.</summary>
    internal void DescribeCoverage(bool enabled, string? reason)
    {
        CoverageButton.Visibility = Visibility.Visible;
        CoverageButton.IsEnabled = enabled;
        CoverageButton.ToolTip = reason ?? "Export command counts only, with no file contents or arguments.";
    }

    internal void ShowFeedback(string message) => Feedback.Text = message;

    private void ExportCoverage(object sender, RoutedEventArgs e) => CoverageExportRequested?.Invoke();

    public ProxyTransactionView(string path)
    {
        _path = path;
        InitializeComponent();
        EvidenceInspectorLayout.Attach(InspectorToggle, InspectorSplitterRow, InspectorDetailRow, InspectorSplitter, Detail);
        Loaded += async (_, _) =>
        {
            if (_started || _closed) return;
            _started = true;
            await LoadPage(0);
        };
    }

    private async void Apply(object sender, RoutedEventArgs e)
    {
        if (_operation is not null) return;
        await LoadPage(0, CommandFilter.Text.Trim(), MarkerFilter.Text.Trim());
    }

    private async void Clear(object sender, RoutedEventArgs e) => await LoadPage(0, "", "");

    private async void Next(object sender, RoutedEventArgs e) => await LoadPage(_skip + PageSize);
    private async void Previous(object sender, RoutedEventArgs e) => await LoadPage(Math.Max(0, _skip - PageSize));
    private void Cancel(object sender, RoutedEventArgs e) => _operation?.Cancel();

    private async Task LoadPage(long skip, string? command = null, string? marker = null)
    {
        if (_operation is not null || _closed) return;
        string requestedCommand = command ?? _command;
        string requestedMarker = marker ?? _marker;
        using var cancel = new CancellationTokenSource();
        _operation = cancel;
        ApplyButton.IsEnabled = ClearButton.IsEnabled = PreviousButton.IsEnabled = NextButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        SourceButton.IsEnabled = KnowledgeButton.IsEnabled = false;
        CommandFilter.IsEnabled = MarkerFilter.IsEnabled = false;
        Feedback.Text = "Reading recording…";
        try
        {
            var page = await Task.Run(() => ProxyDiscovery.Inspect(_path, requestedCommand, requestedMarker,
                skip, PageSize, cancel.Token), cancel.Token);
            if (_closed) return;
            _command = requestedCommand;
            _marker = requestedMarker;
            _skip = page.Skip;
            _total = page.MatchingCount;
            Results.ItemsSource = page.Rows;
            Detail.Text = "Select a transaction to see its details.";
            PageLabel.Text = _total == 0 ? "No matching transactions" :
                $"{_skip + 1:N0}–{_skip + page.Rows.Count:N0} of {_total:N0} · completion order";
            var j = page.Report.Journal;
            Feedback.Text = j.Finalized && j.LostEvents == 0 && j.StorageError is null
                ? ""
                : "Incomplete recording; some transactions may be missing.";
        }
        catch (OperationCanceledException) { if (!_closed) Feedback.Text = "Analysis canceled."; }
        catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
        { if (!_closed) Feedback.Text = ex.Message; }
        finally
        {
            _operation = null;
            if (!_closed)
            {
                CommandFilter.Text = _command;
                MarkerFilter.Text = _marker;
                ApplyButton.IsEnabled = ClearButton.IsEnabled = true;
                PreviousButton.IsEnabled = _skip > 0;
                NextButton.IsEnabled = _skip + PageSize < _total;
                CancelButton.IsEnabled = false;
                SourceButton.IsEnabled = KnowledgeButton.IsEnabled = Results.SelectedItem is ProxyTransactionRow;
                CommandFilter.IsEnabled = MarkerFilter.IsEnabled = true;
            }
        }
    }

    private void OpenSource(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || Results.SelectedItem is not ProxyTransactionRow row) return;
        SourceRequested?.Invoke(new ProxyEventFilter(Connection: row.Connection.ToString(),
            FirstSequence: row.RequestSequence,
            LastSequence: Math.Max(row.RequestEndSequence, row.ResponseEndSequence ?? row.RequestEndSequence)));
    }

    private void OpenKnowledge(object sender, RoutedEventArgs e)
    {
        if (_operation is not null || Results.SelectedItem is not ProxyTransactionRow row) return;
        CommandKnowledgeRequested?.Invoke(row.RequestSequence,
            CommandReference.FindForProxyRequest(row.Command, row.RequestPreview, row.RequestBytes));
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        SourceButton.IsEnabled = KnowledgeButton.IsEnabled = _operation is null && Results.SelectedItem is ProxyTransactionRow;
        if (Results.SelectedItem is not ProxyTransactionRow row) { Detail.Text = "Select a transaction to see its details."; return; }
        var meaning = CommandReference.FindForProxyRequest(row.Command, row.RequestPreview, row.RequestBytes)?.Meaning ??
            "Unknown command; see Raw events for the original bytes";
        Detail.Text = meaning + "\n\n" + $"Marker #{row.MarkerSequence?.ToString() ?? "none"}: {row.Marker}\n" +
            $"Connection: {row.Connection}\n" +
            $"Request events {row.RequestSequence}–{row.RequestEndSequence}; stream offset {row.RequestOffset}, {row.RequestBytes} bytes\n" +
            $"Request preview (max 1024 characters):\n{row.RequestPreview}\n\n" +
            $"Response events {row.ResponseSequence?.ToString() ?? "none"}–{row.ResponseEndSequence?.ToString() ?? "none"}; " +
            $"stream offset {row.ResponseOffset?.ToString() ?? "none"}, {row.ResponseBytes} observed bytes\n" +
            $"{OutcomeText.Plain(row.Outcome)}; {row.PayloadBytes} binary payload bytes; elapsed {row.DurationMs?.ToString("F3") ?? "n/a"} ms\n" +
            $"Decoded text preview (max 1024 characters):\n{row.ResponsePreview}\n" +
            $"Binary payload prefix (max 64 bytes): {row.BinaryPreview}";
    }
}
