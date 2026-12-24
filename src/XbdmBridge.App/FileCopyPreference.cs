using System.Diagnostics;
using System.IO;
using System.Text;
using XbdmBridge.Core;

namespace XbdmBridge.App;

// Per-user preference only. Copies are saved unless the file says "off", so a missing or damaged
// preference keeps the original behavior.
internal static class FileCopyPreference
{
    private static string PathForChoice => Path.Combine(
        ResearchStorage.LocalDataRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
        "save-file-copies.txt");

    public static bool Read() => Read(PathForChoice);

    public static void Save(bool saveCopies) => Save(saveCopies, PathForChoice);

    // Tests supply a temporary path; the app always uses PathForChoice.
    internal static bool Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is < 1 or > 64) return true;
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd().Trim() != "off";
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { return true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not read the file copy preference: {0}", ex.Message);
            return true;
        }
    }

    internal static void Save(bool saveCopies, string path)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, saveCopies ? "on" : "off");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Trace.TraceWarning("Could not save the file copy preference: {0}", ex.Message); }
    }
}
