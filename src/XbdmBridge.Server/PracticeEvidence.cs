namespace XbdmBridge.Server;

/// <summary>Labels and guidance retained with offline practice recordings.</summary>
internal static class PracticeEvidence
{
    internal const string ManualName = "Practice v1: manual reply and cancellation";
    internal const string ScriptedProvenance = "OFFLINE PRACTICE v1: scripted fictional transcript, not observed network activity.";
    internal const string MemoryName = "Practice v1: memory read, write and readback";
    internal const string FilesName = "Practice v1: upload, overwrite, download and delete";
    internal const string ProvenanceKind = "practice-exercise";
    internal const string CompletionKind = "practice-verified";

    internal static bool IsName(string? name) => name is MemoryName or FilesName or ManualName;

    internal static string Guidance(string name) => name == ManualName
        ? "Open Activity & investigations to compare the manual status and explicit cancellation. Inspect request-sent, request-canceled and the original bytes. A synthetic reply does not establish hardware behavior."
        : name == MemoryName
        ? "Open Activity & investigations, select the named exercise, then View source events. Read 00000000, write abcd, read abcd0000, see a rejected boundary write and unchanged readback. Repeat the exercise to start with fresh zero bytes."
        : "Open File transfers > File activity. Compare the two uploads and downloads, the delete request and the rejected final download. Select Related retained files; four payload occurrences are expected if retention completed. Export a .bin and inspect its bytes, not execute it.";
}
