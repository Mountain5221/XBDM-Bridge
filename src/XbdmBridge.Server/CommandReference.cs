namespace XbdmBridge.Server;

/// <summary>Reviewed explanatory metadata only; never used to select or generate a reply.</summary>
public sealed record CommandExplanation(string Verb, string Meaning, string Arguments,
    string Reply, string Limits, string Evidence)
{
    public string? ExactRequest { get; init; }
    public string? RequestPattern { get; init; }
    public string? Selector { get; init; }
    public string Source { get; init; } = "";
    public string Family => RequestPattern is not null ? "JRPC2" : Verb == "rpc" ? "XDRPC" : "XBDM";
    public string MatchLabel => ExactRequest is not null ? "Exact reviewed pattern" :
        RequestPattern is not null ? "Reviewed request shape" : "Verb reference";
    public string Key => RequestPattern is null ? Verb : Verb + " · " + RequestPattern +
        (Selector is null ? "" : " · selector " + Selector) + (ExactRequest is null ? "" : " · exact");

    public string Describe() => $"Purpose: {Meaning}\nRequest: {Arguments}\nReply: {Reply}\nWhat to check: {Limits}\nSources: {Source}" +
        (RequestPattern is null ? "" : "\nReviewed request shape: " + RequestPattern) +
        (Selector is null ? "" : "\nSensor selector: " + Selector) +
        (ExactRequest is null ? "" : "\nReviewed exact request: " + ExactRequest);
}

