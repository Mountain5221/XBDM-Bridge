using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class CommandKnowledgeTests
{
    [Fact]
    public void ProxyLookupRequiresACompletePreviewForAnExactMatch()
    {
        var variant = CommandReference.All.Single(entry => entry.Meaning == "Request graphics temperature");
        var exact = variant.ExactRequest!;
        Assert.Equal(variant, CommandReference.FindForProxyRequest(variant.Verb, exact, exact.Length + 2));

        var incomplete = CommandReference.FindForProxyRequest(variant.Verb, exact, exact.Length + 3);
        Assert.Equal(CommandReference.Find(variant.Verb), incomplete);
        Assert.Null(incomplete?.ExactRequest);
        Assert.Null(CommandReference.FindForProxyRequest("unreviewed", "unreviewed", 12));
    }

    [Fact]
    public void KnowledgeUsesExactReviewedPatternsAndSearchesEvidence()
    {
        var variants = CommandReference.All.Where(entry => entry.ExactRequest is not null).ToArray();
        Assert.Equal(8, variants.Length);
        Assert.Equal(8, variants.Select(entry => entry.Key).Distinct().Count());
        foreach (var entry in variants)
        {
            Assert.Equal(entry, CommandReference.Find(entry.ExactRequest));
            Assert.Null(CommandReference.Find(entry.ExactRequest + " extra=1")?.ExactRequest);
        }
        Assert.Equal(4, CommandReference.Search("temperature E-021").Count);
        Assert.Empty(CommandReference.Search("nonexistentxyz"));
        Assert.Contains("depends on arguments", CommandReference.Meaning("consolefeatures ver=2 type=15 params=unknown"));
    }
}
