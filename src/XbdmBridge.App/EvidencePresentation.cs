using System.Windows;
using XbdmBridge.Server;
using System.Windows.Controls;
using System.Windows.Automation;

namespace XbdmBridge.App;

/// <summary>Display-only facts; never infer missing evidence or decode recording data here.</summary>
/// <summary>Binds an outcome value to its plain display text.</summary>
internal sealed class PlainOutcome : System.Windows.Data.IValueConverter
{
    public static readonly PlainOutcome Instance = new();
    public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => OutcomeText.Plain(value as string);
    public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => System.Windows.Data.Binding.DoNothing;
}

internal static class ByteSize
{
    /// <summary>Short size for tables, such as "12.6 KB"; <paramref name="exact"/> appends the byte count.</summary>
    public static string Format(long bytes, bool exact = false)
    {
        var size = bytes switch
        {
            < 1024 => $"{bytes:N0} bytes",
            < 1024 * 1024 => $"{bytes / 1024.0:N1} KB",
            _ => $"{bytes / (1024.0 * 1024):N1} MB"
        };
        return exact && bytes >= 1024 ? $"{size} ({bytes:N0} bytes)" : size;
    }
}

internal sealed record EvidenceFact(string Label, string Value)
{
    public static EvidenceFact Count(string label, long? count) => new(label, count?.ToString("N0") ?? "Unknown");
}

/// <summary>Preserves a local inspector's last row height when temporarily hidden.</summary>
internal static class EvidenceInspectorLayout
{
    public static void AttachToSelection(Grid layout, DataGrid results, Button toggle,
        GridSplitter splitter, FrameworkElement detail, bool allowSidePane)
    {
        var rows = layout.RowDefinitions;
        var columns = layout.ColumnDefinitions;
        var bottomHeight = new GridLength(128);
        var sideWidth = new GridLength(330);
        bool showDetails = true;
        bool side = false;
        bool visible = false;

        void Update()
        {
            if (visible)
            {
                if (side) sideWidth = columns[2].Width;
                else bottomHeight = rows[2].Height;
            }

            bool selected = results.SelectedItem is not null;
            side = allowSidePane && layout.ActualWidth >= 1040;
            visible = selected && showDetails;
            toggle.Visibility = selected ? Visibility.Visible : Visibility.Collapsed;
            toggle.Content = showDetails ? "Hide details" : "Show details";
            AutomationProperties.SetHelpText(toggle, "Toggle the selected evidence inspector.");
            splitter.Visibility = detail.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;

            rows[2].MinHeight = visible && !side ? 90 : 0;
            rows[2].Height = visible && !side ? bottomHeight : new GridLength(0);
            rows[1].Height = new GridLength(visible && !side ? 8 : 0);
            columns[2].MinWidth = visible && side ? 250 : 0;
            columns[2].Width = visible && side ? sideWidth : new GridLength(0);
            columns[1].Width = new GridLength(visible && side ? 8 : 0);

            Grid.SetRow(splitter, side ? 0 : 1);
            Grid.SetColumn(splitter, side ? 1 : 0);
            Grid.SetRow(detail, side ? 0 : 2);
            Grid.SetColumn(detail, side ? 2 : 0);
            splitter.ResizeDirection = side ? GridResizeDirection.Columns : GridResizeDirection.Rows;
        }

        if (allowSidePane) columns[2].MaxWidth = 440;
        rows[2].MaxHeight = 180;
        results.SelectionChanged += (_, _) => Update();
        toggle.Click += (_, _) => { showDetails = !showDetails; Update(); };
        if (allowSidePane) layout.SizeChanged += (_, _) => Update();
        Update();
    }

    public static void Attach(Button toggle, RowDefinition splitterRow, RowDefinition detailRow,
        FrameworkElement splitter, FrameworkElement detail)
    {
        var height = detailRow.Height;
        var minimum = detailRow.MinHeight;
        var splitterHeight = splitterRow.Height;
        toggle.Click += (_, _) =>
        {
            if (detail.Visibility == Visibility.Visible)
            {
                height = detailRow.Height;
                detail.Visibility = splitter.Visibility = Visibility.Collapsed;
                detailRow.MinHeight = 0;
                detailRow.Height = splitterRow.Height = new GridLength(0);
                toggle.Content = "Show details";
                AutomationProperties.SetHelpText(toggle, "Show the selected evidence inspector.");
            }
            else
            {
                splitterRow.Height = splitterHeight;
                detailRow.MinHeight = minimum;
                detailRow.Height = height;
                detail.Visibility = splitter.Visibility = Visibility.Visible;
                toggle.Content = "Hide details";
                AutomationProperties.SetHelpText(toggle, "Hide the selected evidence inspector without discarding its state.");
            }
        };
    }
}