public static class CommandReference
{
    private static readonly CommandExplanation[] Entries =
    [
        new("dmversion", "Read the debug monitor version",
            "None",
            "200 with a version string",
            "This build returns a fixed string. Compare systeminfo for kernel versions.",
            "E-025") { Source = "XBDM · HrGetDebuggerVersion" },
        new("dbgname", "Read or change the console's debug name",
            "Omit name to query it. Supply name to change it.",
            "200 with the current name for a query, or an acknowledgment for a change",
            "The handler marks a changed name for saving. Compare with a later bare query.",
            "E-025") { Source = "XBDM · HrDbgName" },
        new("consoletype", "Ask what kind of console the monitor reports",
            "None",
            "200 with devkit, testkit or reviewerkit",
            "This build derives the category from console color flags. JRPC2 type 17 reports a motherboard family instead.",
            "E-2026-12-24-devkit") { Source = "XBDM · HrGetConsoleType" },
        new("altaddr", "Get the game (title) network address",
            "None",
            "200 with addr as eight hexadecimal digits, or an error",
            "The title address can be pending or unavailable. On a development kit, debug tools use the separate debug address.",
            "E-2026-12-24-devkit") { Source = "XBDM · HrGetAltAddr" },
        new("systime", "Read the console clock",
            "None",
            "200 with high and low 32-bit fields, or a clock-unset error",
            "The corresponding setter uses clockhi and clocklo.",
            "E-2026-12-04-clock") { Source = "XBDM · HrGetSystemTime" },
        new("setsystime", "Set the console clock",
            "clockhi and clocklo give the high and low 32-bit parts",
            "200 after the update attempt, or an error for missing fields",
            "Compare the high and low fields in a later systime reply.",
            "E-2026-12-04-clock") { Source = "XBDM · HrSetSystemTime" },
        new("drivelist", "List visible drives",
            "None",
            "202 with drivename entries",
            "Compare the current drive map and session before interpreting a missing drive.",
            "E-026") { Source = "XBDM · HrGetDriveList" },
        new("modules", "List loaded programs and libraries",
            "None",
            "202 with module names, base addresses, sizes, checksums and timestamps",
            "Use the ranges recorded in this session when interpreting an address.",
            "E-026, E-034") { Source = "XBDM · HrGetModules" },
        new("getmem", "Read memory as hexadecimal text",
            "addr gives the starting address. length gives the byte count.",
            "202 with up to 64 bytes per row in this build. Each ?? marks one unreadable byte.",
            "Count byte pairs and unreadable positions against the requested length. The row width is a formatting limit.",
            "E-033") { Source = "XBDM · HrGetMemory" },
        new("getmemex", "Read memory in binary chunks",
            "addr gives the starting address. length gives the byte count.",
            "203 with two-byte little-endian chunk headers. The high bit marks the final chunk and the remaining bits give its size.",
            "Bridge accepts up to 1,024 bytes per chunk. An unreadable address can end the read early. Compare the total with length.",
            "E-033") { Source = "XBDM · HrGetMemoryEx" },
        new("setmem", "Request a memory change",
            "addr gives the starting address. data contains hexadecimal byte pairs.",
            "200 with a byte count, or an error that can include a partial count",
            "A failure can follow earlier writes. Compare the count with the requested bytes and any later readback.",
            "E-043, E-044") { Source = "XBDM · HrSetMemory" },
        new("dirlist", "List directory entries",
            "name gives the console directory",
            "202 with names, size and timestamp halves, and directory, readonly or hidden flags",
            "Look for the terminating period to distinguish an empty directory from an interrupted listing.",
            "E-027") { Source = "XBDM · HrGetDirList" },
        new("getfileattributes", "Read file size, timestamps and flags",
            "name gives the console path",
            "202 with size, creation and change times in high and low halves, plus flags",
            "Compare with dirlist for the same path and time.",
            "E-027") { Source = "XBDM · HrGetFileAttr" },
        new("drivefreespace", "Read a volume's capacity and free space",
            "name gives a drive or directory",
            "202 with high and low halves for caller-available bytes, total bytes and total free bytes",
            "Check the body for an error. Space available to the caller can differ from total free space.",
            "E-027") { Source = "XBDM · HrGetDriveFreeSpace" },
        new("getfile", "Download a file from the console",
            "name gives the console path",
            "203 with a four-byte little-endian length followed by the file bytes",
            "Compare the length, payload and saved copy. This handler can zero-fill failed reads. JRPC2 and XDRPC can deny selected downloads.",
            "E-028, JRPC2-v2") { Source = "XBDM · HrGetFile / JRPC2" },
        new("sendfile", "Upload a file to the console",
            "name gives the destination. length gives the byte count.",
            "204 readiness, client bytes and a terminal status",
            "This handler can overwrite the destination and set its length before 204. Even a partial upload can change the file. Compare length, recorded bytes and final status.",
            "E-045") { Source = "XBDM · HrSendFile" },
        new("rename", "Rename a file or directory",
            "name gives the original path. newname gives the destination.",
            "200 or error",
            "This build disables replacement and can require a copy across devices. Check both paths in later listings.",
            "E-2026-12-04-rename") { Source = "XBDM · HrRenameFile" },
        new("delete", "Remove a file or directory",
            "name gives the console path. dir selects a directory.",
            "200 or error",
            "Check the final status and later directory listing. Local saved copies have their own lifetime.",
            "XBDM-63") { Source = "XBDM · HrDelete" },
        new("stop", "Pause global execution",
            "None",
            "Status or error",
            "Check getexecstate for stop. Suspend targets one thread instead.",
            "E-037") { Source = "XBDM · HrStop" },
        new("go", "Resume global execution",
            "None",
            "Status or error",
            "Check getexecstate for start. Compare with continue for a single stopped thread.",
            "E-037") { Source = "XBDM · HrGo" },
        new("getexecstate", "Read the execution state",
            "None",
            "200 with start, stop, pending, reboot, pending_title or reboot_title",
            "Distinguish running and stopped states from startup and reboot transitions. Preserve unfamiliar values.",
            "E-037") { Source = "XBDM · HrGetExecState" },
        new("threads", "List thread IDs in decimal",
            "None",
            "202 with one decimal ID per line in this build",
            "Compare threadex for hexadecimal IDs and threadinfo for details.",
            "E-039") { Source = "XBDM · HrListThreads" },
        new("threadinfo", "Read information about one thread",
            "thread identifies the thread",
            "202 with suspend count, priority, start address, stack bounds, processor and last error",
            "nameaddr and namelen describe the location and length of the name. Check suspend after resume.",
            "E-039") { Source = "XBDM · HrGetThreadInfo" },
        new("getcontext", "Read thread registers",
            "thread and group flags control, int, fp, vr or full",
            "202 with named register values. The formatter supports 32-bit, 64-bit and four-word forms.",
            "Check the groups the monitor actually returned. Missing registers have unknown values.",
            "E-040, E-041") { Source = "XBDM · HrGetContext" },
        new("screenshot", "Capture the screen framebuffer",
            "None",
            "203 with a metadata line and framebuffer bytes. Look for pitch, width, height, format and framebuffersize.",
            "Bridge uses the declared framebuffersize. This monitor can pause execution during capture.",
            "E-031, E-032") { Source = "XBDM · HrScreenshot" },
        new("bye", "Close the connection",
            "None",
            "200 with bye in this build",
            "Check for a recorded close after the reply.",
            "E-031") { Source = "XBDM · HrEndConversation" },
        new("break", "Manage breakpoints or break immediately",
            "now, start, clearall, or an address with optional clear. Data breakpoints use read, write, readwrite or execute with size.",
            "Status or error",
            "Look for a later stop event to identify a hit. An initial break can fail when execution is already underway.",
            "XBDM-63") { Source = "XBDM · HrBreak" },
        new("continue", "Continue a stopped thread",
            "thread identifies the thread. The optional exception flag affects exception handling.",
            "Status or error",
            "Compare with isstopped. Use resume to reduce a thread's suspend count.",
            "XBDM-63") { Source = "XBDM · HrContinueThread" },
        new("debugger", "Attach or detach a debugger",
            "connect or disconnect, with optional port, name, user and override fields",
            "Status or error, including already exists on an attachment conflict",
            "Check isdebugger for the reported attachment. A disconnect can fail if the port differs.",
            "XBDM-63") { Source = "XBDM · HrAttachDebugger" },
        new("drivemap", "Change the visible drive map",
            "The internal flag selects the internal map. Omitting it clears that setting in this build.",
            "Status",
            "Compare subsequent drivelist replies.",
            "XBDM-63") { Source = "XBDM · HrDrivemap" },
        new("dumpmode", "Configure crash dumps",
            "smart, enabled or disabled",
            "Status, with the selected mode when recognized",
            "This handler can return success without changing the mode if it recognizes no flag. Check the echoed name.",
            "XBDM-63") { Source = "XBDM · HrSetDumpMode" },
        new("dvdeject", "Request a DVD tray change",
            "Optional eject value. The default is 1 in this build.",
            "Status",
            "Check the physical tray separately from the acknowledgment.",
            "XBDM-63") { Source = "XBDM · HrDvdEject" },
        new("getconsoleid", "Read the reported console identifier",
            "None",
            "200 with consoleid, or an error",
            "Treat the identifier as private. Its meaning depends on the implementation.",
            "XBDM-63") { Source = "XBDM · HrGetConsoleId" },
        new("getcpukey", "Request CPU-key information from XBDM",
            "None",
            "200 with 32 hexadecimal characters, or an error",
            "Keep the reply private. JRPC2 has a separate query under consolefeatures type 10.",
            "XBDM-63") { Source = "XBDM · HrGetCpuKey" },
        new("getpid", "Read the debug process identifier",
            "None",
            "200 with pid, or an error while execution is pending",
            "The monitor generates its own identifier. Compare it within the same session.",
            "XBDM-63") { Source = "XBDM · HrGetProcessId" },
        new("help", "List commands exposed by the monitor",
            "None",
            "202 with command names",
            "Compare the list with the catalog. Plugins can replace handlers behind existing names.",
            "XBDM-63") { Source = "XBDM · HrHelp" },
        new("hwinfo", "Read hardware details",
            "None",
            "Success status with separate lines for flags, processor count, bridge revision and reserved bytes",
            "Inspect Raw events if the transaction ends at the first line. Embedded line breaks can interrupt decoding.",
            "XBDM-63") { Source = "XBDM · HrHwInfo" },
        new("isdebugger", "Check debugger attachment",
            "None",
            "Status, possibly with name and user details",
            "An already-exists error can mean a debugger is attached. Compare with debugger requests.",
            "XBDM-63") { Source = "XBDM · HrIsDebuggerAttached" },
        new("isstopped", "Check why a thread stopped",
            "thread identifies the thread",
            "Status with a stop reason, such as an assertion or debug output, or an error",
            "Compare later queries for the same thread.",
            "XBDM-63") { Source = "XBDM · HrIsThreadStopped" },
        new("khoungdm", "Request a fatal error display",
            "None in this build",
            "The connection may end before a reply",
            "This disruptive, build-specific handler requests fatal error 69.",
            "XBDM-63") { Source = "XBDM · HrKhoungDm" },
        new("magicboot", "Request a reboot or title launch",
            "wait, stop or cold flags, with optional title, directory and cmdline",
            "Status or connection closure",
            "This build can acknowledge before reboot or return success after path resolution fails. Check the next connection and title.",
            "XBDM-63") { Source = "XBDM · HrMagicReboot" },
        new("mkdir", "Create a directory",
            "name gives the console path",
            "Status or error, including already exists",
            "Compare with a later dirlist of the parent directory.",
            "XBDM-63") { Source = "XBDM · HrCreateDirectory" },
        new("modsections", "List sections of a loaded module",
            "name identifies the module",
            "202 with section names, bases, sizes, indices and flags, or an error",
            "Compare individual section ranges with the full range from modules.",
            "XBDM-63") { Source = "XBDM · HrListModuleSections" },
        new("nostopon", "Disable selected debugger stop conditions",
            "all or selected flags fce, debugstr, createthread, stacktrace and modload",
            "Status or error",
            "Compare with stopon. A stopped thread needs a separate continuation.",
            "XBDM-63") { Source = "XBDM · HrNoStopOn" },
        new("notify", "Request a notification channel",
            "reconnectport gives the port in this build",
            "The handler converts the connection and returns a status. Bridge recognizes 205 as a notification transition.",
            "Look for notifications on this connection or a separate channel outside the capture.",
            "XBDM-63") { Source = "XBDM · HrNotify" },
        new("notifyat", "Drop an existing notification channel",
            "The reviewed handler requires port and drop.",
            "Status or error",
            "Match the port with the earlier notification setup.",
            "XBDM-63") { Source = "XBDM · HrNotifyAt" },
        new("objlist", "Request an object listing",
            "None",
            "Status",
            "The reviewed build acknowledges the request with the listing code disabled. An empty response leaves the object count unknown.",
            "XBDM-63") { Source = "XBDM · HrObjList" },
        new("resume", "Resume a suspended thread",
            "thread identifies the thread",
            "Status or error",
            "Check the suspend count in threadinfo. A thread can remain suspended after one resume.",
            "XBDM-63") { Source = "XBDM · HrResumeThread" },
        new("sendvfile", "Upload several files",
            "count gives the file count, followed by a binary exchange",
            "204 readiness followed by transfer data and a result",
            "Bridge stops decoding this framing. Inspect Raw events for the recorded bytes. Individual file retention applies to single-file transfers.",
            "XBDM-63") { Source = "XBDM · HrSendVolumeFile" },
        new("setcolor", "Change the reported console color",
            "name selects the color",
            "Status",
            "Compare consoletype and consolefeatures. This build uses the setting for both reports.",
            "XBDM-63") { Source = "XBDM · HrSetColor" },
        new("setcontext", "Change thread registers",
            "thread and named register values",
            "Status or error",
            "The handler parses scalar and vector values. Availability depends on the build. Compare with a later getcontext.",
            "XBDM-63") { Source = "XBDM · HrSetContext" },
        new("setfileattributes", "Change file flags or timestamps",
            "name, readonly, hidden, createhi, createlo, changehi and changelo",
            "Status or error",
            "Compare getfileattributes before and after the request.",
            "XBDM-63") { Source = "XBDM · HrSetFileAttr" },
        new("shutdown", "Request console shutdown",
            "None",
            "The connection may close before a final status",
            "A disconnect alone leaves the power state unknown.",
            "XBDM-63") { Source = "XBDM · HrShutdown" },
        new("spew", "Send text to debug output",
            "Request text",
            "Status",
            "The handler prints the command text. Keep private messages out of shared logs.",
            "XBDM-63") { Source = "XBDM · HrSpew" },
        new("stopon", "Enable selected debugger stop conditions",
            "all or flags fce, debugstr, createthread, stacktrace and modload",
            "Status or error",
            "These conditions cover exceptions, debug output, thread creation, stack traces and module loads. Compare with nostopon.",
            "XBDM-63") { Source = "XBDM · HrStopOn" },
        new("suspend", "Suspend one thread",
            "thread identifies the thread",
            "Status or error",
            "Compare the suspend count in threadinfo with later resume requests.",
            "XBDM-63") { Source = "XBDM · HrSuspendThread" },
        new("systeminfo", "Read system configuration",
            "None",
            "202 with system family, base kernel, running kernel and XDK versions in this build",
            "Compare the monitor version separately using dmversion.",
            "XBDM-63") { Source = "XBDM · HrGetSystemInfo" },
        new("threadex", "List thread IDs in hexadecimal",
            "None",
            "202 with eight hexadecimal digits per ID",
            "Compare the decimal IDs in threads.",
            "XBDM-63") { Source = "XBDM · HrListThreadsEx" },
        new("walkmem", "List mapped virtual memory ranges",
            "None",
            "202 with base, size, protect and phys fields",
            "Compare the requested address with the recorded range and protections. Check the actual read separately.",
            "XBDM-63") { Source = "XBDM · HrWalkMemory" },
        new("whomadethis", "Read the monitor's author credit",
            "None",
            "200 with attribution text",
            "Treat the credit as a build-specific string.",
            "XBDM-63") { Source = "XBDM · HrWhoMadeThis" },
        new("xbeinfo", "Read executable information",
            "running selects the current title. A named executable uses name and optional ondiskonly.",
            "202 with timestamp and checksum, or an error",
            "The legacy verb also covers Xbox 360 titles. Check which executable the request selected.",
            "XBDM-63") { Source = "XBDM · HrGetXbeInfo" },
        new("xexfield", "Read an executable header field",
            "module and field. This build checks for field 0x00010100.",
            "202 with a four-byte field value, or an error for an unsupported or absent field",
            "Check the module and field identifier. Other builds can support different fields.",
            "XBDM-63") { Source = "XBDM · HrGetXexField" },
        new("consolefeatures", "Query XBDM capabilities or use an extension. The meaning depends on arguments.",
            "A bare query asks for native capabilities. JRPC2 uses ver, type and params for operations, or buf_addr to poll a result.",
            "The bare query returns 200 with DEBUGGING and sometimes 1GB_RAM. Extension replies depend on the operation.",
            "The monitor's color setting affects the RAM flag. A bare query can reach the native handler with JRPC2 installed. Unrecognized arguments leave the operation uncertain.",
            "XBDM-63, JRPC2-v2, E-012–E-022") { Source = "XBDM · HrGetConsoleFeatures / JRPC2" },
        new("rpc", "Request an XDRPC remote procedure call",
            "version 4, system or title context and buf_size. processor and thread are optional.",
            "A 200 can contain a version error. A 204 with buf_addr can precede binary input and a 203 binary reply.",
            "Inspect Raw events when Bridge stops at unsupported framing. JRPC2 uses consolefeatures for calls and pending-result checks.",
            "XDRPC-v4") { Source = "XDRPC" },
    ];
    private static readonly Dictionary<string, CommandExplanation> ByVerb =
        Entries.ToDictionary(entry => entry.Verb, StringComparer.OrdinalIgnoreCase);

