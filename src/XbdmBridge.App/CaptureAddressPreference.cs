using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using XbdmBridge.Core;

namespace XbdmBridge.App;

// Per-user preference only, independent of the selected research storage root.
// Restoring text does not start a capture or change existing target validation.
internal static class CaptureAddressPreference
{
    private static string PathForAddress => Path.Combine(
        ResearchStorage.LocalDataRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)),
        "capture-address.txt");

    public static string Read() => Read(PathForAddress);

    public static void Save(string value) => Save(value, PathForAddress);

    // Tests supply a temporary path; the app always uses PathForAddress.
    internal static string Read(string path)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length is < 1 or > 64) return "";
            using var reader = new StreamReader(stream, Encoding.UTF8);
            string value = reader.ReadToEnd().Trim();
            return IsIpv4(value) ? value : "";
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        { return ""; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning("Could not read the capture address preference: {0}", ex.Message);
            return "";
        }
    }

    internal static void Save(string value, string path)
    {
        value = value.Trim();
        // Ignore an incomplete or invalid edit instead of replacing a valid preference.
        if (value.Length != 0 && !IsIpv4(value)) return;
        string? staging = null;
        try
        {
            if (value.Length == 0)
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            if (Read(path) == value) return;
            string directory = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(directory);
            staging = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            File.WriteAllText(staging, value, Encoding.UTF8);
            File.Move(staging, path, overwrite: true);
            staging = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { Trace.TraceWarning("Could not save the capture address preference: {0}", ex.Message); }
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

    private static bool IsIpv4(string value) =>
        value.Length <= 15 && IPAddress.TryParse(value, out var address) &&
        address.AddressFamily == AddressFamily.InterNetwork;
}
