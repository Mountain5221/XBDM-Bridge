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

    public static bool Save(bool saveCopies) => Save(saveCopies, PathForChoice);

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

    internal static bool Save(bool saveCopies, string path)
    {
        string? staging = null;
        try
        {
            string directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            string temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                staging = temporary;
                stream.Write(saveCopies ? "on"u8 : "off"u8);
            }
            File.Move(temporary, path, overwrite: true);
            staging = null;
            return true;
        }
        catch (Exception ex) when (ExpectedFailures.IsLocalDataOrUnsupportedPath(ex))
        {
            Trace.TraceWarning("Could not save the file copy preference: {0}", ex.Message);
            return false;
        }
        finally
        {
            if (staging is not null)
            {
                try { File.Delete(staging); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Trace.TraceWarning("Could not remove a temporary preference file: {0}", ex.Message); }
            }
        }
    }
}
