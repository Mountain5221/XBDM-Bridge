namespace XbdmBridge.Server;

/// <summary>Reviewed explanatory metadata only; never used to select or generate a reply.</summary>
public sealed record CommandExplanation(string Verb, string Meaning, string Arguments,
    string Reply, string Limits, string Evidence)
{
    public string? ExactRequest { get; init; }
    public string Key => ExactRequest is null ? Verb : Verb + " · " + Meaning;
    public string Describe() => $"{Meaning}\nArguments: {Arguments}\nExpected shape: {Reply}\nLimits: {Limits}\nEvidence: {Evidence} (repository docs/PROTOCOL_EVIDENCE.md)." +
        (ExactRequest is null ? "" : "\nReviewed exact request: " + ExactRequest);
}

public static class CommandReference
{
    private static readonly CommandExplanation[] Entries =
    [
        new("dmversion", "Ask for the debug monitor version", "None for query", "200 with version text", "Simulator returns fictional identity.", "E-025"),
        new("dbgname", "Ask for the console name", "None for query; other forms not covered here", "200 with name", "Simulator implements query, not name changes.", "E-025"),
        new("consoletype", "Ask what kind of console this is", "None", "200 with a type name such as devkit, testkit or reviewerkit", "Modified consoles can report any type. The reply does not prove the hardware.", "E-2026-12-24-devkit"),
        new("altaddr", "Ask for the console's game (title) network address", "None", "200 with addr = 32-bit IPv4 address, or error", "Development kits have separate debug and game addresses. Debug tools connect to the debug address, not this one.", "E-2026-12-24-devkit"),
        new("systime", "Ask for console system time", "None", "200 with high and low 32-bit clock fields, or error on hardware", "Simulator returns a deterministic listener-local value.", "E-2026-12-04-clock"),
        new("setsystime", "Set the console system time", "clockhi and clocklo = unsigned 32-bit values", "200 on accepted request; error for malformed arguments", "Simulator changes only its fictional clock; restart resets it. No host time changes.", "E-2026-12-04-clock"),
        new("drivelist", "List available storage drives", "None", "202 multiline list", "Simulator drives are fictional.", "E-026"),
        new("modules", "List loaded programs and libraries", "None", "202 multiline list with names and ranges", "Simulator module addresses describe its fictional map.", "E-026, E-034"),
        new("getmem", "Read bytes from memory", "addr = starting address; length = byte count", "202 text rows; ?? marks unreadable bytes", "Built-in simulator limit 4 KiB. A request is not proof of a read.", "E-033"),
        new("getmemex", "Read memory in binary chunks", "addr = starting address; length = byte count", "203 followed by command-specific chunk framing", "Built-in simulator limit 128 KiB; unreadable addresses can end the read.", "E-033"),
        new("setmem", "Request a memory change", "addr = starting address; data = hexadecimal bytes", "200 with count on supported successful write, or error", "Opt-in fictional scratch page and bounded sparse data region, up to 64 bytes. Verify by readback; restart resets state.", "E-043, E-044"),
        new("dirlist", "List files in a directory", "name = console directory path", "202 multiline list", "Virtual paths are not host paths.", "E-027"),
        new("getfileattributes", "Ask for file size and attributes", "name = console path", "202 multiline attributes or error", "Metadata is not file contents.", "E-027"),
        new("drivefreespace", "Ask how much storage is available", "name = console drive/directory", "202 multiline capacity fields", "Simulator capacity is fictional.", "E-027"),
        new("getfile", "Request a file download", "name = console path", "203, length prefix and payload", "Check retained length and outcome; a status alone is not proof of a complete file.", "E-028"),
        new("sendfile", "Request a file upload", "name = console path; length = declared bytes", "204 readiness, incoming bytes, terminal status", "Readiness is not completion. Simulator writes require core and disk recording opt-in.", "E-045"),
        new("rename", "Request a file rename", "name = original console path; newname = destination console path", "Simulator returns 200 or error", "Only existing overlay files on the same virtual drive; no overwrite of another file or seed data. Retained evidence stays unchanged.", "E-2026-12-04-rename"),
        new("delete", "Request removal of a file", "name = console path", "Simulator returns 200 or error", "Only virtual overlay files can be deleted in simulator; retained evidence is separate.", "Historical simulator implementation"),
        new("stop", "Request execution to pause", "None", "Single status", "Simulator changes a fictional flag, not real execution.", "E-037"),
        new("go", "Request execution to resume", "None", "Single status", "Simulator changes a fictional flag.", "E-037"),
        new("getexecstate", "Ask whether execution is paused or running", "None", "Status with state", "Simulator state is fictional.", "E-037"),
        new("threads", "List threads", "See reviewed command contract", "202 multiline list", "Simulator exposes fictional threads.", "E-039"),
        new("threadinfo", "Ask for information about a thread", "Thread identifier", "202 multiline information", "Simulator information is fictional.", "E-039"),
        new("getcontext", "Read supported thread register groups", "Thread identifier and register group", "See scalar register contract", "Vector contexts and register editing are unsupported.", "E-040, E-041"),
        new("screenshot", "Request an image of the screen", "None for built-in request", "203 with command-specific metadata and payload", "Simulator returns a generated test image, not real video.", "E-031, E-032"),
        new("bye", "Request closure of the connection", "None", "Status followed by closure", "Check recorded close event.", "E-031"),
        new("consolefeatures", "Extension request; exact purpose depends on arguments", "Extension-specific fields; not decoded here", "Unknown for an arbitrary request", "Some reviewed fixtures exist; do not infer a specific function from the verb.", "E-012–E-022")
    ];
    private static readonly Dictionary<string, CommandExplanation> ByVerb =
        Entries.ToDictionary(entry => entry.Verb, StringComparer.OrdinalIgnoreCase);

