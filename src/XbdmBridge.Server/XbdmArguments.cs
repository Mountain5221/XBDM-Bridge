using System.Text;

namespace XbdmBridge.Server;

/// <summary>Strict bounded XBDM subset. Original request text is retained separately.</summary>
internal sealed class XbdmArguments
{
    private readonly Dictionary<string, (string? Value, bool Quoted)> _values = new(StringComparer.OrdinalIgnoreCase);
    public int Count => _values.Count;

    public bool TryGetValue(string key, out string value)
    {
        if (_values.TryGetValue(key, out var stored) && stored.Value is not null)
        {
            value = stored.Value;
            return true;
        }
        value = "";
        return false;
    }

    public bool HasFlag(string key) => _values.TryGetValue(key, out var value) && value.Value is null;
    public bool IsQuoted(string key) => _values.TryGetValue(key, out var value) && value.Quoted;

    internal static (string Verb, string Arguments) SplitCommand(string line)
    {
        var trimmed = line.TrimStart(' ', '\t');
        var split = trimmed.IndexOfAny([' ', '\t']);
        var verb = split < 0 ? trimmed : trimmed[..split];
        var args = split < 0 ? "" : trimmed[split..].TrimStart(' ', '\t');
        return (verb, args);
    }

    public static bool TryParse(string text, out XbdmArguments result)
    {
        result = new();
        if (text.Length > 16382) return false;
        int i = 0;
        static bool Space(char ch) => ch is ' ' or '\t';
        static bool Key(char ch) => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-';
        while (i < text.Length)
        {
            while (i < text.Length && Space(text[i])) i++;
            if (i == text.Length) return true;
            int start = i;
            while (i < text.Length && Key(text[i])) i++;
            if (i == start || i - start > 64 || result.Count == 64) return false;
            string name = text[start..i];
            string? value = null;
            bool quoted = false;
            if (i < text.Length && text[i] == '=')
            {
                i++;
                if (i == text.Length) return false;
                var builder = new StringBuilder();
                if (text[i] == '"')
                {
                    quoted = true;
                    i++;
                    bool closed = false;
                    while (i < text.Length)
                    {
                        char c = text[i++];
                        if (c == '"')
                        {
                            if (i < text.Length && text[i] == '"') { builder.Append('"'); i++; }
                            else { closed = true; break; }
                        }
                        else
                        {
                            if (c is < ' ' or > '~') return false;
                            builder.Append(c);
                        }
                        if (builder.Length > 4096) return false;
                    }
                    if (!closed) return false;
                }
                else
                {
                    while (i < text.Length && !Space(text[i]))
                    {
                        char c = text[i++];
                        if (c is < '!' or > '~' or '"') return false;
                        builder.Append(c);
                        if (builder.Length > 4096) return false;
                    }
                    if (builder.Length == 0) return false;
                }
                value = builder.ToString();
            }
            if (i < text.Length && !Space(text[i])) return false;
            if (!result._values.TryAdd(name, (value, quoted))) return false;
        }
        return true;
    }

    // XBDM source uses decimal, 0x hex and leading-zero octal.
    // Unlike native parsing, reject overflow and trailing characters.
    public bool TryGetUInt32(string key, out uint number)
    {
        number = 0;
        if (!TryGetValue(key, out var text) || text.Length == 0) return false;
        int radix = 10, start = 0;
        if (text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) { radix = 16; start = 2; }
        else if (text.Length > 1 && text[0] == '0') { radix = 8; start = 1; }
        if (start == text.Length) return false;
        uint value = 0;
        for (int i = start; i < text.Length; i++)
        {
            char c = text[i];
            int digit = c is >= '0' and <= '9' ? c - '0' :
                c is >= 'a' and <= 'f' ? c - 'a' + 10 :
                c is >= 'A' and <= 'F' ? c - 'A' + 10 : -1;
            if (digit < 0 || digit >= radix || value > (uint.MaxValue - (uint)digit) / (uint)radix)
                return false;
            value = value * (uint)radix + (uint)digit;
        }
        number = value;
        return true;
    }
}
