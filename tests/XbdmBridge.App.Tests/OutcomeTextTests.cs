using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.App.Tests;

public sealed class OutcomeTextTests
{
    [Theory]
    [InlineData("Framed response", "Reply received")]
    [InlineData("Error response", "Error reply")]
    [InlineData("Unresolved: stream ended", "No reply (connection ended)")]
    [InlineData("Something new", "Something new")]
    [InlineData(null, "")]
    public void ShowsPlainOutcomeWithoutChangingStoredValues(string? stored, string shown) =>
        Assert.Equal(shown, OutcomeText.Plain(stored));
}
