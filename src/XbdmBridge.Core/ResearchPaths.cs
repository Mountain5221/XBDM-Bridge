namespace XbdmBridge.Core;

/// <summary>Local-only directory conventions; this type performs no I/O.</summary>
public sealed class ResearchPaths
{
    public ResearchPaths(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        if (!Path.IsPathFullyQualified(root))
            throw new ArgumentException("Supply an absolute local research root.", nameof(root));
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }
    public string References => Path.Combine(Root, "references-local");
    public string Captures => Path.Combine(Root, "captures-local");
    public string Sessions => Path.Combine(Root, "sessions-local");
    public string Profiles => Path.Combine(Root, "profiles-local");
    public string Data => Path.Combine(Root, "data");
}
