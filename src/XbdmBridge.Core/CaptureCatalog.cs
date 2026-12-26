using System.Globalization;

namespace XbdmBridge.Core;

/// <summary>Read-only metadata discovery. Format is a filename hint, not validated evidence.</summary>
public sealed record CaptureCatalogEntry(string FullPath, DateTime ModifiedUtc)
{
    private const string TimestampFormat = "yyyyMMdd-HHmmss-fff";

    public string Name => Path.GetFileName(FullPath);
    public string FormatLabel => IsJournal ? "Recording file (.jsonl)" : "Portable archive";
    public DateTime? FilenameStartUtc => IsJournal && TryReadJournalStartTime(out var started) ? started : null;
    public DateTime ListedUtc => FilenameStartUtc ?? ModifiedUtc;
    public string TimeBasis => FilenameStartUtc is null ? "File modified" : "Started (filename)";
    public string DisplayName => SourceHint switch
    {
        "Proxy recording" => "Proxy recording",
        // Only simulator-named journals have a filename start time without the proxy hint.
        "Other recording" when FilenameStartUtc is not null => "Older simulator recording",
        "Scripted practice" => "Practice recording",
        "Portable archive" when HasGeneratedArchiveName() => "Portable recording",
        _ => Path.GetFileNameWithoutExtension(FullPath)
    };
    public string SourceHint
    {
        get
        {
            if (IsJournal)
            {
                return FilenameStartUtc is not null && Name.StartsWith("proxy-", StringComparison.OrdinalIgnoreCase)
                    ? "Proxy recording" : "Other recording";
            }
            const string practicePrefix = "practice-v1-";
            var stem = Path.GetFileNameWithoutExtension(FullPath);
            return stem.StartsWith(practicePrefix, StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParseExact(stem.AsSpan(practicePrefix.Length), "D", out _) ? "Scripted practice" : FormatLabel;
        }
    }

    public bool Matches(string term) =>
        Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        DisplayName.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        SourceHint.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        FormatLabel.Contains(term, StringComparison.OrdinalIgnoreCase) ||
        ListedUtc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture).Contains(term, StringComparison.OrdinalIgnoreCase);

    private bool IsJournal => Path.GetExtension(FullPath).Equals(".jsonl", StringComparison.OrdinalIgnoreCase);

    private bool HasGeneratedArchiveName()
    {
        const string prefix = "capture-";
        var stem = Path.GetFileNameWithoutExtension(FullPath).AsSpan();
        if (!stem.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return false;
        var suffix = stem[prefix.Length..];
        return suffix.Length == TimestampFormat.Length + 9 && suffix[TimestampFormat.Length] == '-' &&
            uint.TryParse(suffix[(TimestampFormat.Length + 1)..], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _) &&
            DateTime.TryParseExact(suffix[..TimestampFormat.Length], TimestampFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out _);
    }

    private bool TryReadJournalStartTime(out DateTime started)
    {
        started = default;
        var stem = Path.GetFileNameWithoutExtension(FullPath).AsSpan();
        var separator = stem.IndexOf('-');
        if (separator < 0) return false;
        var prefix = stem[..separator];
        if (!prefix.Equals("proxy", StringComparison.OrdinalIgnoreCase) &&
            !prefix.Equals("simulator", StringComparison.OrdinalIgnoreCase)) return false;
        var suffix = stem[(separator + 1)..];
        return suffix.Length == TimestampFormat.Length + 33 && suffix[TimestampFormat.Length] == '-' &&
            Guid.TryParseExact(suffix[(TimestampFormat.Length + 1)..], "N", out _) &&
            DateTime.TryParseExact(suffix[..TimestampFormat.Length], TimestampFormat, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out started);
    }
}

public sealed record CaptureCatalogResult(IReadOnlyList<CaptureCatalogEntry> Entries, bool Truncated);

public static class CaptureCatalog
{
    public const int LimitPerDirectory = 200;
    private static readonly IComparer<CaptureCatalogEntry> NewestFirst =
        Comparer<CaptureCatalogEntry>.Create((left, right) =>
        {
            int byTime = right.ModifiedUtc.CompareTo(left.ModifiedUtc);
            return byTime != 0 ? byTime : StringComparer.Ordinal.Compare(left.FullPath, right.FullPath);
        });

    public static CaptureCatalogResult Discover(ResearchPaths paths, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var entries = new List<CaptureCatalogEntry>();
        var truncated = false;
        foreach (var directory in new[] { paths.Captures, paths.Sessions })
        {
            cancellation.ThrowIfCancellationRequested();
            if (!Directory.Exists(directory)) continue;
            // Directory order is unrelated to modification time. Keep only the best
            // entries seen so far, including a deterministic order for equal times.
            var newest = new SortedSet<CaptureCatalogEntry>(NewestFirst);
            foreach (var path in Directory.EnumerateFiles(directory))
            {
                cancellation.ThrowIfCancellationRequested();
                var extension = Path.GetExtension(path);
                if (!extension.Equals(".json", StringComparison.OrdinalIgnoreCase) &&
                    !extension.Equals(".jsonl", StringComparison.OrdinalIgnoreCase)) continue;
                newest.Add(new CaptureCatalogEntry(path, File.GetLastWriteTimeUtc(path)));
                if (newest.Count > LimitPerDirectory)
                {
                    truncated = true;
                    newest.Remove(newest.Max!);
                }
            }
            entries.AddRange(newest);
        }
        entries.Sort(NewestFirst);
        return new CaptureCatalogResult(entries.ToArray(), truncated);
    }
}
