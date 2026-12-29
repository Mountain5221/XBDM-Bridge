using System.Text;
using System.Text.Json;
using XbdmBridge.Core;

namespace XbdmBridge.Server;

/// <summary>Local append-only capture journal. Caller serializes all access. Each event is one
/// JSON line in original sequence order. A missing footer means an unfinished recording.</summary>
internal sealed class ProxyCaptureJournal
{
    internal const string ProxyFormat = "xbdmbridge-proxy-journal";
    internal const string SimulatorFormat = "xbdmbridge-simulator-journal";
    internal const int RawLimit = 1024 * 1024 * 1024;
    internal const int EventLimit = 4_000_000;
    internal const long FileLimit = 4L * 1024 * 1024 * 1024;
    private const int FooterReserve = 1024;
    private readonly Stream _stream;
    private readonly long _fileLimit;
    private bool _closed;
    private bool _failed;
    public string Path { get; }
    public long BytesWritten { get; private set; }
    public bool Finalized { get; private set; }

    internal ProxyCaptureJournal(string directory, SessionId session, bool simulator = false)
        : this(Create(directory, session, simulator), session, FileLimit, simulator) { }

    // Stream seam for deterministic storage-failure tests; production always creates a new file.
    internal ProxyCaptureJournal((string Path, Stream Stream) destination, SessionId session, long fileLimit, bool simulator = false)
    {
        Path = destination.Path;
        _stream = destination.Stream;
        _fileLimit = fileLimit;
        try
        {
            WriteLine(new { format = simulator ? SimulatorFormat : ProxyFormat, schema = 1, session }, reserveFooter: true);
        }
        catch
        {
            _stream.Dispose();
            throw;
        }
    }

    private static (string Path, Stream Stream) Create(string directory, SessionId session, bool simulator)
    {
        Directory.CreateDirectory(directory);
        string path = System.IO.Path.Combine(directory,
            $"{(simulator ? "simulator" : "proxy")}-{DateTime.UtcNow:yyyyMMdd-HHmmss-fff}-{session.Value:N}.jsonl");
        return (path, new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read, 65536));
    }

    public void Append(CaptureEntry entry)
    {
        if (_closed || _failed) throw new IOException("Proxy journal is not writable.");
        WriteLine(entry, reserveFooter: true);
    }

    private void WriteLine<T>(T value, bool reserveFooter)
    {
        byte[] encoded = JsonSerializer.SerializeToUtf8Bytes(value);
        if (BytesWritten + encoded.Length + 1 > _fileLimit - (reserveFooter ? FooterReserve : 0))
            throw new InvalidDataException("Proxy journal encoded-byte limit reached.");
        try
        {
            _stream.Write(encoded);
            _stream.WriteByte((byte)'\n');
            // Flush to OS before forwarding. This is not a per-record power-loss guarantee.
            _stream.Flush();
            BytesWritten += encoded.Length + 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _failed = true;
            throw;
        }
    }

    public void Complete(int retainedEvents, int rawBytes, long lostEvents, string? storageError)
    {
        if (_closed) return;
        _closed = true;
        try
        {
            if (!_failed)
            {
                WriteLine(new { kind = "journal-end", retainedEvents, rawBytes, lostEvents, storageError },
                    reserveFooter: false);
                if (_stream is FileStream file) file.Flush(flushToDisk: true);
                Finalized = true;
            }
        }
        finally { _stream.Dispose(); }
    }

    // Only used to retain compatibility with the deliberately small schema-1 archive.
    // Called under the recorder lock; never loads a large journal.
    public CaptureEntry[] ReadSmallPrefix(int count)
    {
        if (count > SessionArchive.MaxEntries)
            throw new InvalidDataException("Large capture is already saved as a JSONL journal.");
        using var file = new FileStream(Path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(file, Encoding.UTF8);
        if (reader.ReadLine() is null) throw new InvalidDataException("Missing proxy journal header.");
        var entries = new CaptureEntry[count];
        for (int i = 0; i < count; i++)
        {
            string line = reader.ReadLine() ?? throw new InvalidDataException("Incomplete journal prefix.");
            entries[i] = JsonSerializer.Deserialize<CaptureEntry>(line)
                ?? throw new InvalidDataException("Missing journal entry.");
            if (entries[i].Sequence != i) throw new InvalidDataException("Journal sequence mismatch.");
        }
        return entries;
    }
}
