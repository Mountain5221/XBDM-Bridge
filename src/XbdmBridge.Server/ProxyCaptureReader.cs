using XbdmBridge.Core;

namespace XbdmBridge.Server;

/// <summary>Read only proxy evidence, preserving the original archive and its event coordinates.
/// JSONL is streaming; legacy JSON uses the existing size-bounded archive reader.</summary>
internal static class ProxyCaptureReader
{
    public static ProxyJournalSummary Read(string path, Action<CaptureEntry> visit,
        CancellationToken cancellation, bool allowSimulatorJournal = false)
    {
        if (Path.GetExtension(path).Equals(".jsonl", StringComparison.OrdinalIgnoreCase))
        {
            if (allowSimulatorJournal && ProxyJournalReader.IsSimulatorJournal(path, cancellation))
                return ProxyJournalReader.ReadSimulator(path, visit, cancellation);
            return ProxyJournalReader.Read(path, visit, cancellation);
        }
        if (!Path.GetExtension(path).Equals(".json", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Select a proxy JSON archive or JSONL journal.");

        return ReadArchive(SessionArchive.Load(path, cancellation), visit, cancellation);
    }

    internal static ProxyJournalSummary ReadArchive(ResearchSession session, Action<CaptureEntry> visit,
        CancellationToken cancellation)
    {
        if (session.Entries.Count == 0 || session.Entries[0].Kind != "proxy-session")
            throw new InvalidDataException("This is not a proxy recording. Use activity or timeline for portable archives and older simulator recordings.");

        var active = new Dictionary<ConnectionId, (long In, long Out)>();
        long rawBytes = 0;
        foreach (var entry in session.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            if (entry.Kind == "connected")
            {
                if (entry.Connection.Value == Guid.Empty || active.Count >= 64 ||
                    !active.TryAdd(entry.Connection, (0, 0)))
                    throw new InvalidDataException("Invalid or excessive active connections.");
            }
            if (entry.Traffic is { } traffic)
            {
                if (traffic.Length > 16384 ||
                    !active.TryGetValue(entry.Connection, out var offsets))
                    throw new InvalidDataException($"Invalid proxy raw event at sequence {entry.Sequence}.");
                bool inbound = traffic.Direction == TrafficDirection.ClientToSimulator;
                if (traffic.Offset != (inbound ? offsets.In : offsets.Out))
                    throw new InvalidDataException($"Noncontiguous proxy stream at sequence {entry.Sequence}.");
                active[entry.Connection] = inbound ? (traffic.Offset + traffic.Length, offsets.Out)
                    : (offsets.In, traffic.Offset + traffic.Length);
                rawBytes += traffic.Length;
            }
            if (entry.Kind == "closed" && !active.Remove(entry.Connection))
                throw new InvalidDataException("Unknown closed connection.");
            visit(entry);
        }
        // A portable snapshot may have been taken while a listener was active.
        // Its loss count is known, but it has no orderly-stop journal footer.
        return new(session.Id, session.Entries.Count, rawBytes, false,
            session.LostEvents, null, false);
    }
}
