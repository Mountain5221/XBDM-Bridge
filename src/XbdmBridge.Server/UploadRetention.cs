using System.Security.Cryptography;
using XbdmBridge.Core;

namespace XbdmBridge.Server;

public sealed record RetainedUpload(Guid ArtifactId, SessionId Session, ConnectionId Connection,
    string Mode, string CaptureFile, long RequestSequence, long? RequestOffset, string RemotePath,
    long? PayloadOffset, long? FirstPayloadSequence, long? LastPayloadSequence,
    uint DeclaredLength, int RetainedLength, string Sha256, bool PayloadComplete,
    int? TerminalStatus, string Outcome, long? CaptureWideUnconfirmedForwardBytes,
    bool CaptureFinalized, long? CaptureLostEvents, bool CaptureStorageError);

public sealed record RetainedUploadResult(string Path, RetainedUpload Metadata);

/// <summary>Retain a source-backed SENDFILE from recorded proxy or simulator traffic.
/// The relay, remote filesystem, and source journal are never modified.</summary>
public static class UploadRetention
{
    public static RetainedUploadResult Retain(string capturePath, long requestSequence,
        string localDirectory, long? requestOffset = null, CancellationToken cancellation = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(requestSequence);
        if (requestOffset is < 0) throw new ArgumentOutOfRangeException(nameof(requestOffset));
        cancellation.ThrowIfCancellationRequested();
        if (!Path.GetExtension(capturePath).Equals(".jsonl", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Upload retention supports stopped JSONL journals only.");
        using var lease = new FileStream(capturePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (ProxyJournalReader.IsSimulatorJournal(capturePath, cancellation))
            return RetainSimulator(capturePath, requestSequence, localDirectory, requestOffset, cancellation);
        var (row, report) = ProxyDiscovery.FindFileTransfer(capturePath, requestSequence,
            requestOffset, "sendfile", cancellation);
        var upload = row.Upload ?? throw new InvalidDataException("No supported SENDFILE handshake at selected coordinates.");
        if (upload.DeclaredLength > DownloadRetention.MaxPayloadBytes ||
            upload.RetainedBytes < 0 || upload.RetainedBytes > upload.DeclaredLength)
            throw new InvalidDataException("Upload exceeds the bounded retention limit.");
        if (upload.PayloadComplete != (upload.RetainedBytes == upload.DeclaredLength))
            throw new InvalidDataException("Upload decoder reported inconsistent lengths.");

        byte[] payload = new byte[checked((int)upload.RetainedBytes)];
        int copied = 0;
        long? first = null, last = null;
        var verified = ProxyCaptureReader.Read(capturePath, entry =>
        {
            if (entry.Connection != row.Connection ||
                entry.Traffic is not { Direction: TrafficDirection.ClientToSimulator } traffic) return;
            long from = Math.Max(upload.PayloadOffset, traffic.Offset);
            long to = Math.Min(checked(upload.PayloadOffset + upload.RetainedBytes),
                checked(traffic.Offset + traffic.Length));
            if (to <= from) return;
            if (from - upload.PayloadOffset != copied)
                throw new InvalidDataException("Upload payload range is discontinuous.");
            var bytes = Convert.FromHexString(entry.Hex!);
            int count = checked((int)(to - from));
            bytes.AsSpan(checked((int)(from - traffic.Offset)), count).CopyTo(payload.AsSpan(copied));
            copied += count;
            first ??= entry.Sequence;
            last = entry.Sequence;
        }, cancellation);
        if (verified != report.Journal || copied != payload.Length ||
            first != upload.FirstPayloadSequence || last != upload.LastPayloadSequence)
            throw new InvalidDataException("Capture changed or selected upload bytes are missing.");

        var metadata = new RetainedUpload(Guid.NewGuid(), verified.Session, row.Connection,
            "proxy", Path.GetFileName(capturePath), row.RequestSequence, row.RequestOffset,
            upload.RemotePath, upload.PayloadOffset, first, last, upload.DeclaredLength,
            payload.Length, Convert.ToHexString(SHA256.HashData(payload)), upload.PayloadComplete,
            upload.TerminalStatusObserved ? row.Status : null, row.Outcome,
            report.UnconfirmedForwardBytes, verified.Finalized, verified.LostEvents,
            verified.StorageError is not null);
        string destination = DownloadRetention.SaveArtifact(localDirectory, metadata.ArtifactId,
            metadata, payload, cancellation);
        return new(destination, metadata);
    }

    private static RetainedUploadResult RetainSimulator(string capturePath, long sequence,
        string localDirectory, long? requestOffset, CancellationToken cancellation)
    {
        if (requestOffset is not null)
            throw new ArgumentException("Simulator selection uses the request event sequence, not a raw offset.");
        CaptureEntry? request = null;
        string? remote = null;
        uint declared = 0;
        bool ready = false, complete = false, terminal = false;
        string outcome = "Unresolved: no terminal request event retained";
        long? offset = null, first = null, last = null;
        using var payload = new MemoryStream();
        using var readiness = new MemoryStream();
        using var final = new MemoryStream();
        var summary = ProxyJournalReader.ReadSimulator(capturePath, entry =>
        {
            if (entry.Sequence == sequence)
            {
                if (entry.Kind != "request" || entry.Request is null || entry.Detail is null)
                    throw new InvalidDataException("Select a simulator request event.");
                var parsed = XbdmArguments.SplitCommand(entry.Detail);
                if (!parsed.Verb.Equals("sendfile", StringComparison.OrdinalIgnoreCase) ||
                    !XbdmArguments.TryParse(parsed.Arguments, out var args) || args.Count != 2 ||
                    !args.TryGetValue("name", out var name) || string.IsNullOrEmpty(name) ||
                    !args.TryGetUInt32("length", out declared) ||
                    declared is 0 or > SimulatorFileRules.MaxUploadBytes)
                    throw new InvalidDataException("Unsupported simulator SENDFILE request.");
                remote = name;
                request = entry;
                return;
            }
            if (request is null || entry.Connection != request.Connection || entry.Request != request.Request) return;
            if (entry.Kind == "upload-ready")
            {
                if (ready || terminal) throw new InvalidDataException("Invalid upload readiness event.");
                ready = true;
            }
            if (entry.Kind == "upload-complete")
            {
                if (!ready || complete || terminal || payload.Length != declared)
                    throw new InvalidDataException("Invalid upload completion event.");
                complete = true;
            }
            if (entry.Traffic is { } traffic)
            {
                if (!ready || terminal) throw new InvalidDataException("Raw transfer outside upload interval.");
                byte[] bytes = Convert.FromHexString(entry.Hex!);
                if (traffic.Direction == TrafficDirection.ClientToSimulator)
                {
                    if (complete || payload.Length + bytes.Length > declared ||
                        !readiness.ToArray().AsSpan().SequenceEqual("204- send binary data\r\n"u8))
                        throw new InvalidDataException("Upload payload precedes readiness or exceeds declared length.");
                    offset ??= traffic.Offset;
                    if (traffic.Offset != checked(offset.Value + payload.Length))
                        throw new InvalidDataException("Discontinuous upload payload.");
                    payload.Write(bytes);
                    first ??= entry.Sequence;
                    last = entry.Sequence;
                }
                else
                {
                    var target = complete ? final : readiness;
                    if (target.Length + bytes.Length > 1024)
                        throw new InvalidDataException("Upload status exceeds the supported bound.");
                    target.Write(bytes);
                }
            }
            if (entry.Kind is "request-sent" or "request-failed" or "request-timeout" or
                "request-canceled" or "request-disconnected" or "request-unmatched")
            {
                if (terminal) throw new InvalidDataException("Duplicate terminal request event.");
                terminal = true;
                outcome = entry.Kind;
            }
        }, cancellation);
        if (request is null || remote is null || !ready ||
            !readiness.ToArray().AsSpan().SequenceEqual("204- send binary data\r\n"u8))
            throw new InvalidDataException("No fully recorded typed SENDFILE readiness response.");
        byte[] finalBytes = final.ToArray();
        int? status = finalBytes.AsSpan().SequenceEqual("200- OK\r\n"u8) ? 200 :
            finalBytes.AsSpan().SequenceEqual("414- access denied\r\n"u8) ? 414 : null;
        if (outcome == "request-sent" && (!complete || status is null))
            throw new InvalidDataException("Recorded request completion lacks a full terminal status.");
        byte[] retained = payload.ToArray();
        var metadata = new RetainedUpload(Guid.NewGuid(), summary.Session, request.Connection,
            "simulator", Path.GetFileName(capturePath), sequence, null, remote, offset, first, last,
            declared, retained.Length, Convert.ToHexString(SHA256.HashData(retained)),
            retained.Length == declared, status, outcome + "; recorded socket send is not peer receipt",
            null, summary.Finalized, summary.LostEvents, summary.StorageError is not null);
        string destination = DownloadRetention.SaveArtifact(localDirectory, metadata.ArtifactId,
            metadata, retained, cancellation);
        return new(destination, metadata);
    }
}
