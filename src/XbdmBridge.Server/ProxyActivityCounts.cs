namespace XbdmBridge.Server;

/// <summary>Aggregates existing decoded rows without retaining private request arguments or reply previews.</summary>
public sealed record ProxyActivityCounts(long Requests, long Framed, long Errors, long Unresolved,
    long CrossBoundary, IReadOnlyList<ActivityCommand> Commands)
{
    public IEnumerable<string> Describe()
    {
        yield return $"{Requests:N0} decoded requests started here; {Framed:N0} framed replies, {Errors:N0} error replies, {Unresolved:N0} unresolved.";
        yield return $"{CrossBoundary:N0} requests or observed replies extend beyond this interval.";
        yield return "Outcomes follow the request's first source event, including later replies. Framed does not mean successful, delivered or verified.";
        foreach (var command in Commands)
            yield return $"{command.Requests:N0} × {command.Meaning} [{command.Command}] · first request #{command.FirstSequence}";
        if (Commands.Count == 0) yield return "No recognizable request records in this scope.";
    }
}

internal sealed class ProxyActivityAccumulator
{
    private readonly Dictionary<string, ActivityCommand> _commands = new(StringComparer.Ordinal);
    private long _requests, _framed, _errors, _unresolved, _crossBoundary;
    public ActivityInterval Scope { get; }

    public ProxyActivityAccumulator(ActivityInterval scope) => Scope = scope;

    public void Observe(ProxyTransactionRow row)
    {
        _requests++;
        if (row.Outcome == "Framed response") _framed++;
        else if (row.Outcome == "Error response") _errors++;
        else _unresolved++;
        if (row.RequestEndSequence > Scope.LastSequence ||
            row.ResponseEndSequence is long end && end > Scope.LastSequence)
            _crossBoundary++;
        var info = CommandReference.FindForProxyRequest(row.Command, row.RequestPreview, row.RequestBytes);
        var key = info?.Key ?? "(unknown)";
        if (_commands.TryGetValue(key, out var prior))
            _commands[key] = prior with { Requests = prior.Requests + 1,
                FirstSequence = Math.Min(prior.FirstSequence, row.RequestSequence) };
        else
            _commands.Add(key, new(key, info?.Meaning ?? "Unrecognized request", 1, row.RequestSequence));
    }

    public ActivityInterval Snapshot() => Scope with
    {
        Decoded = new(_requests, _framed, _errors, _unresolved, _crossBoundary,
            _commands.Values.OrderByDescending(command => command.Requests)
                .ThenBy(command => command.Command, StringComparer.Ordinal).ToArray())
    };
}
