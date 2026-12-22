namespace XbdmBridge.Server;

public sealed record SimulatorOutcomeCounts(long Sent, long SentWithErrorStatus, long Failed, long TimedOut,
    long Canceled, long Disconnected, long Unmatched, long WithoutCorrelatedTerminal, long AcrossBoundary)
{
    public IEnumerable<string> Describe()
    {
        yield return "Request outcomes (matched by connection and request ID):";
        yield return $"{Sent:N0} sent, including {SentWithErrorStatus:N0} with an observed 4xx/5xx status prefix.";
        yield return $"{Failed:N0} failed · {TimedOut:N0} timed out · {Canceled:N0} canceled · {Disconnected:N0} disconnected · {Unmatched:N0} unmatched.";
        yield return $"{WithoutCorrelatedTerminal:N0} requests without a correlated terminal event; {AcrossBoundary:N0} terminal events after this interval.";
        yield return "Sent is not success. A response prefix is not validation of the full reply. Missing tags, gaps, superseded requests and the 512-request correlation window can leave outcomes unknown.";
    }
}

internal sealed class SimulatorOutcomeAccumulator
{
    public ActivityInterval Scope { get; }
    private long _sent, _errors, _failed, _timeouts, _canceled, _disconnected, _unmatched, _outside;
    public SimulatorOutcomeAccumulator(ActivityInterval scope) => Scope = scope;

    public void Observe(ResearchTransaction row, CaptureEntry terminal)
    {
        switch (row.Outcome)
        {
            case "request-sent":
                _sent++;
                if (!row.LegacyAssociation && row.ResponseHex.Length >= 8)
                {
                    var prefix = Convert.FromHexString(row.ResponseHex.AsSpan(0, 8));
                    if ((prefix[0] == (byte)'4' || prefix[0] == (byte)'5') &&
                        prefix[1] >= (byte)'0' && prefix[1] <= (byte)'9' &&
                        prefix[2] >= (byte)'0' && prefix[2] <= (byte)'9' && prefix[3] == (byte)'-')
                        _errors++;
                }
                break;
            case "request-failed": _failed++; break;
            case "request-timeout": _timeouts++; break;
            case "request-canceled": _canceled++; break;
            case "request-disconnected": _disconnected++; break;
            case "request-unmatched": _unmatched++; break;
            default: return;
        }
        if (terminal.Sequence > Scope.LastSequence) _outside++;
    }

    public ActivityInterval Snapshot() => Scope with
    {
        SimulatorOutcomes = new(_sent, _errors, _failed, _timeouts, _canceled, _disconnected, _unmatched,
            Math.Max(0, Scope.RequestEvents - _sent - _failed - _timeouts - _canceled - _disconnected - _unmatched),
            _outside)
    };
}
