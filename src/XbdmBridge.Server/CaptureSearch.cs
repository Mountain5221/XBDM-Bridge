namespace XbdmBridge.Server;

/// <summary>Display-only metadata search. Does not modify capture data or pending requests.</summary>
public static class CaptureSearch
{
    public static bool Matches(CaptureEntry entry, string? text, string? connectionPrefix)
    {
        var prefix = connectionPrefix?.Trim();
        if (!string.IsNullOrEmpty(prefix) &&
            (entry.Connection.Value == Guid.Empty ||
             !entry.Connection.ToString().StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            return false;

        var query = text?.Trim();
        if (string.IsNullOrEmpty(query)) return true;

        bool Contains(string? value) => value?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
        var direction = entry.Traffic?.Direction switch
        {
            XbdmBridge.Core.TrafficDirection.ClientToSimulator => "received",
            XbdmBridge.Core.TrafficDirection.SimulatorToClient => "sent bytes",
            _ => null
        };
        return Contains(entry.Kind) || Contains(entry.Detail) || Contains(direction) ||
            Contains(entry.Connection.ToString()) || Contains(entry.Request?.ToString()) ||
            Contains(entry.Action?.ToString());
    }

    public static string OutcomeLabel(ResearchTransaction transaction) => transaction.Outcome switch
    {
        "request" => "Received",
        "pending" => "Pending",
        "decision" => "Sending",
        "request-sent" => "Sent",
        "request-failed" => "Failed",
        "request-timeout" => "Timed out",
        "request-canceled" => "Canceled",
        "request-disconnected" => "Disconnected",
        "request-unmatched" => "Unmatched",
        _ => "Incomplete"
    };

    public static string ResponsePreview(ResearchTransaction transaction)
    {
        if (transaction.ResponseBytes == 0) return "—";
        var preview = transaction.ResponseHex.AsSpan(0, Math.Min(transaction.ResponseHex.Length, 256));
        var bytes = Convert.FromHexString(preview);
        var value = new string(Array.ConvertAll(bytes, b => b is >= 32 and <= 126 ? (char)b : '.'));
        return $"{value}{(transaction.ResponseBytes > bytes.Length ? "…" : "")}";
    }

    public static bool MatchesTransaction(ResearchTransaction transaction, string text, string connectionPrefix)
    {
        if (!Matches(transaction.RequestEvent, "", connectionPrefix)) return false;
        var query = text.Trim();
        return query.Length == 0 || Matches(transaction.RequestEvent, query, "") ||
            OutcomeLabel(transaction).Contains(query, StringComparison.OrdinalIgnoreCase) ||
            ResponsePreview(transaction).Contains(query, StringComparison.OrdinalIgnoreCase) ||
            transaction.Decision?.Contains(query, StringComparison.OrdinalIgnoreCase) == true ||
            transaction.Detail?.Contains(query, StringComparison.OrdinalIgnoreCase) == true;
    }
}
