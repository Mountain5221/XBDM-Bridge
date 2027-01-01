using System.Reflection;
using XbdmBridge.Core;
using XbdmBridge.Server;

namespace XbdmBridge.Cli;

public static class CliEntry
{
    public static int Run(string[] args, TextWriter output, TextWriter error,
        CancellationToken cancellation = default) =>
        Run(args, output, error, Environment.CurrentDirectory, AppContext.BaseDirectory, LocalDataFolder(), cancellation);

    private static string LocalDataFolder()
    {
        if (!OperatingSystem.IsLinux())
            return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        // GetFolderPath can return an empty string before the data directory exists.
        string? dataHome = Environment.GetEnvironmentVariable("XDG_DATA_HOME");
        if (dataHome is not null && Path.IsPathFullyQualified(dataHome))
            return dataHome;
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share");
    }

    /// <summary>Run with an explicit current directory, program folder and per-user data folder, so tests never
    /// touch the owner's data. The program folder supplies the storage choice used when --root is absent.</summary>
    internal static int Run(string[] args, TextWriter output, TextWriter error, string currentDirectory,
        string appDirectory, string localApplicationData, CancellationToken cancellation = default, TextReader? input = null)
    {
        if (args.Length == 0 || args is ["--help"] or ["-h"] or ["help"])
        {
            WriteHelp(output);
            return 0;
        }
        if (args is ["--version"])
        {
            output.WriteLine(typeof(CliEntry).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion ?? "unknown");
            return 0;
        }

        ResearchPaths paths;
        string? explicitRoot;
        Func<string?> storageNotice = () => null;
        try
        {
            (args, explicitRoot) = ExtractRoot(args, currentDirectory);
        }
        catch (Exception ex) when (ExpectedFailures.IsLocalDataOrUnsupportedPath(ex))
        {
            error.WriteLine("Invalid --root: " + ex.Message);
            return 1;
        }
        try
        {
            // The CLI shares the storage choice with a desktop app in the same folder.
            if (explicitRoot is not null) paths = new ResearchPaths(explicitRoot);
            else
            {
                var choice = ResearchStorage.ReadChoice(appDirectory);
                paths = ResearchStorage.Resolve(appDirectory, localApplicationData, choice);
                storageNotice = () => ResearchStorage.EarlierCheckoutNotice(appDirectory, choice);
            }
        }
        catch (Exception ex) when (ExpectedFailures.IsLocalDataOrUnsupportedPath(ex))
        {
            error.WriteLine("Cannot use the storage setting in " +
                Path.Combine(appDirectory, ResearchStorage.SettingsName) + ": " + ex.Message);
            error.WriteLine("Fix or remove that file, or pass --root FOLDER.");
            return 1;
        }
        if (args.Length == 0)
        {
            WriteHelp(output);
            return 0;
        }

        if (args[0] == "compare-journals")
        {
            if (args.Length != 3)
            { error.WriteLine("Usage: compare-journals LEFT RIGHT"); return 1; }
            try
            {
                var left = RecordedCommandComparison.Read(args[1], cancellation);
                var right = RecordedCommandComparison.Read(args[2], cancellation);
                RecordedCommandComparison.WriteReport(left, right, output);
                return 0;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
            { error.WriteLine("Cannot compare journals: " + ex.Message); return 1; }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            { error.WriteLine("Comparison canceled."); return 1; }
        }
        if (args[0] is "retain-getfile" or "retain-sendfile")
        {
            if (args.Length is < 3 or > 4 || !long.TryParse(args[2], out long sequence) || sequence < 0)
            {
                error.WriteLine($"Usage: {args[0]} RECORDING REQUEST_SEQUENCE [REQUEST_OFFSET]");
                return 1;
            }
            long? offset = null;
            if (args.Length == 4)
            {
                if (!long.TryParse(args[3], out long parsedOffset) || parsedOffset < 0)
                { error.WriteLine("Invalid request offset."); return 1; }
                offset = parsedOffset;
            }
            try
            {
                string root = paths.Captures;
                if (args[0] == "retain-sendfile")
                {
                    var upload = UploadRetention.Retain(args[1], sequence,
                        Path.Combine(root, "retained-downloads"), offset, cancellation);
                    output.WriteLine($"Saved copy: {upload.Path}");
                    output.WriteLine($"Retained {upload.Metadata.RetainedLength}/{upload.Metadata.DeclaredLength} bytes; payload {(upload.Metadata.PayloadComplete ? "complete" : "partial")}.");
                    output.WriteLine($"SHA-256: {upload.Metadata.Sha256}");
                    output.WriteLine($"Terminal status: {upload.Metadata.TerminalStatus?.ToString() ?? "not observed"}; {upload.Metadata.Outcome}");
                    return 0;
                }
                var result = DownloadRetention.Retain(args[1], sequence,
                    Path.Combine(root, "retained-downloads"), offset, cancellation);
                output.WriteLine($"Saved copy: {result.Path}");
                output.WriteLine($"Retained {result.Metadata.RetainedLength}/{result.Metadata.DeclaredLength} bytes; frame {(result.Metadata.FrameComplete ? "complete" : "partial")}.");
                output.WriteLine($"SHA-256: {result.Metadata.Sha256}");
                output.WriteLine($"Delivery: {result.Metadata.DeliveryOutcome}");
                return 0;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or OverflowException)
            { error.WriteLine($"Cannot save file transfer: {ex.Message}"); return 1; }
            catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
            { error.WriteLine("Retention canceled."); return 1; }
        }
        if (CliCommands.All.FirstOrDefault(command => command.Name == args[0]) is { } selected)
            return RunCommand(selected, args, output, error, paths, currentDirectory, localApplicationData, storageNotice,
                cancellation, input ?? Console.In);
        if (args[0] == "serve")
            error.WriteLine("The simulator serve command is retired. Use capture for live proxy capture.");
        else
            error.WriteLine("Unsupported arguments. Use --help.");
        return 1;
    }

    private static int RunCommand(CliCommand command, string[] args, TextWriter output, TextWriter error,
        ResearchPaths paths, string currentDirectory, string localApplicationData, Func<string?> storageNotice,
        CancellationToken cancellation, TextReader input)
    {
        var context = new CliContext(output, error, paths, currentDirectory, localApplicationData, cancellation, storageNotice, input);
        try
        {
            return command.Run(context, args[1..]);
        }
        catch (CliUsageException ex)
        {
            context.Fail(ex.Message);
            error.WriteLine("Usage: " + command.Usage);
            return 1;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            error.WriteLine("Canceled.");
            return 1;
        }
        catch (Exception ex) when (ExpectedFailures.IsLocalDataOrUnsupportedPath(ex) || ex is OverflowException)
        {
            context.Fail($"{command.Failure}: {ex.Message}");
            return 1;
        }
    }

    /// <summary>Remove one <c>--root FOLDER</c> before any <c>--</c>. Returns a null root when none is given.</summary>
    private static (string[] Args, string? Root) ExtractRoot(string[] args, string currentDirectory)
    {
        int end = Array.IndexOf(args, "--");
        if (end < 0) end = args.Length;
        int index = Array.IndexOf(args, "--root", 0, end);
        if (index < 0) return (args, null);
        if (index + 1 >= end || Array.IndexOf(args, "--root", index + 1, end - index - 1) >= 0)
            throw new ArgumentException("Give --root once, followed by a folder.");
        string root = Path.GetFullPath(args[index + 1], currentDirectory);
        return ([.. args[..index], .. args[(index + 2)..]], root);
    }

    private static void WriteHelp(TextWriter output)
    {
        output.WriteLine("XBDM Bridge - Xbox 360 protocol research");
        output.WriteLine("Live proxy capture and offline recording analysis.");
        output.WriteLine("Options: --root FOLDER selects the research root. Without it, commands use storage.local.json");
        output.WriteLine("    beside the CLI or the per-user default. Run recordings to see the active root.");
        output.WriteLine("    Use --root . for the current folder.");
        output.WriteLine();
        foreach (var command in CliCommands.All)
        {
            output.WriteLine(command.Usage);
            output.WriteLine("    " + command.Summary);
        }
        output.WriteLine("compare-journals LEFT RIGHT");
        output.WriteLine("    Compare commands and replies in two recordings, offline.");
        output.WriteLine("retain-getfile RECORDING REQUEST_SEQUENCE [REQUEST_OFFSET]");
        output.WriteLine("    Save a copy of one GETFILE download from a stopped recording.");
        output.WriteLine("retain-sendfile RECORDING REQUEST_SEQUENCE [REQUEST_OFFSET]");
        output.WriteLine("    Save a copy of one SENDFILE upload from a stopped proxy or simulator recording.");
    }
}
