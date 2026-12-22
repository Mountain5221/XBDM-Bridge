using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using XbdmBridge.Core;

namespace XbdmBridge.Server;

public sealed record RetainedDownload(Guid ArtifactId, SessionId Session, ConnectionId Connection,
    string Mode, string CaptureFile, long RequestSequence, long? RequestOffset, string RemotePath,
    long ResponseOffset, long ResponseBytes, long PayloadOffset, long FirstResponseSequence, long LastResponseSequence,
    uint DeclaredLength, int RetainedLength, string Sha256, bool FrameComplete,
    string DeliveryOutcome, long? CaptureWideUnconfirmedForwardBytes,
    bool CaptureFinalized, long? CaptureLostEvents, bool CaptureStorageError);

public sealed record RetainedDownloadResult(string Path, RetainedDownload Metadata);

/// <summary>Explicit offline retention of one evidence-supported GETFILE frame.
/// No network, file execution, virtual filesystem mutation or remote path mapping.</summary>
public static class DownloadRetention
{
    public const int MaxPayloadBytes = 16 * 1024 * 1024;
    public const long MaxStoreBytes = 256L * 1024 * 1024;
    public const int MaxArtifacts = 1024;
    private const int MaxStatusBytes = 16385;
    private const int MaxWireBytes = MaxPayloadBytes + MaxStatusBytes + 4;