    // Reviewed exact fixture strings only; no general extension dispatch or RPC inference.
    private static CommandExplanation Variant(string exact, string meaning, string reply, string limits, string evidence) =>
        new("consolefeatures", meaning, "Reviewed exact argument pattern only", "Reviewed synthetic 200 response: " + reply, limits, evidence)
        { ExactRequest = exact };

    private static readonly CommandExplanation[] Variants =
    [
        Variant("consolefeatures ver=2 type=10 params=\"A\\0\\A\\0\\\"", "Request CPU-key information", "32 hexadecimal characters", "Sensitive on real hardware; do not share real keys. Simulator values are fictional.", "E-017, E-021"),
        Variant("consolefeatures ver=2 type=17 params=\"A\\0\\A\\0\\\"", "Request motherboard type", "Motherboard name", "Synthetic display observed; hardware identity not verified.", "E-018, E-019, E-021"),
        Variant("consolefeatures ver=2 type=13 params=\"A\\0\\A\\0\\\"", "Request kernel build number", "Decimal build", "Synthetic display observed; hardware value not verified.", "E-019, E-021"),
        Variant("consolefeatures ver=2 type=15 params=\"A\\0\\A\\1\\1\\0\\\"", "Request processor temperature", "Hexadecimal integer", "Client selector label; actual hardware sensor mapping not established.", "E-020, E-021"),
        Variant("consolefeatures ver=2 type=15 params=\"A\\0\\A\\1\\1\\1\\\"", "Request graphics temperature", "Hexadecimal integer", "Client selector label; actual hardware sensor mapping not established.", "E-020, E-021"),
        Variant("consolefeatures ver=2 type=15 params=\"A\\0\\A\\1\\1\\2\\\"", "Request memory (eDRAM) temperature", "Hexadecimal integer", "Client selector label; actual hardware sensor mapping not established.", "E-020, E-021"),
        Variant("consolefeatures ver=2 type=15 params=\"A\\0\\A\\1\\1\\3\\\"", "Request motherboard temperature", "Hexadecimal integer", "Client selector label; actual hardware sensor mapping not established.", "E-020, E-021"),
        Variant("consolefeatures ver=2 type=16 params=\"A\\0\\A\\0\\\"", "Request current title ID", "Hexadecimal integer", "Client acceptance of exact fixture observed; hardware identity not verified.", "E-021, E-022")
    ];
    private static readonly Dictionary<string, CommandExplanation> ByExact =
        Variants.ToDictionary(entry => entry.ExactRequest!, StringComparer.Ordinal);

    public static IReadOnlyList<CommandExplanation> All { get; } =
        Array.AsReadOnly(Entries.Concat(Variants).ToArray());

    public static IReadOnlyList<CommandExplanation> Search(string? query)
    {
        var words = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return All.Where(entry => words.All(word =>
            (entry.Key + "\n" + entry.Describe()).Contains(word, StringComparison.OrdinalIgnoreCase))).ToArray();
    }

    public static CommandExplanation? Find(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        if (ByExact.TryGetValue(line, out var variant)) return variant;
        var trimmed = line.AsSpan();
        while (!trimmed.IsEmpty && trimmed[0] is ' ' or '\t') trimmed = trimmed[1..];
        var split = trimmed.IndexOfAny(' ', '\t');
        var verb = split < 0 ? trimmed : trimmed[..split];
        return verb.Length <= 64 && ByVerb.TryGetValue(verb.ToString(), out var entry) ? entry : null;
    }

    public static CommandExplanation? FindForProxyRequest(string verb, string preview, int requestBytes)
    {
        // Request bytes include the CRLF. A shortened preview can only supply verb context.
        if (requestBytes == preview.Length + 2 && Find(preview) is { } entry &&
            entry.Verb.Equals(verb, StringComparison.OrdinalIgnoreCase))
            return entry;
        return ByVerb.GetValueOrDefault(verb);
    }

    public static string Meaning(string? line) => Find(line)?.Meaning ?? "Unknown command; inspect original evidence";
    public static string Explain(string? line) => Find(line)?.Describe() ??
        "Unknown command. No reviewed explanation here. Do not guess framing or success; inspect the exact request and response.";
}
