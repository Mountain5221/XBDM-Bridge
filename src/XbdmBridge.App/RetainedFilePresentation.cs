using System.Globalization;
using System.Windows.Data;
using XbdmBridge.Core;
using XbdmBridge.Server;

namespace XbdmBridge.App;

internal readonly record struct RetainedCaptureKey(SessionId Session, string Mode)
{
    public static RetainedCaptureKey From(FileTransferPage page) => new(page.Journal.Session, page.Mode);
    public static RetainedCaptureKey From(RetainedFileRow row) => new(row.Session, row.Mode);
}

internal readonly record struct RetainedTransferKey(long Event, long? Offset, string Direction)
{
    public static RetainedTransferKey From(RetainedFileRow row) => new(row.RequestSequence, row.RequestOffset, row.Direction);

    public static RetainedTransferKey? From(FileTransferRow row) => row.Command switch
    {
        "getfile" => new(row.RequestSequence, row.RequestOffset, "Download"),
        "sendfile" => new(row.RequestSequence, row.RequestOffset, "Upload"),
        _ => null
    };
}

internal sealed record RetainedRequestLink(string JournalPath, FileTransferPage Page, FileTransferRow Request, Action RestoreFocus)
{
    public RetainedCaptureKey Capture => RetainedCaptureKey.From(Page);
    public RetainedTransferKey? Transfer => RetainedTransferKey.From(Request);
}

internal sealed record SavedCapture(RetainedCaptureKey Key, string Filename, SavedTransfer[] Transfers)
{
    public string Source => Key.Mode == "proxy" ? "Proxy recording" : "Older simulator recording";
    public DateTime? FilenameStart => new CaptureCatalogEntry(Filename, default).FilenameStartUtc;
    public string Display => FilenameStart is { } start ? $"{Source} · {start:yyyy-MM-dd HH:mm:ss} UTC" : Filename;
    public int TransferCount => Transfers.Length;
    public int CopyCount => Transfers.Sum(transfer => transfer.Copies.Length);
    public int PartialCount => Transfers.Sum(transfer => transfer.Copies.Count(copy => !copy.Complete));

    public static SavedCapture[] Group(IEnumerable<RetainedFileRow> rows) => rows
        .GroupBy(RetainedCaptureKey.From)
        .Select(capture => new SavedCapture(capture.Key, capture.First().CaptureFile, capture
            .GroupBy(RetainedTransferKey.From)
            .Select(transfer => new SavedTransfer(transfer.Key, transfer.ToArray()))
            .OrderBy(transfer => transfer.Key.Event).ThenBy(transfer => transfer.Key.Offset).ToArray()))
        .OrderByDescending(capture => capture.FilenameStart).ThenBy(capture => capture.Filename, StringComparer.OrdinalIgnoreCase)
        .ToArray();
}

internal sealed record SavedTransfer(RetainedTransferKey Key, RetainedFileRow[] Copies)
{
    public string ConsolePath => Copies[0].RemotePath;
    public int CopyCount => Copies.Length;
    public string Size => ByteSize.Format(Copies.Max(copy => (long)copy.DeclaredLength));
    public string Payload => Copies.All(copy => copy.Complete) ? "Complete" : Copies.Any(copy => copy.Complete) ? "Complete and partial" : "Partial";
}

/// <summary>Labels a saved copy in the picker by completeness and a short artifact ID; the tooltip keeps the full ID.</summary>
internal sealed class RetainedCopyLabel : IValueConverter
{
    public static readonly RetainedCopyLabel Instance = new();

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) => value is RetainedFileRow row
        ? $"{(row.Complete ? "Complete copy" : "Partial copy")} · {row.ArtifactId.ToString("N")[..8]}"
        : "";

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
