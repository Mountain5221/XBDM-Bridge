using System.Globalization;

namespace XbdmBridge.Cli;

/// <summary>Invalid command-line use. The message is shown with the command's usage line.</summary>
internal sealed class CliUsageException(string message) : Exception(message);

/// <summary>Strict parser for one command's arguments: positional values, <c>--name value</c>
/// options and <c>--flag</c> switches. Unknown or repeated options are rejected; <c>--</c> ends options.</summary>
internal sealed class CliArguments
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);
    private readonly HashSet<string> _flags = new(StringComparer.Ordinal);
    private readonly List<string> _positional = [];

    private CliArguments() { }

    public IReadOnlyList<string> Positional => _positional;

    public static CliArguments Parse(IReadOnlyList<string> args, int minPositional, int maxPositional,
        string[]? valueOptions = null, string[]? flagOptions = null)
    {
        var result = new CliArguments();
        bool optionsEnded = false;
        for (int i = 0; i < args.Count; i++)
        {
            string arg = args[i];
            if (!optionsEnded && arg == "--") { optionsEnded = true; continue; }
            if (!optionsEnded && arg.StartsWith("--", StringComparison.Ordinal))
            {
                string name = arg[2..];
                if (valueOptions is not null && Array.IndexOf(valueOptions, name) >= 0)
                {
                    if (i + 1 >= args.Count) throw new CliUsageException($"Option {arg} needs a value.");
                    if (!result._values.TryAdd(name, args[++i])) throw new CliUsageException($"Option {arg} is repeated.");
                }
                else if (flagOptions is not null && Array.IndexOf(flagOptions, name) >= 0)
                {
                    if (!result._flags.Add(name)) throw new CliUsageException($"Option {arg} is repeated.");
                }
                else throw new CliUsageException($"Unknown option {arg}.");
                continue;
            }
            result._positional.Add(arg);
        }
        if (result._positional.Count < minPositional || result._positional.Count > maxPositional)
            throw new CliUsageException("Wrong number of arguments.");
        return result;
    }

    public string Text(string name, string fallback = "") => _values.GetValueOrDefault(name, fallback);

    public string? Optional(string name) => _values.GetValueOrDefault(name);

    public bool Flag(string name) => _flags.Contains(name);

    public long Number(string name, long fallback, long min, long max) =>
        _values.TryGetValue(name, out var text) ? ParseNumber(text, "--" + name, min, max) : fallback;

    public long? OptionalNumber(string name, long min, long max) =>
        _values.TryGetValue(name, out var text) ? ParseNumber(text, "--" + name, min, max) : null;

    public static long ParseNumber(string text, string label, long min, long max)
    {
        if (!long.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out long value) || value < min || value > max)
            throw new CliUsageException($"{label} must be a whole number from {min} to {max}.");
        return value;
    }
}
