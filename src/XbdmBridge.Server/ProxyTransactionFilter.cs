namespace XbdmBridge.Server;

/// <summary>Filters apply to decoded requests before paging. Addresses describe requested ranges.</summary>
public sealed record ProxyTransactionFilter(string Command = "", string Marker = "",
    Guid? Connection = null, int? Status = null, int Investigation = 0,
    string? Argument = null, uint? Address = null, string? Path = null)
{
    internal void Validate()
    {
        ArgumentNullException.ThrowIfNull(Command);
        ArgumentNullException.ThrowIfNull(Marker);
        if (Command.Length > 64 || Marker.Length > 1024 || Status is < 0 or > 999 ||
            Investigation is < 0 or > GuidedActivity.MaxInvestigations ||
            Path is { Length: 0 or > 4096 })
            throw new ArgumentException("Invalid transaction filter.");
        if (Argument is not null)
        {
            string key = Argument.Split('=', 2)[0];
            if (key.Length is < 1 or > 64 || Argument.Length > 4161 ||
                !key.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'))
                throw new ArgumentException("Use an argument name or NAME=VALUE.");
        }
    }

    internal bool Matches(ProxyTransactionRow row, string line, ActivityInterval? scope, ref long unparsed)
    {
        if (scope is not null && (row.RequestSequence < scope.FirstSequence || row.RequestSequence > scope.LastSequence))
            return false;
        if (Connection is Guid id && row.Connection.Value != id) return false;
        if (Status is int status && row.Status != status) return false;
        if (!row.Command.Contains(Command, StringComparison.OrdinalIgnoreCase)) return false;
        if (!row.Marker.Contains(Marker, StringComparison.OrdinalIgnoreCase) &&
            !(row.MarkerSequence is long seq && Marker == "#" + seq))
            return false;

        if (Argument is null && Address is null && Path is null) return true;
        if (Address is not null && row.Command is not ("getmem" or "getmemex" or "setmem")) return false;
        if (Path is not null && row.Command is not ("getfile" or "sendfile" or "delete" or "rename" or
            "dirlist" or "getfileattributes" or "drivefreespace")) return false;

        if (!XbdmArguments.TryParse(XbdmArguments.SplitCommand(line).Arguments, out var args))
        {
            unparsed++;
            return false;
        }
        if (Argument is not null && !MatchesArgument(args, Argument)) return false;
        if (Path is not null)
            return ContainsPath(args, "name", Path) || row.Command == "rename" && ContainsPath(args, "newname", Path);
        if (Address is not uint address) return true;
        if (!TryRange(row.Command, args, out uint start, out uint length))
        {
            unparsed++;
            return false;
        }
        return address >= start && address - start < length;
    }

    private static bool MatchesArgument(XbdmArguments args, string argument)
    {
        int separator = argument.IndexOf('=');
        if (separator < 0) return args.HasFlag(argument) || args.TryGetValue(argument, out _);
        return args.TryGetValue(argument[..separator], out var value) &&
            value.AsSpan().SequenceEqual(argument.AsSpan(separator + 1));
    }

    private static bool ContainsPath(XbdmArguments args, string key, string path) =>
        args.TryGetValue(key, out var value) && value.Contains(path, StringComparison.OrdinalIgnoreCase);

    private static bool TryRange(string command, XbdmArguments args, out uint start, out uint length)
    {
        length = 0;
        if (!args.TryGetUInt32("addr", out start)) return false;
        if (command == "setmem")
        {
            if (!args.TryGetValue("data", out var data) || data.Length % 2 != 0 || !data.All(char.IsAsciiHexDigit))
                return false;
            length = (uint)data.Length / 2;
        }
        else if (!args.TryGetUInt32("length", out length)) return false;
        return length > 0 && (ulong)start + length <= (ulong)uint.MaxValue + 1;
    }
}