    // Exact requests retain their original search aliases and share the operation's explanation.
    private static CommandExplanation Variant(string exact, string evidence)
    {
        var operation = Jrpc2Reference.Find(XbdmArguments.SplitCommand(exact).Arguments)
            ?? throw new InvalidOperationException("Unrecognized JRPC2 reference request.");
        return operation with { ExactRequest = exact, Evidence = evidence };
    }

    private static readonly CommandExplanation[] Variants =
    [
        Variant("consolefeatures ver=2 type=10 params=\"A\\0\\A\\0\\\"", "E-017, E-021"),
        Variant("consolefeatures ver=2 type=17 params=\"A\\0\\A\\0\\\"", "E-018, E-019, E-021"),
        Variant("consolefeatures ver=2 type=13 params=\"A\\0\\A\\0\\\"", "E-019, E-021"),
        Variant("consolefeatures ver=2 type=15 params=\"A\\0\\A\\1\\1\\0\\\"", "E-020, E-021"),
        Variant("consolefeatures ver=2 type=15 params=\"A\\0\\A\\1\\1\\1\\\"", "E-020, E-021"),
        Variant("consolefeatures ver=2 type=15 params=\"A\\0\\A\\1\\1\\2\\\"", "E-020, E-021"),
        Variant("consolefeatures ver=2 type=15 params=\"A\\0\\A\\1\\1\\3\\\"", "E-020, E-021"),
        Variant("consolefeatures ver=2 type=16 params=\"A\\0\\A\\0\\\"", "E-021, E-022")
    ];
    private static readonly Dictionary<string, CommandExplanation> ByExact =
        Variants.ToDictionary(entry => entry.ExactRequest!, StringComparer.Ordinal);

