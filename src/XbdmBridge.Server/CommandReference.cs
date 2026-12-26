namespace XbdmBridge.Server;

/// <summary>Reviewed explanatory metadata only; never used to select or generate a reply.</summary>
public sealed record CommandExplanation(string Verb, string Meaning, string Arguments,
    string Reply, string Limits, string Evidence)
{
    public string? ExactRequest { get; init; }
    public string? RequestPattern { get; init; }
    public string MatchLabel => ExactRequest is not null ? "Exact reviewed pattern" :
        RequestPattern is not null ? "Reviewed request shape" : "Verb reference";
    public string Key => RequestPattern is not null ? Verb + " · " + RequestPattern :
        ExactRequest is null ? Verb : Verb + " · " + Meaning;
    public string Describe() => $"{Meaning}\nArguments: {Arguments}\nExpected shape: {Reply}\nLimits: {Limits}\nEvidence: {Evidence} (repository docs/PROTOCOL_EVIDENCE.md)." +
        (RequestPattern is null ? "" : "\nReviewed request shape: " + RequestPattern) +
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
        new("getfile", "Request a file download", "name = console path", "203, length prefix and payload",
            "Check retained length and outcome. JRPC2 and XDRPC can intercept this request and deny selected downloads.", "E-028, JRPC2-v2"),
        new("sendfile", "Request a file upload", "name = console path; length = declared bytes", "204 readiness, incoming bytes, terminal status", "Readiness is not completion. Simulator writes require core and disk recording opt-in.", "E-045"),
        new("rename", "Request a file rename", "name = original console path; newname = destination console path", "Simulator returns 200 or error", "Only existing overlay files on the same virtual drive; no overwrite of another file or seed data. Retained evidence stays unchanged.", "E-2026-12-04-rename"),
        new("delete", "Request removal of a file or directory", "name = console path; dir marks a directory",
            "200 or error", "The historical simulator handled virtual overlay files. Saved copies remain separate from the console path.",
            "XBDM-63, Historical simulator implementation"),
        new("stop", "Request execution to pause", "None", "Single status", "Simulator changes a fictional flag, not real execution.", "E-037"),
        new("go", "Request execution to resume", "None", "Single status", "Simulator changes a fictional flag.", "E-037"),
        new("getexecstate", "Ask whether execution is paused or running", "None", "Status with state", "Simulator state is fictional.", "E-037"),
        new("threads", "List threads", "See reviewed command contract", "202 multiline list", "Simulator exposes fictional threads.", "E-039"),
        new("threadinfo", "Ask for information about a thread", "Thread identifier", "202 multiline information", "Simulator information is fictional.", "E-039"),
        new("getcontext", "Read supported thread register groups", "Thread identifier and register group", "See scalar register contract", "Vector contexts and register editing are unsupported.", "E-040, E-041"),
        new("screenshot", "Request an image of the screen", "None for built-in request", "203 with command-specific metadata and payload", "Simulator returns a generated test image, not real video.", "E-031, E-032"),
        new("bye", "Request closure of the connection", "None", "Status followed by closure", "Check recorded close event.", "E-031"),
        new("break", "Manage breakpoints or request an immediate break", "Execution or data breakpoint options, a clear request, or an immediate break",
            "Status or error", "A reply alone does not show that a breakpoint fired.", "XBDM-63"),
        new("continue", "Continue a stopped thread", "Thread ID and optional exception flag",
            "Status or error", "The exception flag affects how the stop is handled.", "XBDM-63"),
        new("debugger", "Attach or detach a debugger", "Connect or disconnect, with optional port, name, user and override fields",
            "Status or error", "Debugger state can change independently of this connection.", "XBDM-63"),
        new("drivemap", "Change visibility of internal drives", "The internal flag selects the internal drive map",
            "Status", "The visible drive list depends on the monitor configuration.", "XBDM-63"),
        new("dumpmode", "Change crash dump settings", "Mode flag such as smart, enabled or disabled",
            "Status, sometimes with a mode name", "A successful reply alone does not establish a new setting.", "XBDM-63"),
        new("dvdeject", "Request a DVD tray change", "Optional eject setting",
            "Status", "A reply cannot confirm physical tray movement.", "XBDM-63"),
        new("getconsoleid", "Ask for the console identifier", "None",
            "200 with consoleid or an error", "Treat identifiers as private. A reported ID may be synthetic.", "XBDM-63"),
        new("getcpukey", "Request CPU-key information from XBDM", "None",
            "200 with hexadecimal text or an error", "Sensitive data. Keep the reply private. JRPC2 has a separate query under consolefeatures.", "XBDM-63"),
        new("getpid", "Ask for the debug process identifier", "None",
            "200 with pid or an error", "The monitor can supply its own identifier.", "XBDM-63"),
        new("help", "List command names exposed by the monitor", "None",
            "202 multiline list", "Plugins can replace handlers. The list depends on the build.", "XBDM-63"),
        new("hwinfo", "Ask for hardware details", "None",
            "Status with hardware text, potentially spanning several lines", "The reviewed handler returns success with embedded line breaks. Inspect raw events for the full text.", "XBDM-63"),
        new("isdebugger", "Check debugger attachment", "None",
            "Status, possibly with debugger details", "The reviewed monitor can report an attached debugger through an already-exists error.", "XBDM-63"),
        new("isstopped", "Check why a thread stopped", "Thread ID",
            "Status with a stop reason or an error", "This describes one thread at the time of the reply.", "XBDM-63"),
        new("khoungdm", "Request a fatal error display", "None in the reviewed build",
            "The connection may end without a reply", "Build-specific and disruptive. The handler requests fatal error 69.", "XBDM-63"),
        new("magicboot", "Request a reboot or title launch", "Boot flags, optional title, directory and command line",
            "Status or connection closure", "Check subsequent events for evidence of a restart.", "XBDM-63"),
        new("mkdir", "Request creation of a directory", "Name of the console directory",
            "Status or error", "The console path is evidence only.", "XBDM-63"),
        new("modsections", "List sections of a loaded module", "Module name",
            "202 multiline section list or an error", "The list describes the selected module at the time of the request.", "XBDM-63"),
        new("nostopon", "Disable selected debugger stop conditions", "Event flags or all",
            "Status or error", "Changes future stop behavior. It does not resume a stopped thread.", "XBDM-63"),
        new("notify", "Request a notification channel", "Reconnect port and build-specific flags",
            "Status or a 205 notification transition", "A separate connection can carry notifications outside the bridge.", "XBDM-63"),
        new("notifyat", "Manage a notification connection", "Port and drop flag in the reviewed handler",
            "Status or error", "The reviewed build supports dropping an existing channel.", "XBDM-63"),
        new("objlist", "Request an object listing", "None",
            "Status", "The reviewed handler returns success with the listing code disabled.", "XBDM-63"),
        new("resume", "Resume a suspended thread", "Thread ID",
            "Status or error", "A thread can remain suspended after one resume request.", "XBDM-63"),
        new("sendvfile", "Request a multi-file upload", "File count and a binary transfer",
            "204 readiness followed by command-specific data and a result", "Bridge does not decode this framing or retain the individual files.", "XBDM-63"),
        new("setcolor", "Change the console color reported to tools", "Color name",
            "Status", "This is a monitor setting. It can affect reported capabilities.", "XBDM-63"),
        new("setcontext", "Request changes to a thread's registers", "Thread ID and named register values",
            "Status or error", "Register availability varies. Compare with a later context read.", "XBDM-63"),
        new("setfileattributes", "Request changes to file attributes or timestamps", "Console path and selected attribute or time fields",
            "Status or error", "Compare with a later attribute query.", "XBDM-63"),
        new("shutdown", "Request console shutdown", "None",
            "The connection may end without a final status", "A disconnect alone cannot establish why the console stopped responding.", "XBDM-63"),
        new("spew", "Send text to the debug output", "Request text",
            "Status", "The reviewed handler prints the request. Debug output can contain private information.", "XBDM-63"),
        new("stopon", "Enable selected debugger stop conditions", "Event flags or all",
            "Status or error", "This changes future stop behavior. It does not itself report a stop.", "XBDM-63"),
        new("suspend", "Suspend a thread", "Thread ID",
            "Status or error", "This targets one thread. Check its later state.", "XBDM-63"),
        new("systeminfo", "Ask for system configuration details", "None",
            "202 multiline system information", "Reported fields depend on the monitor build.", "XBDM-63"),
        new("threadex", "List thread IDs in extended format", "None",
            "202 multiline list of hexadecimal IDs", "The reviewed build formats IDs as eight hexadecimal digits per line.", "XBDM-63"),
        new("walkmem", "List mapped virtual memory ranges", "None",
            "202 multiline ranges with protection information", "A mapping alone does not establish that a read succeeded.", "XBDM-63"),
        new("whomadethis", "Ask for the monitor's author credit", "None",
            "200 with attribution text", "Build-specific text cannot authenticate a plugin.", "XBDM-63"),
        new("xbeinfo", "Ask for executable information", "Running title or named executable, with an optional on-disk flag",
            "202 multiline executable metadata or an error", "The historical verb name is also used for Xbox 360 titles.", "XBDM-63"),
        new("xexfield", "Ask for an executable header field", "Module name and field identifier",
            "202 multiline field information or an error", "Field support and returned values vary by build.", "XBDM-63"),
        new("consolefeatures", "Query XBDM capabilities or use an extension. The meaning depends on arguments.",
            "No arguments for the native query. JRPC2 and XDRPC also use this verb for versioned requests and result checks.",
            "The native query returns 200 with DEBUGGING and sometimes 1GB_RAM. Extension replies vary.",
            "A bare query can reach the original handler even with JRPC2 installed. An unfamiliar argument form identifies no specific operation.",
            "XBDM-63, JRPC2-v2, E-012–E-022"),
        new("rpc", "Request a remote procedure call through XDRPC",
            "The reviewed handler checks version 4, a system or title context and a buffer size. Processor and thread name are optional.",
            "204 with a buffer address can precede binary input and a 203 binary reply. A version error can appear in a 200 reply.",
            "Bridge stops decoding unsupported binary framing. The verb alone cannot establish the plugin, called function or result. JRPC2 uses consolefeatures.",
            "XDRPC-v4")
    ];
    private static readonly Dictionary<string, CommandExplanation> ByVerb =
        Entries.ToDictionary(entry => entry.Verb, StringComparer.OrdinalIgnoreCase);

    // Exact historical fixtures take precedence over source-backed request shapes.
    private static CommandExplanation Variant(string exact, string meaning, string reply, string limits, string evidence) =>
        new("consolefeatures", meaning, "Reviewed exact JRPC2 argument pattern only", "Reviewed synthetic 200 response: " + reply, limits, evidence)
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
        Array.AsReadOnly(Entries.Concat(Variants).Concat(Jrpc2Reference.Entries).ToArray());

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
        var (verb, arguments) = XbdmArguments.SplitCommand(line);
        if (verb.Length > 64 || !ByVerb.TryGetValue(verb, out var entry)) return null;
        return entry.Verb == "consolefeatures" && arguments.Length != 0
            ? Jrpc2Reference.Find(arguments) ?? entry
            : entry;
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
