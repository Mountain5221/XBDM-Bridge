using System.Text;
using XbdmBridge.Server;

namespace XbdmBridge.App;

internal sealed class TransactionRow(ResearchTransaction transaction)
{
    public long Sequence => transaction.RequestEvent.Sequence;
    public string Connection => transaction.Connection.ToString()[..8];
    public string Command => transaction.Command;
    public string Outcome => CaptureSearch.OutcomeLabel(transaction);
    public string Duration => transaction.Duration is { } duration ? $"{duration.TotalMilliseconds:0.###} ms" : "—";
    public string Response => CaptureSearch.ResponsePreview(transaction);

    public string FormatDetail(long gaps)
    {
        var result = new StringBuilder();
        result.AppendLine($"Request #{Sequence}  ·  {Outcome}  ·  {Duration}");
        result.AppendLine($"Connection  {transaction.Connection}");
        result.AppendLine($"Request  {transaction.Request}");
        if (transaction.RequestEvent.Action is { } action) result.AppendLine($"Action  {action}");
        result.AppendLine($"Recorded  {transaction.RequestEvent.At:O}");
        result.AppendLine().AppendLine(CommandReference.Meaning(Command));
        result.AppendLine().AppendLine("Command").AppendLine(Command);
        if (transaction.Decision is { } decision) result.AppendLine().AppendLine($"Decision: {decision}");
        if (transaction.Detail is { } detail) result.AppendLine($"Detail: {detail}");
        result.AppendLine().AppendLine($"Recorded outgoing bytes: {transaction.ResponseBytes:N0}");
        if (transaction.ResponseHex.Length != 0)
        {
            var bytes = Convert.FromHexString(transaction.ResponseHex);
            result.AppendLine("Hex preview").AppendLine(transaction.ResponseHex);
            result.AppendLine("ASCII preview").AppendLine(new string(Array.ConvertAll(bytes,
                b => b is >= 32 and <= 126 ? (char)b : '.')));
            if (transaction.ResponseBytes > bytes.Length)
                result.AppendLine($"Preview limited to {bytes.Length:N0} bytes. Raw events has all recorded bytes.");
        }
        if (transaction.LegacyAssociation)
            result.AppendLine("Reply matched by timing (older recording).");
        if (gaps != 0)
            result.AppendLine($"The recording has {gaps:N0} gaps; some bytes or outcomes may be missing.");
        result.AppendLine("Duration is the time between the request and its reply in the recording.");
        return result.ToString();
    }
}
