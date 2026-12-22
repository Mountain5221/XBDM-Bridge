using System.Reflection;

namespace XbdmBridge.App;

/// <summary>The app's version for display, from the informational version the build stamps.</summary>
internal static class AppVersion
{
    internal static string Informational { get; } =
        typeof(AppVersion).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    /// <summary>The version without build metadata, such as "1.0.0".</summary>
    internal static string Number => SplitNumber(Informational);

    /// <summary>A short source commit from the build metadata, or null when the build has none.</summary>
    internal static string? Commit => SplitCommit(Informational);

    internal static string SplitNumber(string informational)
    {
        int plus = informational.IndexOf('+');
        return plus < 0 ? informational : informational[..plus];
    }

    internal static string? SplitCommit(string informational)
    {
        int plus = informational.IndexOf('+');
        if (plus < 0 || plus == informational.Length - 1) return null;
        var metadata = informational[(plus + 1)..];
        return metadata.Length > 7 && metadata.All(Uri.IsHexDigit) ? metadata[..7] : metadata;
    }

    internal static string Describe() => Commit is { } commit ? $"Version {Number} · build {commit}" : $"Version {Number}";
}
