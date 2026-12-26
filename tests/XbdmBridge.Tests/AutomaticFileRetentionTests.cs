using XbdmBridge.Server;
using Xunit;
using static XbdmBridge.Tests.ProxyTestJournal;

namespace XbdmBridge.Tests;

public sealed class AutomaticFileRetentionTests
{
    private static ProxyTestJournal DownloadJournal(byte[] payload, bool close = true)
    {
        var journal = new ProxyTestJournal();
        journal.Send(false, "201- connected\r\n"u8);
        journal.Send(true, "getfile name=Hdd:\\demo.bin\r\n"u8);
        journal.Send(false, FileDownloadFrame(payload));
        if (close) journal.Close();
        return journal;
    }

    private static string Store(ProxyTestJournal journal) => Path.Combine(journal.DirectoryPath, "retained-downloads");

    [Fact]
    public void SavesADownloadThenFindsItAlreadyRetained()
    {
        using var journal = DownloadJournal([1, 2, 3]);
        string store = Store(journal);

        var first = AutomaticFileRetention.Run(journal.Path, store);

        Assert.Equal(new AutomaticRetentionReport(1, 0, 0, 0, false, false, 0, null), first);
        var artifact = Assert.Single(Directory.GetFiles(store, "*.local.json"));
        using (var json = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(artifact)))
            Assert.Equal(new byte[] { 1, 2, 3 }, json.RootElement.GetProperty("Payload").GetBytesFromBase64());

        var second = AutomaticFileRetention.Run(journal.Path, store);

