using System.Globalization;

namespace XbdmBridge.Server;

/// <summary>Offline request shapes found in the JRPC2 handler shared by XDRPC.
/// Matches describe the request only. They never validate a call or interpret its payload.</summary>
internal static class Jrpc2Reference
{
    private const string Evidence = "JRPC2-v2";
    private const string Source = "JRPC2";
    private const string CallArguments = "The request identifies a function and carries encoded arguments. The type selects the result format. Array calls use as for the element count.";
    private const string CallLimits = "A buf_addr reply means the result is pending. The return type alone cannot identify the function or prove it ran.";

    private static CommandExplanation Operation(int type, string meaning, string arguments, string reply, string limits) =>
        new("consolefeatures", meaning, arguments, reply, limits, Evidence)
        { RequestPattern = $"JRPC2 ver=2 type={type}", Source = Source };

    private static CommandExplanation Call(int type, string result, string reply) =>
        Operation(type, "Request a remote call with " + result, CallArguments, reply, CallLimits);

    // The index is the request type, not an argument tag or a client-side enum.
    private static readonly CommandExplanation[] Operations =
    [
        Call(0, "no return value", "S_OK acknowledges the call."),
        Call(1, "an integer result", "Hexadecimal integer"),
        Call(2, "a string result", "Text. Treat the original reply as potentially private."),
        Call(3, "a floating-point result", "Decimal number. The result type gives no units."),
        Call(4, "a byte result", "Hexadecimal value without a fixed display width"),
        Call(5, "an integer array result", "Comma-separated hexadecimal integers. A nonempty array ends with a semicolon."),
        Call(6, "a floating-point array result", "Comma-separated decimal values. A nonempty array ends with a semicolon."),
        Call(7, "a byte array result", "Comma-separated decimal bytes. A nonempty array ends with a semicolon."),
        Call(8, "a 64-bit integer result", "Hexadecimal integer without a fixed display width"),
        Operation(9, "Look up a function by module and ordinal", "Encoded module name and ordinal",
            "Hexadecimal address or an error", "The handler uses type 9 for lookup. Some client enums use 9 for a 64-bit array. Check the argument shape."),
        Operation(10, "Request CPU-key information", "No operation arguments",
            "32 hexadecimal characters or an error", "Keep the reply private. XBDM also has a separate getcpukey verb."),
        Operation(11, "Request console shutdown", "No operation arguments",
            "The connection may close without a reply", "A disconnect alone cannot establish shutdown."),
        Operation(12, "Request an on-screen notification", "Encoded message and notification icon",
            "S_OK or an error", "The message may be private. S_OK acknowledges the request. Check the display separately."),
        Operation(13, "Request the kernel build number", "An empty argument list or a legacy count of four with no argument pairs",
            "Decimal build number", "Compare the reported build with systeminfo. Both request forms identify this query."),
        Operation(14, "Request a change to the console LEDs", "Four encoded light settings",
            "S_OK or an error", "The handler combines the four settings. Check the physical lights separately."),
        Operation(15, "Request a temperature reading", "One sensor selector from 0 through 3",
            "Raw hexadecimal value", "The published handler reads the same field for selectors 0 and 1. Historical clients label them processor and graphics. The sample labels 2 eDRAM and 3 motherboard. Sensor mapping varies by build."),
        Operation(16, "Request the current title ID", "No operation arguments",
            "Hexadecimal title ID", "Compare with a later query after a title change."),
        Operation(17, "Request the motherboard type", "No operation arguments",
            "Board family name or Unknown", "The handler maps hardware flags to a family. Native consoletype reports a console category."),
        Operation(18, "Register a conditional memory update", "Encoded update and optional value and title conditions",
            "ok or a limit error", "The handler can return ok without adding a new entry. Check registration and any later change separately.")
    ];

    private static readonly CommandExplanation FollowUp = new("consolefeatures", "Check a pending JRPC2 result",
        "buf_addr from an earlier response", "Another pending indication or the requested result",
        "Match the buffer identifier on the same connection. The address alone cannot identify the original operation. XDRPC uses a separate binary setup.", Evidence)
    { RequestPattern = "JRPC2 buf_addr", Source = Source };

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
        // The validated type 15 shape ends with the one-digit selector and a backslash.
        return type == 15 ? Operations[type] with { Selector = parameters[^2].ToString() } : Operations[type];
    }

    private static bool MatchesParameters(uint type, string parameters)
    {
        // Some clients send a count of four without argument pairs for the build query.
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
