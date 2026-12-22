namespace XbdmBridge.Server;

/// <summary>File request rules shared with readers of legacy simulator evidence.</summary>
internal static class SimulatorFileRules
{
    internal const int MaxUploadBytes = 512 * 1024;

    // Console syntax only. Never normalize with host Path APIs, nor open a file.
    internal static bool TryNormalizePath(string text, out string path)
    {
        path = "";
        if (text.Length is < 2 or > 259) return false;
        int colon = text.IndexOf(':');
        if (colon <= 0) return false;
        var volume = text[..colon];
        bool game = volume.Equals("game", StringComparison.OrdinalIgnoreCase);
        string root;
        if (game) root = @"Hdd1:\Games\Demo Title";
        else if (volume.Equals("Hdd", StringComparison.OrdinalIgnoreCase) ||
            volume.Equals("Hdd1", StringComparison.OrdinalIgnoreCase)) root = @"Hdd1:\";
        else if (volume.Equals("Usb0", StringComparison.OrdinalIgnoreCase)) root = @"Usb0:\";
        else return false;
        string suffix = text[(colon + 1)..];
        if (suffix.Length == 0 || suffix == "\\") { path = root; return true; }
        if (suffix[0] != '\\') return false;
        string body = suffix[1..];
        if (body.EndsWith('\\')) body = body[..^1];
        var parts = body.Split('\\');
        foreach (string part in parts)
        {
            if (part.Length is < 1 or > 128 || part is "." or ".." ||
                part.EndsWith('.') || part.EndsWith(' ') ||
                part.Any(c => c is < ' ' or > '~' or ':' or '/' or '"' or '*' or '?' or '<' or '>' or '|'))
                return false;
        }
        path = (root.EndsWith('\\') ? root : root + "\\") + string.Join('\\', parts);
        return true;
    }
}