        Assert.Equal(new AutomaticRetentionReport(0, 1, 0, 0, false, false, 0, null), second);
        Assert.Single(Directory.GetFiles(store, "*.local.json"));
    }

    [Fact]
    public void FindsTransfersBeyondRejectedRequestsAndRecognizesThemOnRetry()
    {
        using var journal = new ProxyTestJournal();
        journal.Send(false, "201- connected\r\n"u8);
        for (int i = 0; i < FileTransferExplorer.PageSize; i++)
        {
            journal.Send(true, "getfile name=missing\r\n"u8);
            journal.Send(false, "402- file not found\r\n"u8);
        }
        journal.Send(true, "getfile name=demo.bin\r\n"u8);
        journal.Send(false, FileDownloadFrame([7]));
        journal.Close();

        var first = AutomaticFileRetention.Run(journal.Path, Store(journal));
        Assert.Equal(new AutomaticRetentionReport(1, 0, FileTransferExplorer.PageSize, 0, false, false, 0, null), first);
        var second = AutomaticFileRetention.Run(journal.Path, Store(journal));
        Assert.Equal(first with { Saved = 0, AlreadyRetained = 1 }, second);
        Assert.Single(RetainedFileCatalog.Browse(Store(journal)).Rows);
    }

    [Fact]
    public void RetryAdvancesPastTheAttemptLimit()
    {
        using var journal = new ProxyTestJournal();
        journal.Send(false, "201- connected\r\n"u8);
        for (int i = 0; i <= AutomaticFileRetention.MaxNewAttempts; i++)
        {
            journal.Send(true, "getfile name=demo.bin\r\n"u8);
            journal.Send(false, FileDownloadFrame([(byte)i]));
        }
        journal.Close();

        var first = AutomaticFileRetention.Run(journal.Path, Store(journal));
        Assert.True(first.Limited);
        Assert.Equal(AutomaticFileRetention.MaxNewAttempts, first.Saved);
        var second = AutomaticFileRetention.Run(journal.Path, Store(journal));
        Assert.False(second.Limited);
        Assert.Equal(first.Saved, second.AlreadyRetained);
        Assert.Equal(1, second.Saved);
    }

    [Fact]
    public void RejectedTransferIsCountedAndNothingIsSaved()
    {
        using var journal = new ProxyTestJournal();
        journal.Send(false, "201- connected\r\n"u8);
        journal.Send(true, "getfile name=Hdd:\\missing\r\n"u8);
        journal.Send(false, "402- file not found\r\n"u8);
        journal.Close();

        var report = AutomaticFileRetention.Run(journal.Path, Store(journal));

        Assert.Equal(0, report.Saved);
        Assert.Equal(1, report.NotCandidates);
        Assert.Equal(0, report.Failed);
        Assert.False(Directory.Exists(Store(journal)) && Directory.GetFiles(Store(journal), "*.local.json").Length != 0);
    }

    [Fact]
    public void JournalWithoutTransfersLeavesTheStoreUntouched()
    {
        using var journal = new ProxyTestJournal();
        journal.Send(false, "201- connected\r\n"u8);
        journal.Send(true, "dmversion\r\n"u8);
        journal.Send(false, "200- 2.0.17559.0\r\n"u8);
        journal.Close();

        var report = AutomaticFileRetention.Run(journal.Path, Store(journal));

        Assert.Equal(new AutomaticRetentionReport(0, 0, 0, 0, false, false, 0, null), report);
        Assert.False(Directory.Exists(Store(journal)));
    }

    [Fact]
    public void UnfinalizedJournalIsSkippedWithANotice()
    {
        using var journal = DownloadJournal([9]);
        // Drop the orderly-stop footer, as an interrupted recording would leave it.
        string truncated = Path.Combine(journal.DirectoryPath, "unfinalized.jsonl");
        var lines = File.ReadAllLines(journal.Path);
        Assert.Contains("journal-end", lines[^1]);
        File.WriteAllLines(truncated, lines[..^1]);

        var report = AutomaticFileRetention.Run(truncated, Store(journal));

        Assert.True(report.Limited);
        Assert.Equal(0, report.Saved);
        Assert.Equal("Journal is not finalized; retain individual attempts after reviewing evidence.", report.Notice);
        Assert.False(Directory.Exists(Store(journal)));
    }

    [Fact]
    public void OversizedJournalIsSkippedBeforeReading()
    {
        using var journal = new ProxyTestJournal();
        string oversized = Path.Combine(journal.DirectoryPath, "oversized.jsonl");
        using (var stream = new FileStream(oversized, FileMode.CreateNew))
            stream.SetLength(AutomaticFileRetention.MaxJournalBytes + 1);

        var report = AutomaticFileRetention.Run(oversized, Store(journal));

        Assert.True(report.Limited);
        Assert.Equal("Journal exceeds the automatic 64 MiB scan limit.", report.Notice);
        Assert.Null(report.UnsupportedStreams);
    }

    [Fact]
    public void MissingJournalReportsOneFailure()
    {
        using var journal = new ProxyTestJournal();

        var report = AutomaticFileRetention.Run(Path.Combine(journal.DirectoryPath, "missing.jsonl"), Store(journal));

        Assert.Equal(1, report.Failed);
        Assert.False(report.Canceled);
        Assert.False(string.IsNullOrEmpty(report.Notice));
    }

    [Fact]
    public void CancellationIsReportedAndSavesNothing()
    {
        using var journal = DownloadJournal([4, 5]);
        using var canceled = new CancellationTokenSource();
        canceled.Cancel();

        var report = AutomaticFileRetention.Run(journal.Path, Store(journal), canceled.Token);

        Assert.True(report.Canceled);
        Assert.Equal(0, report.Saved);
        Assert.False(Directory.Exists(Store(journal)));
    }

    [Fact]
    public void DescribeSummarizesCountsAndFollowUps()
    {
        Assert.Equal("Saved files: 1 new, 2 already saved, 3 skipped, 0 failed.",
            new AutomaticRetentionReport(1, 2, 3, 0, false, false, null, null).Describe());

        string limited = new AutomaticRetentionReport(0, 0, 0, 1, true, true, 2, "Disk full.").Describe();
        Assert.Contains(" The limit was reached; some transfers were not checked.", limited);
        Assert.Contains(" Stopped early; files saved so far are kept.", limited);
        Assert.Contains(" 2 connections could not be read; some transfers may be missing.", limited);
        Assert.Contains(" Disk full.", limited);
        Assert.EndsWith(" Open File requests in the recording to save the rest.", limited);

        Assert.DoesNotContain("could not be read", new AutomaticRetentionReport(0, 0, 0, 0, false, false, 0, null).Describe());
    }
}
