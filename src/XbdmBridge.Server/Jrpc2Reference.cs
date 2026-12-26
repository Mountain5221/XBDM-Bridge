using System.Globalization;

namespace XbdmBridge.Server;

/// <summary>Offline request shapes found in the JRPC2 handler shared by XDRPC.
/// Matches describe the request only. They never validate a call or interpret its payload.</summary>
internal static class Jrpc2Reference
{
    private const string Evidence = "JRPC2-v2";
    private const string CallArguments = "The request identifies a function and carries encoded arguments. The type selects the result format.";
    private const string CallLimits = "A buffer address indicates a pending result. The return type alone cannot identify the function or prove it ran.";

    private static CommandExplanation Operation(int type, string meaning, string arguments, string reply, string limits) =>
        new("consolefeatures", meaning, arguments, reply, limits, Evidence)
        { RequestPattern = $"JRPC2 ver=2 type={type}" };

    private static CommandExplanation Call(int type, string result, string reply) =>
        Operation(type, "Request a remote call with " + result, CallArguments, reply, CallLimits);

    // The index is the request type, not an argument tag or a client-side enum.
    private static readonly CommandExplanation[] Operations =
    [
        Call(0, "no return value", "S_OK or a pending buffer address"),
        Call(1, "an integer result", "Hexadecimal integer or a pending buffer address"),
        Call(2, "a string result", "Text or a pending buffer address"),
        Call(3, "a floating-point result", "Decimal number or a pending buffer address"),
        Call(4, "a byte result", "Hexadecimal value or a pending buffer address"),
        Call(5, "an integer array result", "Comma-separated hexadecimal values or a pending buffer address"),
        Call(6, "a floating-point array result", "Comma-separated decimal values or a pending buffer address"),
        Call(7, "a byte array result", "Comma-separated byte values or a pending buffer address"),
        Call(8, "a 64-bit integer result", "Hexadecimal integer or a pending buffer address"),
        Operation(9, "Look up a function by module and ordinal", "Encoded module name and ordinal",
            "Hexadecimal address or an error", "The reviewed request handler uses type 9 for lookup. Some client enums also use 9 for a 64-bit array."),
        Operation(10, "Request CPU-key information", "No operation arguments",
            "32 hexadecimal characters or an error", "Sensitive on real hardware. Keep the reply private."),
        Operation(11, "Request console shutdown", "No operation arguments",
            "The connection may close without a reply", "A disconnect alone cannot establish shutdown."),
        Operation(12, "Request an on-screen notification", "Encoded message and notification icon",
            "S_OK or an error", "The message may be private. A reply cannot confirm that it appeared on screen."),
        Operation(13, "Request the kernel build number", "The reviewed clients use an empty argument list or a legacy count marker.",
            "Decimal build number", "The value describes the reported build."),
        Operation(14, "Request a change to the console LEDs", "Four encoded light settings",
            "S_OK or an error", "The reply cannot confirm the physical light state."),
        Operation(15, "Request a temperature reading", "One sensor selector",
            "Hexadecimal value", "Client labels and physical sensors can differ. The reviewed builds differ in this handler."),
        Operation(16, "Request the current title ID", "No operation arguments",
            "Hexadecimal title ID", "The reported title may change during a session."),
        Operation(17, "Request the motherboard type", "No operation arguments",
            "Board family name or an unknown result", "The native consoletype query describes the console category."),
        Operation(18, "Register a conditional memory update", "Encoded update and optional value and title conditions",
            "Acknowledgment or a limit error", "An acknowledgment describes registration. It cannot establish that the condition was met or that a write occurred.")
    ];

    private static readonly CommandExplanation FollowUp = new("consolefeatures", "Check a pending JRPC2 result",
        "A buffer address from an earlier response", "Another pending indication or the requested result",
        "Compare the preceding exchange on the same connection. The address alone cannot identify the original operation.", Evidence)
    { RequestPattern = "JRPC2 buf_addr" };

    internal static IEnumerable<CommandExplanation> Entries => Operations.Append(FollowUp);

    internal static CommandExplanation? Find(string arguments)
    {
        if (!XbdmArguments.TryParse(arguments, out var args)) return null;
        if (args.Count == 1 && args.TryGetUInt32("buf_addr", out var address) && address != 0)
            return FollowUp;
        if (!args.TryGetUInt32("ver", out var version) || version != 2 ||
            !args.TryGetUInt32("type", out var type) || type >= Operations.Length ||
            !args.IsQuoted("params") || !args.TryGetValue("params", out var parameters))
            return null;

        // A type number in arbitrary text or an incomplete envelope is insufficient.
        int fields = 3;
        if (type <= 8)
        {
            if (args.HasFlag("system")) fields++;
            if (args.HasFlag("VM")) fields++;
            if (args.TryGetUInt32("as", out _)) fields++;
            if (args.IsQuoted("module") && args.TryGetValue("module", out var module) &&
                module.Length > 0 && args.TryGetUInt32("ord", out _))
                fields += 2;
        }
        if (args.Count != fields || !MatchesParameters(type, parameters)) return null;
        return Operations[type];
    }

    private static bool MatchesParameters(uint type, string parameters)
    {
        // MemoryEngine360 sends this count marker without argument pairs for its build query.
        if (type == 13 && parameters == @"A\0\A\4\") return true;
        var parts = parameters.Split('\\');
        if (parts.Length < 5 || parts[0] != "A" || parts[2] != "A" || parts[^1].Length != 0 ||
            !uint.TryParse(parts[1], NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _) ||
            !int.TryParse(parts[3], NumberStyles.None, CultureInfo.InvariantCulture, out int count) ||
            count > 37 || parts.Length != 5 + 2 * count)
            return false;

        for (int i = 4; i < parts.Length - 1; i += 2)
            if (!IsArgument(parts[i], parts[i + 1])) return false;

        return type switch
        {
            <= 8 => true,
            9 or 12 => count == 2 && (parts[4].StartsWith("2/", StringComparison.Ordinal) ||
                parts[4].StartsWith("7/", StringComparison.Ordinal)) && parts[6] == "1",
            14 or 18 => count == (type == 14 ? 4 : 5) && AllIntegerTags(parts),
            15 => count == 1 && parts[4] == "1" && parts[5] is "0" or "1" or "2" or "3",
            _ => count == 0
        };
    }

    private static bool AllIntegerTags(string[] parts)
    {
        for (int i = 4; i < parts.Length - 1; i += 2)
            if (parts[i] != "1") return false;
        return true;
    }

    private static bool IsArgument(string tag, string value)
    {
        if (tag is "1" or "4" or "8")
            return long.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _) ||
                (value.StartsWith("0x", StringComparison.OrdinalIgnoreCase) &&
                 ulong.TryParse(value.AsSpan(2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out _));
        if (tag == "3")
            return double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number) &&
                double.IsFinite(number);
        return tag.Length > 2 && tag[0] is '2' or '5' or '6' or '7' or '9' && tag[1] == '/' &&
            int.TryParse(tag.AsSpan(2), NumberStyles.None, CultureInfo.InvariantCulture, out int size) &&
            value.Length % 2 == 0 && value.Length / 2 == size && value.All(char.IsAsciiHexDigit);
    }
}