    public static RetainedDownloadResult Retain(string capturePath, long requestSequence,
        string localDirectory, long? requestOffset = null, CancellationToken cancellation = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(requestSequence);
        if (requestOffset is < 0) throw new ArgumentOutOfRangeException(nameof(requestOffset));
        cancellation.ThrowIfCancellationRequested();
        if (!Path.GetExtension(capturePath).Equals(".jsonl", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Initial retention supports stopped JSONL journals only.");

        // Hold the same read-only sharing lease over all passes on Windows.
        using var lease = new FileStream(capturePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        bool simulator = ProxyJournalReader.IsSimulatorJournal(capturePath, cancellation);
        using var wire = new MemoryStream();
        var source = simulator
            ? ReadSimulator(capturePath, requestSequence, requestOffset, wire, cancellation)
            : ReadProxy(capturePath, requestSequence, requestOffset, wire, cancellation);

        var frame = wire.GetBuffer().AsSpan(0, checked((int)wire.Length));
        int statusEnd = frame.IndexOf("\r\n"u8);
        if (statusEnd < 5 || statusEnd + 2 > MaxStatusBytes || !frame.StartsWith("203- "u8))
            throw new InvalidDataException("No supported GETFILE 203 status in the retained response.");
        foreach (byte b in frame[..statusEnd])
            if (b is < 32 or > 126) throw new InvalidDataException("Invalid GETFILE status line.");
        int header = statusEnd + 2;
        if (frame.Length < header + 4)
            throw new InvalidDataException("GETFILE length prefix is incomplete; retain the original journal.");
        uint declared = BinaryPrimitives.ReadUInt32LittleEndian(frame.Slice(header, 4));
        if (declared > MaxPayloadBytes)
            throw new InvalidDataException("GETFILE exceeds the 16 MiB retention limit.");
        var payload = frame[(header + 4)..];
        if (payload.Length > declared)
            throw new InvalidDataException("Response contains bytes beyond the declared GETFILE payload.");
        bool complete = payload.Length == declared;
        if (source.FramedResponse is bool framed && framed != complete)
            throw new InvalidDataException("GETFILE decoder and retained frame disagree.");

        var journal = source.Journal;
        var metadata = new RetainedDownload(Guid.NewGuid(), journal.Session, source.Connection,
            simulator ? "simulator" : "proxy", Path.GetFileName(capturePath), requestSequence,
            source.RequestOffset, source.RemotePath, source.ResponseOffset, wire.Length,
            checked(source.ResponseOffset + header + 4), source.FirstSequence,
            source.LastSequence, declared, payload.Length, Convert.ToHexString(SHA256.HashData(payload)),
            complete, source.Outcome, source.Unconfirmed, journal.Finalized, journal.LostEvents,
            journal.StorageError is not null);
        return SaveNew(localDirectory, metadata, payload.ToArray(), cancellation);
    }

    private sealed record Source(ProxyJournalSummary Journal, ConnectionId Connection,
        long? RequestOffset, string RemotePath, long ResponseOffset, long FirstSequence,
        long LastSequence, string Outcome, long? Unconfirmed, bool? FramedResponse);

    private static string GetRemotePath(string command)
    {
        var request = XbdmArguments.SplitCommand(command);
        if (!request.Verb.Equals("getfile", StringComparison.OrdinalIgnoreCase) ||
            !XbdmArguments.TryParse(request.Arguments, out var args) ||
            args.Count != 1 || !args.TryGetValue("name", out var name) || string.IsNullOrEmpty(name))
            throw new InvalidDataException("Selected request is not a supported GETFILE name argument.");
        return name; // Evidence only: never passed to host filesystem APIs.
    }

    private static void Append(MemoryStream wire, ReadOnlySpan<byte> bytes)
    {
        if (wire.Length + bytes.Length > MaxWireBytes)
            throw new InvalidDataException("GETFILE wire range exceeds the retention limit.");
        wire.Write(bytes);
    }

    private static Source ReadProxy(string path, long sequence, long? offset,
        MemoryStream wire, CancellationToken cancellation)
    {
        var (row, report) = ProxyDiscovery.FindGetFile(path, sequence, offset, cancellation);
        if (row.Status != 203 || row.ResponseOffset is not long responseOffset ||
            row.ResponseSequence is not long first || row.ResponseEndSequence is not long last ||
            row.RequestBytes is < 3 or > 16385 || row.ResponseBytes is < 1 or > MaxWireBytes)
            throw new InvalidDataException("Selected GETFILE has no bounded supported binary response.");

        var request = new byte[row.RequestBytes];
        int requestCount = 0;
        var verified = ProxyCaptureReader.Read(path, entry =>
        {
            if (entry.Connection != row.Connection || entry.Traffic is not { } traffic) return;
            bool inbound = traffic.Direction == TrafficDirection.ClientToSimulator;
            long start = inbound ? row.RequestOffset : responseOffset;
            long length = inbound ? row.RequestBytes : row.ResponseBytes;
            long from = Math.Max(start, traffic.Offset);
            long to = Math.Min(checked(start + length), checked(traffic.Offset + traffic.Length));
            if (to <= from) return;
            long expected = inbound ? requestCount : wire.Length;
            if (from - start != expected || (!inbound && requestCount != request.Length))
                throw new InvalidDataException("GETFILE source range is discontinuous or precedes its request.");
            var bytes = Convert.FromHexString(entry.Hex!);
            var piece = bytes.AsSpan(checked((int)(from - traffic.Offset)), checked((int)(to - from)));
            if (inbound)
            {
                piece.CopyTo(request.AsSpan(requestCount));
                requestCount += piece.Length;
            }
            else Append(wire, piece);
        }, cancellation);
        if (verified != report.Journal || requestCount != request.Length || wire.Length != row.ResponseBytes ||
            !request.AsSpan().EndsWith("\r\n"u8))
            throw new InvalidDataException("GETFILE source range changed or is missing.");
        string remote = GetRemotePath(Encoding.ASCII.GetString(request.AsSpan(0, request.Length - 2)));
        return new(verified, row.Connection, row.RequestOffset, remote, responseOffset, first, last,
            row.Outcome + "; forwarding count is capture-wide, not peer receipt",
            report.UnconfirmedForwardBytes, row.Outcome == "Framed response");
    }

    private static Source ReadSimulator(string path, long sequence, long? offset,
        MemoryStream wire, CancellationToken cancellation)
    {
        if (offset is not null) throw new ArgumentException("Simulator selection uses request event sequence only.");
        CaptureEntry? request = null;
        string? remote = null;
        string outcome = "no terminal request event retained";
        bool decision = false, terminal = false;
        long? start = null, first = null, last = null;
        var summary = ProxyJournalReader.ReadSimulator(path, entry =>
        {
            if (entry.Sequence == sequence)
            {
                if (entry.Kind != "request" || entry.Request is null || entry.Detail is null)
                    throw new InvalidDataException("Select a simulator request event sequence.");
                remote = GetRemotePath(entry.Detail);
                request = entry;
                return;
            }
            if (request is null || entry.Connection != request.Connection || entry.Request != request.Request) return;
            if (entry.Kind == "decision")
            {
                if (decision || terminal) throw new InvalidDataException("Invalid duplicate or late decision.");
                decision = true;
            }
            if (entry.Traffic is { Direction: TrafficDirection.SimulatorToClient } traffic)
            {
                if (!decision || terminal) throw new InvalidDataException("Response outside selected decision interval.");
                start ??= traffic.Offset;
                first ??= entry.Sequence;
                last = entry.Sequence;
                if (traffic.Offset != checked(start.Value + wire.Length))
                    throw new InvalidDataException("GETFILE response range is discontinuous.");
                Append(wire, Convert.FromHexString(entry.Hex!));
            }
            if (entry.Kind is "request-sent" or "request-failed" or "request-timeout" or
                "request-canceled" or "request-disconnected" or "request-unmatched")
            {
                if (terminal) throw new InvalidDataException("Duplicate terminal request event.");
                terminal = true;
                outcome = entry.Kind;
            }
        }, cancellation);
        if (request is null || remote is null || start is null || first is null || last is null)
            throw new InvalidDataException("No tagged GETFILE response retained for this simulator request.");
        return new(summary, request.Connection, null, remote, start.Value, first.Value, last.Value,
            outcome + "; recorded socket send is not peer receipt", null, null);
    }

    private sealed record Artifact<T>(int Schema, T Metadata, byte[] Payload);

    private static RetainedDownloadResult SaveNew(string directory, RetainedDownload metadata,
        byte[] payload, CancellationToken cancellation) =>
        new(SaveArtifact(directory, metadata.ArtifactId, metadata, payload, cancellation), metadata);

    internal static string SaveArtifact<T>(string directory, Guid artifactId, T metadata,
        byte[] payload, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        directory = Path.GetFullPath(directory);
        Directory.CreateDirectory(directory);
        // Serialize writers in this directory and include orphan staging files in the quota.
        // The local directory must be controlled by the researcher, not an untrusted client.
        using var storeLock = new FileStream(Path.Combine(directory, ".retention.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        long existingBytes = 0;
        int count = 0;
        foreach (string file in Directory.EnumerateFiles(directory))
        {
            cancellation.ThrowIfCancellationRequested();
            if (Path.GetFileName(file) == ".retention.lock") continue;
            if (++count >= MaxArtifacts || (existingBytes += new FileInfo(file).Length) >= MaxStoreBytes)
                throw new InvalidDataException("Local artifact store quota reached; no files were removed.");
        }
        string id = artifactId.ToString("N");
        string destination = Path.Combine(directory, id + ".local.json");
        string staging = Path.Combine(directory, id + ".tmp");
        bool created = false;
        try
        {
            using (var stream = new FileStream(staging, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(stream, new Artifact<T>(1, metadata, payload));
                if (stream.Length > MaxStoreBytes - existingBytes)
                    throw new InvalidDataException("Local artifact store byte quota reached.");
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(staging, destination);
            created = false;
            return destination;
        }
        finally { if (created) File.Delete(staging); }
    }
}