    private static readonly IReadOnlyList<CommandExplanation> Catalog =
        Array.AsReadOnly(Entries.Concat(Jrpc2Reference.Entries).ToArray());

    public static IReadOnlyList<CommandExplanation> All { get; } =
        Array.AsReadOnly(Catalog.Concat(Variants).ToArray());

    public static IReadOnlyList<CommandExplanation> Search(string? query)
    {
        var words = (query ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return Catalog;
        if (words.Length == 1 && ByVerb.TryGetValue(words[0], out var verb))
            return Catalog.Where(entry => entry.Verb == verb.Verb).ToArray();
        return Catalog.Where(entry =>
        {
            // Search old evidence IDs and exact request text without duplicating the operation in the results.
            var aliases = entry.RequestPattern is null ? "" : string.Join(" ", Variants
                .Where(variant => variant.RequestPattern == entry.RequestPattern)
                .Select(variant => variant.Evidence + " " + variant.ExactRequest));
            var text = $"{entry.Key} {entry.Describe()} {entry.Evidence} {aliases}";
            return words.All(word => word.StartsWith("type=", StringComparison.OrdinalIgnoreCase) && word.Length > 5
                ? entry.RequestPattern?.EndsWith(" " + word, StringComparison.OrdinalIgnoreCase) == true
                : text.Contains(word, StringComparison.OrdinalIgnoreCase));
        }).ToArray();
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

    public static string Meaning(string? line) => Find(line)?.Meaning ?? "Unknown command; inspect source events";
    public static string Explain(string? line) => Find(line)?.Describe() ??
        "Unknown command. Inspect the original request and response in Raw events.";
}
