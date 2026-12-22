using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using XbdmBridge.Core;

namespace XbdmBridge.Server;

public sealed record RetainedFileRow(string LocalPath, Guid ArtifactId, SessionId Session,
    string Mode, string CaptureFile, string Direction, string RemotePath, long RequestSequence,
    long? RequestOffset, uint DeclaredLength, int RetainedLength, bool Complete, string Sha256,
    string Outcome, bool CaptureFinalized, long? CaptureLostEvents, bool CaptureStorageError)
{
    public string Completeness => Complete ? "Complete payload" : "Partial payload";
    public string SuggestedName => ArtifactId.ToString("N") + (Complete ? ".bin" : ".partial.bin");
}

public sealed record RetainedFileCatalogResult(IReadOnlyList<RetainedFileRow> Rows, int InvalidArtifacts, bool Limited);

/// <summary>Bounded offline catalog. Hashes establish internal payload consistency, not authenticity.</summary>
public static class RetainedFileCatalog
{
    private const long MaxArtifactBytes = 24L * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        MaxDepth = 12, AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    private sealed record Artifact<T>(int Schema, T Metadata, byte[] Payload);

    public static RetainedFileCatalogResult Browse(string directory, CancellationToken cancellation = default)
    {
        cancellation.ThrowIfCancellationRequested();
        var rows = new List<RetainedFileRow>();
        if (!Directory.Exists(directory)) return new(rows.AsReadOnly(), 0, false);
        int visited = 0, invalid = 0;
        long bytes = 0;
        bool limited = false;
        foreach (string path in Directory.EnumerateFiles(directory, "*.local.json"))
        {
            cancellation.ThrowIfCancellationRequested();
            if (visited++ >= DownloadRetention.MaxArtifacts) { limited = true; break; }
            try
            {
                var info = new FileInfo(path);
                if (info.Length > DownloadRetention.MaxStoreBytes - bytes) { limited = true; break; }
                bytes += info.Length;
                rows.Add(Read(path, cancellation).Row);
            }
            catch (Exception ex) when (ExpectedFailures.IsLocalData(ex))
            { invalid++; }
        }
        return new(rows.OrderBy(row => row.RemotePath, StringComparer.OrdinalIgnoreCase)
            .ThenBy(row => row.Session.ToString(), StringComparer.Ordinal)
            .ThenBy(row => row.RequestSequence).ThenBy(row => row.ArtifactId).ToArray(), invalid, limited);
    }

    private static (RetainedFileRow Row, byte[] Payload) Read(string path, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length is < 1 or > MaxArtifactBytes)
            throw new InvalidDataException("Artifact size outside supported limit.");
        try
        {
            using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { MaxDepth = 12 });
            var root = document.RootElement;
            var metadata = root.GetProperty("Metadata");
            RetainedFileRow row;
            byte[] payload;
            if (metadata.TryGetProperty("FrameComplete", out _))
            {
                var item = root.Deserialize<Artifact<RetainedDownload>>(Options) ??
                    throw new InvalidDataException("Missing download artifact.");
                if (item.Schema != 1 || item.Metadata is null || item.Payload is null)
                    throw new InvalidDataException("Unsupported download artifact.");
                var m = item.Metadata;
                row = new(path, m.ArtifactId, m.Session, m.Mode, m.CaptureFile, "Download", m.RemotePath,
                    m.RequestSequence, m.RequestOffset, m.DeclaredLength, m.RetainedLength, m.FrameComplete,
                    m.Sha256, m.DeliveryOutcome, m.CaptureFinalized, m.CaptureLostEvents, m.CaptureStorageError);
                payload = item.Payload;
            }
            else
            {
                var item = root.Deserialize<Artifact<RetainedUpload>>(Options) ??
                    throw new InvalidDataException("Missing upload artifact.");
                if (item.Schema != 1 || item.Metadata is null || item.Payload is null)
                    throw new InvalidDataException("Unsupported upload artifact.");
                var m = item.Metadata;
                row = new(path, m.ArtifactId, m.Session, m.Mode, m.CaptureFile, "Upload", m.RemotePath,
                    m.RequestSequence, m.RequestOffset, m.DeclaredLength, m.RetainedLength, m.PayloadComplete,
                    m.Sha256, $"Terminal status: {m.TerminalStatus?.ToString() ?? "not observed"}; {m.Outcome}",
                    m.CaptureFinalized, m.CaptureLostEvents, m.CaptureStorageError);
                payload = item.Payload;
            }
            if (row.ArtifactId == Guid.Empty || row.Session.Value == Guid.Empty ||
                row.Mode is not ("simulator" or "proxy") ||
                string.IsNullOrWhiteSpace(row.RemotePath) || string.IsNullOrWhiteSpace(row.CaptureFile) ||
                row.RequestSequence < 0 || row.RequestOffset is < 0 || row.CaptureLostEvents is < 0 ||
                row.DeclaredLength > DownloadRetention.MaxPayloadBytes ||
                row.RetainedLength != payload.Length || payload.Length > row.DeclaredLength ||
                row.Complete != (payload.Length == row.DeclaredLength) ||
                !string.Equals(row.Sha256, Convert.ToHexString(SHA256.HashData(payload)), StringComparison.OrdinalIgnoreCase) ||
                !Path.GetFileName(path).Equals(row.ArtifactId.ToString("N") + ".local.json", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Artifact identity, lengths or SHA-256 do not match.");
            cancellation.ThrowIfCancellationRequested();
            return (row, payload);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { throw new InvalidDataException("Malformed retained artifact.", ex); }
    }

    public static void ExportNew(RetainedFileRow selected, string destination, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(selected);
        if (!Path.IsPathFullyQualified(destination) || !destination.EndsWith(".bin", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a full destination ending in .bin.");
        var current = Read(selected.LocalPath, cancellation);
        if (current.Row != selected) throw new InvalidDataException("Artifact changed; refresh the catalog.");
        var staging = Path.Combine(Path.GetDirectoryName(destination)!, Guid.NewGuid().ToString("N") + ".tmp");
        bool created = false;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                stream.Write(current.Payload);
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(staging, destination);
            created = false;
        }
        finally { if (created) File.Delete(staging); }
    }
}
