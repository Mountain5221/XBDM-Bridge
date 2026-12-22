namespace XbdmBridge.Server;

/// <summary>Offline classification of reviewed extension error text. No response generation.
/// A matching string is not proof of its sender, call site, or native operation.</summary>
internal static class ExtensionErrorDiagnostics
{
    internal static string? Classify(string verb, int? status, ReadOnlySpan<char> line)
    {
        if (verb != "consolefeatures" || status is null ||
            line.Length is < 11 or > 1024 ||
            !char.IsAsciiDigit(line[0]) || !char.IsAsciiDigit(line[1]) ||
            !char.IsAsciiDigit(line[2]) || line[3] != '-' || line[4] != ' ')
            return null;
        if ((line[0] - '0') * 100 + (line[1] - '0') * 10 + line[2] - '0' != status)
            return null;
        if (status != 200 && status is not (>= 400 and <= 599)) return null;
        var text = line[5..];
        if (!text.StartsWith("error=", StringComparison.Ordinal)) return null;
        if (text.StartsWith("error=Version mismatch, expected ", StringComparison.Ordinal))
            return "extension version mismatch";
        if (text.StartsWith("error=Version is not specified, expecting major version ", StringComparison.Ordinal))
            return "extension version missing";
        if (text.SequenceEqual("error=The paramaters were not found"))
            return "extension parameters missing";
        // Do not include dynamic error text, addresses, identifiers or arguments in the report.
        return "unclassified extension error text";
    }
}
