using System.IO;
using System.Windows;
using System.Windows.Controls;
using XbdmBridge.Server;
using XbdmBridge.Core;

namespace XbdmBridge.App;

public partial class ProxyRawEventView : UserControl
{
    private readonly string _path;
    private ProxyEventFilter _filter;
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

    public ProxyRawEventView(string path, ProxyEventFilter? initial = null)
    {
        _path = path;
        _filter = initial ?? new();
        InitializeComponent();
        EvidenceInspectorLayout.Attach(InspectorToggle, InspectorSplitterRow, InspectorDetailRow, InspectorSplitter, Detail);
        ShowFilter();
        Loaded += async (_, _) =>
        {
            if (_started || _closed) return;
            _started = true;
            await LoadPage(0);
            if (!_closed && initial is not null && Results.HasItems)
                Results.SelectedIndex = 0;
        };
    }

    private void ShowFilter()
    {
        KindFilter.Text = _filter.Kind;
        ConnectionFilter.Text = _filter.Connection;
        MarkerFilter.Text = _filter.Marker;
        FirstFilter.Text = _filter.FirstSequence?.ToString() ?? "";
        LastFilter.Text = _filter.LastSequence?.ToString() ?? "";
        FilterSummary.Text = _filter == new ProxyEventFilter() ? "Showing all source events." :
            $"Filtered source: events {_filter.FirstSequence?.ToString() ?? "start"}–{_filter.LastSequence?.ToString() ?? "end"}" +
            (_filter.Connection.Length == 0 ? "" : " · connection " + _filter.Connection) +
            (_filter.Kind.Length == 0 ? "" : " · kind " + _filter.Kind) +
            (_filter.Marker.Length == 0 ? "" : " · marker " + _filter.Marker);
    }

    private static long? ParseSequence(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (long.TryParse(text, out long value) && value >= 0) return value;
        throw new ArgumentException("Enter event numbers of 0 or more.");
    }

    private async void Apply(object sender, RoutedEventArgs e)
    {
        if (_operation is not null) return;
        try
        {
            await LoadPage(0, new(KindFilter.Text.Trim(), ConnectionFilter.Text.Trim(), MarkerFilter.Text.Trim(),
                ParseSequence(FirstFilter.Text), ParseSequence(LastFilter.Text)));
        }
        catch (ArgumentException ex) { Feedback.Text = ex.Message; }
    }

    private async void Clear(object sender, RoutedEventArgs e) => await LoadPage(0, new());
    private async void Next(object sender, RoutedEventArgs e) => await LoadPage(_skip + ProxyRawEvents.MaxPageSize);
    private async void Previous(object sender, RoutedEventArgs e) => await LoadPage(Math.Max(0, _skip - ProxyRawEvents.MaxPageSize));
    private void Cancel(object sender, RoutedEventArgs e) => _operation?.Cancel();

    private async Task LoadPage(long skip, ProxyEventFilter? filter = null)
    {
        if (_operation is not null || _closed) return;
        var requested = filter ?? _filter;
        using var cancel = new CancellationTokenSource();
        _operation = cancel;
        Filters.IsEnabled = ApplyButton.IsEnabled = ClearButton.IsEnabled =
            PreviousButton.IsEnabled = NextButton.IsEnabled = false;
        CancelButton.IsEnabled = true;
        CancelButton.Visibility = Visibility.Visible;
        Feedback.Text = "Reading recording…";
        try
        {
            var page = await Task.Run(() => ProxyRawEvents.Browse(_path, requested, skip,
                cancellation: cancel.Token), cancel.Token);
            if (_closed) return;
            _filter = requested;
            _skip = page.Skip;
            _total = page.MatchingCount;
            Results.ItemsSource = page.Rows;
            Detail.Text = "Select an event to see its details.";
            PageLabel.Text = _total == 0 ? "No matching events" :
                $"{_skip + 1:N0}–{_skip + page.Rows.Count:N0} of {_total:N0} · source order";
            var j = page.Journal;
            Feedback.Text = j.Finalized && j.LostEvents == 0 && j.StorageError is null
                ? "Complete recording; no gaps."
                : $"Incomplete recording · gaps: {j.LostEvents?.ToString() ?? "unknown"}.";
        }
        catch (OperationCanceledException) { if (!_closed) Feedback.Text = "Analysis canceled."; }
        catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
        { if (!_closed) Feedback.Text = ex.Message; }
        finally
        {
            _operation = null;
            if (!_closed)
            {
                ShowFilter();
                Filters.IsEnabled = ApplyButton.IsEnabled = ClearButton.IsEnabled = true;
                PreviousButton.IsEnabled = _skip > 0;
                NextButton.IsEnabled = _skip + ProxyRawEvents.MaxPageSize < _total;
                CancelButton.IsEnabled = false;
                CancelButton.Visibility = Visibility.Collapsed;
            }
        }
    }

    private void Selected(object sender, SelectionChangedEventArgs e)
    {
        if (Results.SelectedItem is not ProxyEventRow row) { Detail.Text = "Select an event to see its details."; return; }
        var entry = row.Entry;
        Detail.Text = (entry.Kind == "request" ? CommandReference.Explain(entry.Detail) + "\n\n" : "") + $"Event #{entry.Sequence} · {entry.Kind}\n" +
            $"Observed: {entry.At:O}; elapsed: {entry.Elapsed}\nConnection: {row.Connection}\n" +
            $"Marker #{row.MarkerSequence?.ToString() ?? "none"}: {row.Marker}\n" +
            $"Action ID: {entry.Action?.ToString() ?? "none"}; request ID: {entry.Request?.ToString() ?? "none"}\n" +
            $"Detail: {entry.Detail ?? ""}\n" +
            (entry.Traffic is { } traffic
                ? $"\n{row.Direction} · stream offset {traffic.Offset} · {traffic.Length} retained bytes\n" +
                  ProxyRawEvents.HexDump(entry)
                : "\nNo raw bytes in this event.");
    }
}
