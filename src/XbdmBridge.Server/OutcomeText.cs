namespace XbdmBridge.Server;

/// <summary>Plain display text for decoder outcome values; the stored and compared values stay unchanged.</summary>
public static class OutcomeText
{
    public static string Plain(string? outcome) => outcome switch
    {
        "Framed response" => "Reply received",
        "Error response" => "Error reply",
        "Unresolved: pending limit" => "No reply (too many waiting)",
        "Unresolved: unsupported framing" => "No reply (couldn't be read)",
        "Unresolved: stream ended" => "No reply (connection ended)",
        null => "",
        _ => outcome
    };
}
