using System.Diagnostics;
using System.IO;
using XbdmBridge.Core;

namespace XbdmBridge.App;

internal static class AppResearchPaths
{
    private static readonly string LocalData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    // One root per process: changing the next-launch choice cannot split active captures and settings.
    private static readonly Lazy<(ResearchStorageChoice Choice, ResearchPaths Paths)> Active = new(() =>
    {
        var choice = ResearchStorage.ReadChoice(AppContext.BaseDirectory);
        return (choice, ResearchStorage.Resolve(AppContext.BaseDirectory, LocalData, choice));
    });

    public static ResearchPaths Discover() => Active.Value.Paths;
    public static string? EarlierCheckoutNotice() =>
        ResearchStorage.EarlierCheckoutNotice(AppContext.BaseDirectory, Active.Value.Choice);
    public static ResearchStorageChoice NextChoice() => ResearchStorage.ReadChoice(AppContext.BaseDirectory);
    public static ResearchPaths ResolveNext(ResearchStorageChoice choice) =>
        ResearchStorage.Resolve(AppContext.BaseDirectory, LocalData, choice);
    public static void SaveNext(ResearchStorageChoice choice) =>
        ResearchStorage.SaveChoice(AppContext.BaseDirectory, LocalData, choice);

    public static void OpenFolder(string path)
    {
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true })?.Dispose();
    }
}
