using System.IO;
using System.Runtime.InteropServices;
using XbdmBridge.Core;

namespace XbdmBridge.App;

/// <summary>Owner-initiated removal of one recording to the Windows Recycle Bin; never permanent without a Windows warning.</summary>
internal static class RecordingDeletion
{
    /// <summary>Returns why the file cannot be deleted here, or null when it is a recording file directly inside active storage.</summary>
    internal static string? Refusal(ResearchPaths paths, string path)
    {
        ArgumentNullException.ThrowIfNull(paths);
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return "Choose a recording from the list.";
        var full = Path.GetFullPath(path);
        var folder = Path.GetDirectoryName(full);
        bool inStorage = folder is not null && new[] { paths.Captures, paths.Sessions }
            .Any(root => string.Equals(Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar), folder, StringComparison.OrdinalIgnoreCase));
        if (!inStorage) return "Only recordings in the active storage folder can be deleted here.";
        var extension = Path.GetExtension(full);
        if (!extension.Equals(".json", StringComparison.OrdinalIgnoreCase) && !extension.Equals(".jsonl", StringComparison.OrdinalIgnoreCase))
            return "Only .json and .jsonl recordings can be deleted here.";
        var info = new FileInfo(full);
        if (!info.Exists) return "The recording no longer exists. Refresh the list.";
        if (info.LinkTarget is not null || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
            return "Links are not deleted here.";
        return null;
    }

    /// <summary>Moves the file to the Recycle Bin. Returns false when the owner declined a Windows prompt.</summary>
    internal static bool MoveToRecycleBin(ResearchPaths paths, string path)
    {
        if (Refusal(paths, path) is { } reason) throw new InvalidOperationException(reason);
        var operation = new ShFileOperation
        {
            Function = FoDelete,
            // Double null-terminated list holding one path.
            From = Path.GetFullPath(path) + "\0\0",
            Flags = FofAllowUndo | FofNoConfirmation | FofNoErrorUi | FofSilent | FofWantNukeWarning
        };
        int result = SHFileOperation(ref operation);
        if (result != 0) throw new IOException($"Windows could not move the recording to the Recycle Bin (code 0x{result:X}). It may be in use by a running capture.");
        return !operation.AnyOperationsAborted && !File.Exists(path);
    }

    private const uint FoDelete = 3;
    private const ushort FofSilent = 0x0004, FofNoConfirmation = 0x0010, FofAllowUndo = 0x0040,
        FofNoErrorUi = 0x0400, FofWantNukeWarning = 0x4000;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOperation
    {
        public IntPtr Window;
        public uint Function;
        public string From;
        public string? To;
        public ushort Flags;
        [MarshalAs(UnmanagedType.Bool)] public bool AnyOperationsAborted;
        public IntPtr NameMappings;
        public string? ProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
    private static extern int SHFileOperation(ref ShFileOperation operation);
}
