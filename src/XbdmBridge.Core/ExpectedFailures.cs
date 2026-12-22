namespace XbdmBridge.Core;

/// <summary>
/// Named sets of exceptions that local file and evidence operations report as ordinary failures.
/// Each predicate matches with <c>is</c>, so derived exception types match as they would in a catch filter.
/// </summary>
public static class ExpectedFailures
{
    /// <summary>Unreadable, invalid or inaccessible local data, or an invalid argument such as a bad path.</summary>
    public static bool IsLocalData(Exception ex) =>
        ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException;

    /// <summary><see cref="IsLocalData"/>, plus a path format the platform does not support.</summary>
    public static bool IsLocalDataOrUnsupportedPath(Exception ex) =>
        IsLocalData(ex) || ex is NotSupportedException;
}
