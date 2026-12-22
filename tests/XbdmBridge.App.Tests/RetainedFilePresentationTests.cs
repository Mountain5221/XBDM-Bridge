using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.App.Tests;

public sealed class RetainedFilePresentationTests
{
    [Theory]
    [InlineData(76L, false, "76 bytes")]
    [InlineData(12_895L, false, "12.6 KB")]
    [InlineData(905_216L, true, "884.0 KB (905,216 bytes)")]
    [InlineData(3_145_728L, false, "3.0 MB")]
    public void FormatsSizesForTablesAndDetails(long bytes, bool exact, string expected) =>
        Assert.Equal(expected, ByteSize.Format(bytes, exact));

    [Fact]
    public void DescribesACopyWithoutRawBooleans()
    {
        var row = Row(complete: false, finalized: false, lost: null, storageError: true, offset: null);
        var text = RetainedFilesView.DescribeCopy(row);
        Assert.DoesNotContain("True", text);
        Assert.DoesNotContain("False", text);
        Assert.Contains("Partial copy: 10 of 20 bytes (20 bytes)", text);
        Assert.Contains("Not stopped normally · capture gaps unknown · storage fault recorded", text);
        Assert.Contains("Request event #113\n", text);

        text = RetainedFilesView.DescribeCopy(Row(complete: true, finalized: true, lost: 0, storageError: false, offset: 4096));
        Assert.Contains("Complete · no capture gaps · no storage fault", text);
        Assert.Contains("Request event #113 · offset 4,096", text);
    }

    [Fact]
    public void LabelsCopiesWithAShortArtifactId()
    {
        var row = Row(complete: true, finalized: true, lost: 0, storageError: false, offset: 0);
        var label = RetainedCopyLabel.Instance.Convert(row, typeof(string), null, System.Globalization.CultureInfo.InvariantCulture);
        Assert.Equal("Complete copy · " + row.ArtifactId.ToString("N")[..8], label);
        var transfer = new SavedTransfer(RetainedTransferKey.From(row), [row]);
        Assert.Equal("20 bytes", transfer.Size);
    }

    private static RetainedFileRow Row(bool complete, bool finalized, long? lost, bool storageError, long? offset) =>
        new("C:\\retained\\copy.local.json", Guid.NewGuid(), SessionId.New(), "proxy", "proxy-capture.jsonl", "Download",
            "HDD:\\sample.bin", 113, offset, 20, complete ? 20 : 10, complete, new string('A', 64), "Framed response",
            finalized, lost, storageError);
}
