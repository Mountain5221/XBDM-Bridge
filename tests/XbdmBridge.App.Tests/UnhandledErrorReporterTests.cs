using System.IO;
using System.Text;
using XbdmBridge.Core;
using Xunit;

namespace XbdmBridge.App.Tests;

public sealed class UnhandledErrorReporterTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 20, 18, 30, 15, 250, TimeSpan.Zero);

    private sealed class Clock
    {
        public DateTimeOffset Now { get; set; } = Start;
    }

    private static (UnhandledErrorReporter Reporter, Clock Clock) Create(TempFolder folder, string name = "error-logs")
    {
        var clock = new Clock();
        return (new UnhandledErrorReporter(folder.Combine(name), () => clock.Now, "0.0.1-test"), clock);
    }

    private static Exception Thrown(string message, Exception? inner = null)
    {
        try { throw new InvalidOperationException(message, inner); }
        catch (InvalidOperationException ex) { return ex; }
    }

    [Fact]
    public void RecordHoldsTimeVersionSourceAndFullExceptionText()
    {
        using var folder = new TempFolder();
        var (reporter, _) = Create(folder);

        string? path = reporter.Record("UI thread", Thrown("outer failure", new IOException("inner failure")));

        Assert.NotNull(path);
        Assert.Equal(reporter.Directory, Path.GetDirectoryName(path));
        Assert.Matches(@"^error-20261220-183015-250-[0-9a-f]{8}\.txt$", Path.GetFileName(path));
        string text = File.ReadAllText(path, Encoding.UTF8);
        Assert.StartsWith("XBDM Bridge unexpected error\nTime (UTC): 2026-12-20T18:30:15.2500000Z\nVersion: 0.0.1-test\nSource: UI thread\nThread: ", text);
        Assert.Contains("System.InvalidOperationException: outer failure", text);
        Assert.Contains("System.IO.IOException: inner failure", text);
        Assert.Contains(nameof(Thrown), text);
        Assert.Empty(Directory.GetFiles(reporter.Directory, "*.tmp"));
    }

    [Fact]
    public void SameExceptionFromTwoHooksIsSavedOnce()
    {
        using var folder = new TempFolder();
        var (reporter, _) = Create(folder);
        var error = Thrown("once");

        string? first = reporter.Record("UI thread", error);
        string? second = reporter.Record("Background thread (terminating)", error);

        Assert.Equal(first, second);
        Assert.Single(Directory.GetFiles(reporter.Directory));
        Assert.True(reporter.ShouldKeepRunning());
    }

    [Fact]
    public void LongRecordsAreCappedWithoutSplittingCharacters()
    {
        string message = string.Concat(Enumerable.Repeat("é😀", 40_000));
        string text = UnhandledErrorReporter.Format(Start, "v", "UI thread", Thrown(message));

        Assert.True(Encoding.UTF8.GetByteCount(text) <= UnhandledErrorReporter.MaxRecordBytes);
        Assert.EndsWith("\n[Record truncated at 65,536 bytes.]", text);
        string body = text[..^"\n[Record truncated at 65,536 bytes.]".Length];
        Assert.False(char.IsHighSurrogate(body[^1]));
        Assert.DoesNotContain('\uFFFD', Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(text)));
    }

    [Fact]
    public void ShortRecordsAreNotMarkedTruncated()
    {
        string text = UnhandledErrorReporter.Format(Start, "v", "UI thread", Thrown("short"));
        Assert.DoesNotContain("truncated", text);
        Assert.EndsWith("\n", text);
    }

    [Fact]
    public void OnlyTheNewestRecordsAreKept()
    {
        using var folder = new TempFolder();
        var (reporter, clock) = Create(folder);
        var first = new List<string>();

        for (int i = 0; i < UnhandledErrorReporter.MaxRecords + 5; i++)
        {
            clock.Now = Start.AddMinutes(i);
            string? path = reporter.Record("UI thread", Thrown($"error {i}"));
            Assert.NotNull(path);
            if (i < 5) first.Add(path);
        }

        var kept = Directory.GetFiles(reporter.Directory, "error-*.txt");
        Assert.Equal(UnhandledErrorReporter.MaxRecords, kept.Length);
        Assert.All(first, path => Assert.False(File.Exists(path)));
        Assert.Contains(kept, path => File.ReadAllText(path).Contains($"error {UnhandledErrorReporter.MaxRecords + 4}"));
    }

    [Fact]
    public void PruningLeavesUnrelatedFilesAlone()
    {
        using var folder = new TempFolder();
        var (reporter, clock) = Create(folder);
        Directory.CreateDirectory(reporter.Directory);
        string unrelated = Path.Combine(reporter.Directory, "notes.txt");
        File.WriteAllText(unrelated, "keep");

        for (int i = 0; i < UnhandledErrorReporter.MaxRecords + 2; i++)
        {
            clock.Now = Start.AddMinutes(i);
            reporter.Record("UI thread", Thrown($"error {i}"));
        }

        Assert.True(File.Exists(unrelated));
    }

    [Fact]
    public void UnwritableFolderReturnsNullWithoutThrowing()
    {
        using var folder = new TempFolder();
        File.WriteAllText(folder.Combine("blocked"), "a file where the folder should be");
        var (reporter, _) = Create(folder, "blocked");

        Assert.Null(reporter.Record("UI thread", Thrown("cannot save")));
        Assert.True(reporter.ShouldKeepRunning());
    }

    [Fact]
    public void RapidRepeatedErrorsStopKeepingTheAppRunning()
    {
        using var folder = new TempFolder();
        var (reporter, clock) = Create(folder);

        reporter.Record("UI thread", Thrown("1"));
        clock.Now = Start.AddSeconds(4);
        reporter.Record("UI thread", Thrown("2"));
        Assert.True(reporter.ShouldKeepRunning());
        clock.Now = Start.AddSeconds(9);
        reporter.Record("UI thread", Thrown("3"));
        Assert.False(reporter.ShouldKeepRunning());
    }

    [Fact]
    public void SpacedErrorsKeepTheAppRunning()
    {
        using var folder = new TempFolder();
        var (reporter, clock) = Create(folder);

        for (int i = 0; i < 6; i++)
        {
            clock.Now = Start.AddSeconds(i * 6);
            reporter.Record("UI thread", Thrown(i.ToString()));
            Assert.True(reporter.ShouldKeepRunning());
        }
    }

    [Fact]
    public void OnlyOneDialogAtATime()
    {
        using var folder = new TempFolder();
        var (reporter, _) = Create(folder);

        Assert.True(reporter.TryBeginDialog());
        Assert.False(reporter.TryBeginDialog());
        reporter.EndDialog();
        Assert.True(reporter.TryBeginDialog());
    }

    [Fact]
    public void DialogTextNamesTheErrorAndRecord()
    {
        string text = UnhandledErrorReporter.DialogText(Thrown("broken view"), @"C:\logs\error-1.txt");
        Assert.Contains("kept running", text);
        Assert.Contains("InvalidOperationException: broken view", text);
        Assert.Contains("Stop & review", text);
        Assert.EndsWith("Details were saved locally:\n" + @"C:\logs\error-1.txt", text);

        string unsaved = UnhandledErrorReporter.DialogText(Thrown(new string('x', 500)), null);
        Assert.Contains("x…", unsaved);
        Assert.EndsWith("The error details could not be saved.", unsaved);
    }

    [Fact]
    public void UiErrorWithWindowShownShowsOneDialogAndKeepsRunning()
    {
        using var folder = new TempFolder();
        var (reporter, _) = Create(folder);
        var dialogs = new List<string>();

        Assert.True(reporter.HandleUiError(Thrown("view failed"), windowShown: true, dialogs.Add));

        string text = Assert.Single(dialogs);
        Assert.Contains("view failed", text);
        Assert.Contains(Assert.Single(Directory.GetFiles(reporter.Directory)), text);
    }

    [Fact]
    public void UiErrorBeforeTheWindowIsShownIsRecordedAndLeftToCrash()
    {
        using var folder = new TempFolder();
        var (reporter, _) = Create(folder);
        var dialogs = new List<string>();

        Assert.False(reporter.HandleUiError(Thrown("startup failed"), windowShown: false, dialogs.Add));

        Assert.Empty(dialogs);
        Assert.Single(Directory.GetFiles(reporter.Directory));
    }

    [Fact]
    public void ErrorRaisedWhileTheDialogIsOpenIsRecordedWithoutASecondDialog()
    {
        using var folder = new TempFolder();
        var (reporter, _) = Create(folder);
        var dialogs = new List<string>();
        bool? nested = null;

        Assert.True(reporter.HandleUiError(Thrown("first"), windowShown: true, text =>
        {
            dialogs.Add(text);
            // The modal dialog pumps messages, so another UI error can arrive before it closes.
            nested = reporter.HandleUiError(Thrown("second"), windowShown: true, dialogs.Add);
        }));

        Assert.True(nested);
        Assert.Single(dialogs);
        Assert.Equal(2, Directory.GetFiles(reporter.Directory).Length);
        Assert.True(reporter.TryBeginDialog());
    }

    [Fact]
    public void RapidUiErrorsFallBackToTheExistingCrash()
    {
        using var folder = new TempFolder();
        var (reporter, clock) = Create(folder);
        var dialogs = new List<string>();

        Assert.True(reporter.HandleUiError(Thrown("1"), windowShown: true, dialogs.Add));
        clock.Now = Start.AddSeconds(1);
        Assert.True(reporter.HandleUiError(Thrown("2"), windowShown: true, dialogs.Add));
        clock.Now = Start.AddSeconds(2);
        Assert.False(reporter.HandleUiError(Thrown("3"), windowShown: true, dialogs.Add));

        Assert.Equal(2, dialogs.Count);
        Assert.Equal(3, Directory.GetFiles(reporter.Directory).Length);
    }

    [Fact]
    public void DialogFailureStillReleasesTheDialogGuard()
    {
        using var folder = new TempFolder();
        var (reporter, _) = Create(folder);

        Assert.Throws<InvalidOperationException>(() =>
            reporter.HandleUiError(Thrown("first"), windowShown: true, _ => throw new InvalidOperationException("dialog failed")));

        Assert.True(reporter.TryBeginDialog());
    }

    [Fact]
    public void ForCurrentUserTargetsLocalAppData()
    {
        var reporter = UnhandledErrorReporter.ForCurrentUser();
        Assert.Equal(Path.Combine(ResearchStorage.LocalDataRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)), "error-logs"),
            reporter.Directory);
    }
}
