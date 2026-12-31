using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class CommandKnowledgeTests
{
    [Fact]
    public void CatalogCoversTheReviewedXbdmTableAndTheSeparateXdrpcVerb()
    {
        string[] xbdm =
        [
            "altaddr", "break", "bye", "consolefeatures", "consoletype", "continue", "dbgname",
            "debugger", "delete", "dirlist", "dmversion", "drivefreespace", "drivelist", "drivemap",
            "dumpmode", "dvdeject", "getconsoleid", "getcontext", "getcpukey", "getexecstate",
            "getfile", "getfileattributes", "getmem", "getmemex", "getpid", "go", "help", "hwinfo",
            "khoungdm", "isdebugger", "isstopped", "magicboot", "mkdir", "modsections", "modules",
            "nostopon", "notify", "notifyat", "objlist", "rename", "resume", "screenshot", "sendfile",
            "sendvfile", "setcolor", "setcontext", "setfileattributes", "setmem", "setsystime", "shutdown",
            "stop", "stopon", "spew", "suspend", "systeminfo", "systime", "threadex", "threadinfo",
            "threads", "xbeinfo", "xexfield", "walkmem", "whomadethis"
        ];
        Assert.Equal(63, xbdm.Length);
        foreach (var verb in xbdm)
            Assert.Equal(verb, CommandReference.Find(verb.ToUpperInvariant())?.Verb);
        Assert.Equal(64, CommandReference.All.Count(entry => entry.MatchLabel == "Verb reference"));
        Assert.Contains("XDRPC", CommandReference.Explain("rpc"));
        Assert.Equal("XDRPC", CommandReference.Find("rpc")!.Source);
        Assert.All(CommandReference.All.Where(entry => entry.Family == "JRPC2"),
            entry => Assert.Equal("JRPC2", entry.Source));
        Assert.Contains("DEBUGGING", CommandReference.Explain("consolefeatures"));
        Assert.Contains("fatal error", CommandReference.Explain("khoungdm"));
        Assert.Null(CommandReference.Find("xrpc"));
        Assert.Null(CommandReference.Find("jrpc2"));
        Assert.Null(CommandReference.Find("xdrpc"));
        Assert.Equal(CommandReference.All.Count, CommandReference.All.Select(entry => entry.Key).Distinct().Count());
    }

    [Theory]
    [InlineData(0, "no return value")]
    [InlineData(1, "integer result")]
    [InlineData(2, "string result")]
    [InlineData(3, "floating-point result")]
    [InlineData(4, "byte result")]
    [InlineData(5, "integer array")]
    [InlineData(6, "floating-point array")]
    [InlineData(7, "byte array")]
    [InlineData(8, "64-bit integer")]
    public void GeneralCallsIdentifyOnlyTheReturnFormat(int type, string expected)
    {
        string line = $"consolefeatures ver=2 type={type} system as=1 params=\"A\\0\\A\\0\\\"";
        var entry = CommandReference.Find(line)!;
        Assert.Contains(expected, entry.Meaning);
        Assert.Equal("Reviewed request shape", entry.MatchLabel);
        Assert.Contains("cannot identify the function", entry.Limits);
        Assert.Equal(entry, CommandReference.FindForProxyRequest("consolefeatures", line, line.Length + 2));
    }

    [Theory]
    [InlineData(9, @"A\0\A\2\2/1\41\1\0\", "Look up a function")]
    [InlineData(10, @"A\0\A\0\", "CPU-key")]
    [InlineData(11, @"A\0\A\0\", "shutdown")]
    [InlineData(12, @"A\0\A\2\2/1\41\1\0\", "notification")]
    [InlineData(13, @"A\0\A\4\", "kernel build")]
    [InlineData(14, @"A\0\A\4\1\0\1\0\1\0\1\0\", "LEDs")]
    [InlineData(15, @"A\0\A\1\1\0\", "temperature")]
    [InlineData(16, @"A\0\A\0\", "title ID")]
    [InlineData(17, @"A\0\A\0\", "motherboard")]
    [InlineData(18, @"A\0\A\5\1\0\1\0\1\0\1\0\1\0\", "conditional memory")]
    public void VersionedOperationsHaveSearchableExplanations(int type, string parameters, string expected)
    {
        string line = $"CONSOLEFEATURES type={type} ver=2 params=\"{parameters}\"";
        var entry = CommandReference.Find(line)!;
        Assert.Contains(expected, entry.Meaning);
        Assert.Equal("Reviewed request shape", entry.MatchLabel);
        var operation = Assert.Single(CommandReference.Search($"JRPC2 type={type}"));
        Assert.Equal(operation, entry with { Selector = null });
        if (type == 15) Assert.Equal("0", entry.Selector);
        Assert.Equal(CommandReference.Find("consolefeatures"),
            CommandReference.FindForProxyRequest("consolefeatures", line, line.Length + 3));
    }

    [Fact]
    public void PendingResultDoesNotIdentifyTheEarlierOperation()
    {
        var entry = CommandReference.Find("consolefeatures buf_addr=0x1")!;
        Assert.Contains("pending", entry.Meaning);
        Assert.Contains("cannot identify", entry.Limits);
        Assert.Contains(entry, CommandReference.Search("JRPC2 buf_addr"));
    }

    [Theory]
    [InlineData("type=9")]
    [InlineData("ver=1 type=11 params=\"A\\0\\A\\0\\\"")]
    [InlineData("ver=2 type=19 params=\"A\\0\\A\\0\\\"")]
    [InlineData("ver=2 type=11 params=A\\0\\A\\0\\")]
    [InlineData("ver=2 type=11 type=12 params=\"A\\0\\A\\0\\\"")]
    [InlineData("ver=2 type=11 params=\"A\\0\\A\\0\\\" extra=1")]
    [InlineData("ver=2 type=9 params=\"A\\0\\A\\0\\\"")]
    [InlineData("ver=2 type=12 params=\"A\\0\\A\\2\\2/2\\41\\1\\0\\\"")]
    [InlineData("ver=2 type=15 params=\"A\\0\\A\\1\\1\\9\\\"")]
    [InlineData("ver=2 type=15 params=\"A\\0\\A\\1\\1\\0")]
    [InlineData("buf_addr=0x1 type=9")]
    [InlineData("buf_addr=0")]
    public void AmbiguousRequestsStayAtTheVerbLevel(string arguments)
    {
        Assert.Equal(CommandReference.Find("consolefeatures"), CommandReference.Find("consolefeatures " + arguments));
    }

    [Fact]
    public void ProxyLookupRequiresACompletePreviewForAnExactMatch()
    {
        var variant = CommandReference.All.Single(entry => entry.Selector == "1");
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
        var temperature = Assert.Single(CommandReference.Search("temperature E-021"));
        Assert.Contains("same field for selectors 0 and 1", temperature.Limits);
        Assert.Equal(new[] { "0", "1", "2", "3" }, variants.Where(entry => entry.Selector is not null)
            .Select(entry => entry.Selector));
        foreach (var variant in variants)
        {
            var operation = Assert.Single(CommandReference.Search(variant.RequestPattern));
            Assert.Equal(operation, variant with { ExactRequest = null, Selector = null, Evidence = operation.Evidence });
        }
        Assert.Empty(CommandReference.Search("nonexistentxyz"));
        Assert.Contains("depends on arguments", CommandReference.Meaning("consolefeatures ver=2 type=15 params=unknown"));
    }

    [Fact]
    public void BrowseShowsOneEntryPerOperationAndKeepsHistoricalSearchAliases()
    {
        var catalog = CommandReference.Search("");
        Assert.Equal(84, catalog.Count);
        Assert.Equal(21, CommandReference.Search("consolefeatures").Count);
        Assert.Equal("getmem", Assert.Single(CommandReference.Search("getmem E-033 ??")).Verb);
        Assert.Equal("sendfile", Assert.Single(CommandReference.Search("sendfile E-045")).Verb);
        Assert.All(catalog, entry =>
        {
            Assert.Null(entry.ExactRequest);
            Assert.NotEmpty(entry.Source);
            Assert.DoesNotContain("simulator", entry.Describe(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("E-0", entry.Describe());
        });
    }
}
