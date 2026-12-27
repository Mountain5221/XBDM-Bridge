using System.Text.Json;
using System.Text.Json.Serialization;

namespace XbdmBridge.Core;

/// <summary>Per-installation desktop storage choice, saved beside the program. The CLI resolves the same
/// choice from its own folder when --root is not given.</summary>
public sealed record ResearchStorageChoice(string Mode, string? Folder = null);

public static class ResearchStorage
{
    public const string SettingsName = "storage.local.json";
    public const string PortableFolder = "research-data";

    /// <summary>Per-user folder under %LOCALAPPDATA% for default storage, preferences and error records.</summary>
    public const string LocalDataFolderName = "XbdmBridge";

    /// <summary>Solution file that marks a checkout. Earlier versions used the checkout as default storage.</summary>
    private const string CheckoutMarker = "XbdmBridge.slnx";
    private const int MaxSettingsBytes = 8192;
    private static readonly JsonSerializerOptions Options = new()
    {
        AllowDuplicateProperties = false, UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true, MaxDepth = 4
    };

    public static ResearchStorageChoice ReadChoice(string executableDirectory)
    {
        string file = Path.Combine(executableDirectory, SettingsName);
        FileStream opened;
        try { opened = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read); }
        catch (FileNotFoundException) { return new("default"); }
        catch (DirectoryNotFoundException) { return new("default"); }
        using var stream = opened;
        if (stream.Length is < 1 or > MaxSettingsBytes)
            throw new InvalidDataException("Storage settings size is invalid.");
        try
        {
            return JsonSerializer.Deserialize<ResearchStorageChoice>(stream, Options)
                ?? throw new InvalidDataException("Missing storage choice.");
        }
        catch (JsonException ex) { throw new InvalidDataException("Invalid storage settings JSON.", ex); }
    }

    public static string LocalDataRoot(string localApplicationData) =>
        Path.Combine(localApplicationData, LocalDataFolderName);

    public static ResearchPaths Resolve(string executableDirectory, string localApplicationData,
        ResearchStorageChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        string root;
        switch (choice.Mode)
        {
            case "default" when choice.Folder is null:
                root = LocalDataRoot(localApplicationData);
                break;
            case "portable" when choice.Folder is null:
                root = Path.Combine(executableDirectory, PortableFolder);
                break;
            case "custom" when !string.IsNullOrWhiteSpace(choice.Folder):
                root = choice.Folder;
                break;
            default: throw new InvalidDataException("Unknown or inconsistent storage choice.");
        }
        if (!Path.IsPathFullyQualified(root) ||
            (OperatingSystem.IsWindows() && Path.GetPathRoot(root) is not { Length: 3 }))
            throw new ArgumentException("Choose an absolute local drive folder.");
        return new ResearchPaths(root);
    }

    /// <summary>With default storage, returns a notice when the checkout containing the program still holds
    /// recordings, saved files or notes from when it was the default. Reads folder listings only and moves nothing.</summary>
    public static string? EarlierCheckoutNotice(string executableDirectory, ResearchStorageChoice choice)
    {
        ArgumentNullException.ThrowIfNull(choice);
        if (choice.Mode != "default") return null;
        try
        {
            for (var dir = new DirectoryInfo(executableDirectory); dir is not null; dir = dir.Parent)
            {
                if (!File.Exists(Path.Combine(dir.FullName, CheckoutMarker))) continue;
                var paths = new ResearchPaths(dir.FullName);
                return HasFiles(paths.Captures) || HasFiles(Path.Combine(paths.Captures, "retained-downloads")) ||
                    HasFiles(paths.Sessions) || HasFiles(Path.Combine(paths.Data, "session-annotations"))
                    ? $"Earlier recordings, saved files or notes are still in the source checkout: {paths.Root}. " +
                        "Nothing was moved. To see them here, move its captures-local, sessions-local and data folders " +
                        "to the current storage folder, or select the checkout as a custom storage folder."
                    : null;
            }
        }
        // The notice is optional. An unreadable old folder must not block current storage.
        catch (Exception ex) when (ExpectedFailures.IsLocalDataOrUnsupportedPath(ex)) { }
        return null;

        static bool HasFiles(string folder) => Directory.Exists(folder) &&
            Directory.EnumerateFiles(folder).Any(file =>
                Path.GetExtension(file).Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                Path.GetExtension(file).Equals(".jsonl", StringComparison.OrdinalIgnoreCase));
    }

    public static void SaveChoice(string executableDirectory, string localApplicationData,
        ResearchStorageChoice choice)
    {
        var paths = Resolve(executableDirectory, localApplicationData, choice);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(choice, Options);
        if (bytes.Length > MaxSettingsBytes) throw new ArgumentException("Storage setting is too long.");
        Directory.CreateDirectory(paths.Root);
        string file = Path.Combine(executableDirectory, SettingsName);
        string staging = Path.Combine(executableDirectory, Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(bytes);
            }
            File.Move(staging, file, overwrite: true);
            created = false;
        }
        finally { if (created) File.Delete(staging); }
    }
}
