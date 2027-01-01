namespace XbdmBridge.Core;

/// <summary>Restrict Linux permissions at creation, before any evidence is written.
/// Existing directories retain their permissions.</summary>
internal static class PrivateStorage
{
    private const UnixFileMode OwnerReadWrite = UnixFileMode.UserRead | UnixFileMode.UserWrite;

    public static void CreateDirectory(string path)
    {
        if (!OperatingSystem.IsLinux())
        {
            Directory.CreateDirectory(path);
            return;
        }

        // The mode overload applies only to the final directory. Create each missing parent explicitly.
        var missing = new Stack<string>();
        for (var current = new DirectoryInfo(path); current is not null && !current.Exists; current = current.Parent)
            missing.Push(current.FullName);
        while (missing.Count > 0)
            Directory.CreateDirectory(missing.Pop(), OwnerReadWrite | UnixFileMode.UserExecute);
    }

    public static FileStream CreateFile(string path, FileShare share = FileShare.None, int bufferSize = 4096) =>
        Open(path, FileMode.CreateNew, FileAccess.Write, share, bufferSize);

    public static FileStream OpenLock(string path) =>
        Open(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 4096);

    private static FileStream Open(string path, FileMode mode, FileAccess access, FileShare share, int bufferSize)
    {
        var options = new FileStreamOptions { Mode = mode, Access = access, Share = share, BufferSize = bufferSize };
        if (OperatingSystem.IsLinux())
            options.UnixCreateMode = OwnerReadWrite;
        return new FileStream(path, options);
    }
}
