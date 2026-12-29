using System.Buffers.Binary;
using System.Text;
using XbdmBridge.Core;

namespace XbdmBridge.Server;

public sealed record ProxyCommandSummary(string Command, long Requests, long Complete,
    long Errors, long Unresolved, long PayloadBytes);
/// <summary>Source record at which offline decoding stopped for a connection.</summary>
public sealed record ProxyDecoderStop(ConnectionId Connection, long SourceSequence);

public sealed record ProxyDiscoveryReport(ProxyJournalSummary Journal,
    IReadOnlyList<ProxyCommandSummary> Commands, int Connections,
    int Markers, int UnsupportedStreams, long Notifications,
    long UnconfirmedForwardBytes)
{
    public IReadOnlyList<ProxyDecoderStop> DecoderStops { get; init; } = Array.Empty<ProxyDecoderStop>();
}

/// <summary>Conservative offline projection of received streams, not proof of peer receipt.
/// Aggregate analysis omits arguments and contents; the separate local inspector exposes bounded private previews.</summary>
public sealed record ProxyUploadRange(string RemotePath, uint DeclaredLength, long PayloadOffset,
    long? FirstPayloadSequence, long? LastPayloadSequence, long RetainedBytes, bool PayloadComplete,
    bool TerminalStatusObserved);

public sealed record ProxyTransactionRow(string Command, string RequestPreview, string Marker,
    long? MarkerSequence, ConnectionId Connection, long RequestSequence, long RequestEndSequence,
    long RequestOffset, int RequestBytes, TimeSpan RequestElapsed, long? ResponseSequence,
    long? ResponseEndSequence, long? ResponseOffset, long ResponseBytes, TimeSpan? ResponseElapsed,
    int? Status, string Outcome, long PayloadBytes, string ResponsePreview, string BinaryPreview)
{
    public ProxyUploadRange? Upload { get; init; }
    public bool ResponsePreviewTruncated { get; init; }
    public double? DurationMs => ResponseElapsed is { } end ? (end - RequestElapsed).TotalMilliseconds : null;
}

public sealed record ProxyTransactionPage(ProxyDiscoveryReport Report,
    IReadOnlyList<ProxyTransactionRow> Rows, long MatchingCount, long Skip)
{
    public ActivityInterval? Scope { get; init; }
    public long UnparsedRequests { get; init; }
}

public static class ProxyDiscovery
{
    internal const int MaxDecoderStops = 100;
    private const int MaxCommands = 512;
    private const int MaxPending = 64;
    private const int MaxLine = 16384;
    private const long MaxBinary = 1024L * 1024 * 1024;

    public static ProxyDiscoveryReport Analyze(string path, CancellationToken cancellation = default)
    {
        var decoder = new Decoder();
        var journal = ProxyCaptureReader.Read(path, decoder.Accept, cancellation);
        return decoder.Finish(journal);
    }

    public static ProxyTransactionPage Inspect(string path, string command = "", string marker = "",
        long skip = 0, int take = 200, CancellationToken cancellation = default) =>
        Query(path, new(command, marker), skip, take, cancellation);

    public static ProxyTransactionPage Query(string path, ProxyTransactionFilter filter,
        long skip = 0, int take = 200, CancellationToken cancellation = default)
    {
        ArgumentNullException.ThrowIfNull(filter);
        filter.Validate();
        if (skip < 0 || take is < 1 or > 200)
            throw new ArgumentOutOfRangeException(nameof(take), "Invalid transaction page or filter.");
        cancellation.ThrowIfCancellationRequested();
        using var lease = filter.Investigation > 0
            ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read) : null;
        var (scope, original) = filter.Investigation > 0
            ? GuidedActivity.SelectProxyScope(path, filter.Investigation, cancellation)
            : (null, null);
        long matches = 0, unparsed = 0;
        var rows = new List<ProxyTransactionRow>(take);
        var decoder = new Decoder((row, line) =>
        {
            if (!filter.Matches(row, line, scope, ref unparsed)) return;
            if (matches++ >= skip && rows.Count < take) rows.Add(row);
        }, keepFullLine: filter.Argument is not null || filter.Address is not null || filter.Path is not null);
        var journal = ProxyCaptureReader.Read(path, decoder.Accept, cancellation);
        if (original is not null && original != journal)
            throw new InvalidDataException("Recording metadata changed; reopen it.");
        return new(decoder.Finish(journal), rows, matches, skip) { Scope = scope, UnparsedRequests = unparsed };
    }

    internal static ProxyDiscoveryReport ObserveTransactions(string path, Action<ProxyTransactionRow> observe,
        CancellationToken cancellation)
    {
        var decoder = new Decoder(observe);
        var journal = ProxyCaptureReader.Read(path, decoder.Accept, cancellation);
        return decoder.Finish(journal);
    }

    internal static ProxyDiscoveryReport ObserveTransactions(ResearchSession archive, Action<ProxyTransactionRow> observe,
        CancellationToken cancellation)
    {
        var decoder = new Decoder(observe);
        var journal = ProxyCaptureReader.ReadArchive(archive, decoder.Accept, cancellation);
        return decoder.Finish(journal);
    }

    internal static ProxyDiscoveryReport ObserveFileTransfers(string path, Action<ProxyTransactionRow> observe,
        CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(observe);
        var decoder = new Decoder(row =>
        {
            if (row.Command is "getfile" or "sendfile") observe(row);
        });
        var journal = ProxyCaptureReader.Read(path, decoder.Accept, cancellation);
        return decoder.Finish(journal);
    }

    // A raw event can contain more than one request. An optional stream offset
    // disambiguates selection without trusting a truncated request preview.
    internal static (ProxyTransactionRow Row, ProxyDiscoveryReport Report) FindGetFile(
        string path, long sequence, long? offset, CancellationToken cancellation) =>
        FindFileTransfer(path, sequence, offset, "getfile", cancellation);

    internal static (ProxyTransactionRow Row, ProxyDiscoveryReport Report) FindFileTransfer(
        string path, long sequence, long? offset, string verb, CancellationToken cancellation)
    {
        ProxyTransactionRow? match = null;
        var decoder = new Decoder(row =>
        {
            if (row.RequestSequence != sequence ||
                (offset is long exact && row.RequestOffset != exact) ||
                !row.Command.Equals(verb, StringComparison.OrdinalIgnoreCase)) return;
            if (match is not null)
                throw new InvalidDataException("Multiple matching requests start in this event; specify the request offset.");
            match = row;
        });
        var journal = ProxyCaptureReader.Read(path, decoder.Accept, cancellation);
        var report = decoder.Finish(journal);
        return (match ?? throw new InvalidDataException("No decoded file transfer at the selected coordinates."), report);
    }

    internal static (ProxyTransactionRow Row, ProxyDiscoveryReport Report) Reinspect(
        string path, ProxyTransactionRow selected, CancellationToken cancellation)
    {
        ProxyTransactionRow? match = null;
        var decoder = new Decoder(row =>
        {
            if (row.Connection != selected.Connection || row.RequestSequence != selected.RequestSequence ||
                row.RequestOffset != selected.RequestOffset) return;
            if (match is not null) throw new InvalidDataException("Ambiguous transaction coordinates.");
            match = row;
        });
        var journal = ProxyCaptureReader.Read(path, decoder.Accept, cancellation);
        var report = decoder.Finish(journal);
        if (match is null || match != selected)
            throw new InvalidDataException("Selected transaction no longer matches the capture. Reopen it.");
        return (match, report);
    }

    private sealed record Request(string Verb, Counts Counts, string Line, string Marker,
        long? MarkerSequence, long Sequence, long EndSequence, long Offset, int Bytes, TimeSpan Elapsed,
        string? UploadPath, uint? UploadLength);

    private sealed class Counts(string name)
    {
        public string Name { get; } = name;
        public long Requests, Complete, Errors, Unresolved, Payload;
        public ProxyCommandSummary Snapshot() => new(Name, Requests, Complete, Errors, Unresolved, Payload);
    }

    private enum Phase { Greeting, Status, Multiline, MemoryHeader, MemoryData, FileHeader,
        FileData, ScreenshotMetadata, ScreenshotData, UploadData, UploadFinal, Notifications, Unknown }

    private sealed class Decoder(Action<ProxyTransactionRow, string>? observe = null, bool keepFullLine = false)
    {
        public Decoder(Action<ProxyTransactionRow> observe) : this((row, _) => observe(row)) { }

        private ActionMarkerId? _markerId;
        private long? _markerSequence;
        private string _marker = "(unmarked)";

        public bool Inspecting => observe is not null;
        public string RequestText(string line) => !Inspecting ? "" : keepFullLine ? line : Preview(line, 1024);
        public void Emit(ProxyTransactionRow row, string line) => observe?.Invoke(row, line);
        public (long? Sequence, string Label) Marker(CaptureEntry entry) =>
            entry.Action is null ? (null, "(unmarked)") :
            entry.Action == _markerId ? (_markerSequence, _marker) : (null, "(unknown marker)");
        private readonly Dictionary<ConnectionId, Connection> _active = new();
        private readonly Dictionary<string, Counts> _commands = new(StringComparer.Ordinal);
        private readonly List<ProxyDecoderStop> _decoderStops = new();
        private int _connections, _markers, _unsupported;
        private long _notifications, _received, _forwarded;
        private readonly Counts _other = new("(other verbs)");

        public Counts Command(string verb)
        {
            if (_commands.TryGetValue(verb, out var existing)) return existing;
            if (_commands.Count >= MaxCommands) return _other;
            var counts = new Counts(verb);
            _commands.Add(verb, counts);
            return counts;
        }

        public void Unsupported(ConnectionId connection, long sequence)
        {
            _unsupported++;
            if (_decoderStops.Count < MaxDecoderStops)
                _decoderStops.Add(new(connection, sequence));
        }
        public void Notification() => _notifications++;

        public void Accept(CaptureEntry entry)
        {
            if (entry.Kind == "action")
            {
                _markers++;
                _markerId = entry.Action;
                _markerSequence = entry.Sequence;
                _marker = Preview(entry.Detail ?? "(unnamed marker)", 1024);
            }
            if (entry.Kind == "connected")
            {
                _active.Add(entry.Connection, new Connection(this, entry.Connection));
                _connections++;
            }
            if (entry.Kind == "closed" && _active.Remove(entry.Connection, out var ended))
                ended.End();
            if (entry.Traffic is { } traffic)
            {
                _received += traffic.Length;
                var bytes = Convert.FromHexString(entry.Hex!);
                if (traffic.Direction == TrafficDirection.ClientToSimulator)
                    _active[entry.Connection].Client(entry, bytes);
                else _active[entry.Connection].Server(entry, bytes);
            }
            if (entry.Kind == "proxy-forwarded")
            {
                if (entry.Detail is not { } detail ||
                    !_active.TryGetValue(entry.Connection, out var connection))
                    throw new InvalidDataException("Forward record has no active source stream.");
                // Validate the exact recorder format and the acknowledged source prefix.
                string[] fields = detail.Split("; ", StringSplitOptions.None);
                if (fields.Length != 3 ||
                    fields[0] is not ("proxy client-to-console" or "proxy console-to-client") ||
                    !fields[1].StartsWith("offset=", StringComparison.Ordinal) ||
                    !fields[2].StartsWith("length=", StringComparison.Ordinal) ||
                    !long.TryParse(fields[1].AsSpan(7), out long offset) ||
                    !int.TryParse(fields[2].AsSpan(7), out int length) || length <= 0 ||
                    !connection.Forward(fields[0] == "proxy client-to-console", offset, length))
                    throw new InvalidDataException("Invalid proxy forwarding record.");
                _forwarded += length;
            }
        }

        public ProxyDiscoveryReport Finish(ProxyJournalSummary journal)
        {
            foreach (var connection in _active.Values) connection.End();
            var commands = _commands.Values.Append(_other).Where(c => c.Requests > 0)
                .Select(c => c.Snapshot()).OrderByDescending(c => c.Requests)
                .ThenBy(c => c.Command, StringComparer.Ordinal).ToArray();
            return new(journal, commands, _connections, _markers, _unsupported, _notifications,
                _received - _forwarded)
            {
                DecoderStops = _decoderStops.Count == 0
                    ? Array.Empty<ProxyDecoderStop>()
                    : _decoderStops.AsReadOnly()
            };
        }
    }

    private static string Preview(string value, int max) =>
        value.Length <= max ? value : value[..(max - 1)] + "…";

    private sealed class Connection(Decoder owner, ConnectionId connection)
    {
        private readonly Queue<Request> _pending = new();
        private long _requestSequence, _requestOffset;
        private TimeSpan _requestElapsed;
        private string _requestMarker = "(unmarked)";
        private long? _requestMarkerSequence;
        private long? _responseSequence, _responseEndSequence, _responseOffset;
        private TimeSpan? _responseElapsed;
        private long _responseBytes;
        private int? _status;
        private ProxyUploadRange? _upload;
        private bool _uploadQueued;
        private readonly StringBuilder _responseText = new();
        private readonly List<byte> _binaryPreview = new(64);

        private void Received(CaptureEntry entry, int offset, int length)
        {
            if (!owner.Inspecting || _phase is Phase.Greeting or Phase.Notifications || _pending.Count == 0) return;
            _responseSequence ??= entry.Sequence;
            _responseOffset ??= entry.Traffic!.Offset + offset;
            _responseEndSequence = entry.Sequence;
            _responseElapsed = entry.Elapsed;
            _responseBytes += length;
        }

        private bool _responsePreviewTruncated;

        private void TextPreview(string line)
        {
            if (!owner.Inspecting) return;
            if (_responseText.Length >= 1024)
            {
                _responsePreviewTruncated = true;
                return;
            }
            if (_responseText.Length > 0) _responseText.Append('\n');
            int count = Math.Min(line.Length, 1024 - _responseText.Length);
            if (count < line.Length) _responsePreviewTruncated = true;
            _responseText.Append(line.AsSpan(0, count));
        }

        private void Emit(Request request, string outcome, bool hasResponse)
        {
            if (!owner.Inspecting) return;
            owner.Emit(new(request.Verb, Preview(request.Line, 1024), request.Marker, request.MarkerSequence,
                connection, request.Sequence, request.EndSequence, request.Offset, request.Bytes,
                request.Elapsed, hasResponse ? _responseSequence : null,
                hasResponse ? _responseEndSequence : null, hasResponse ? _responseOffset : null,
                hasResponse ? _responseBytes : 0, hasResponse ? _responseElapsed : null,
                hasResponse ? _status : null, outcome, hasResponse ? _payload : 0,
                hasResponse ? _responseText.ToString() : "",
                hasResponse ? Convert.ToHexString(_binaryPreview.ToArray()) : "")
                {
                    Upload = hasResponse ? _upload : null,
                    ResponsePreviewTruncated = hasResponse && _responsePreviewTruncated
                }, request.Line);
        }

        private void ResetResponse()
        {
            _responseSequence = _responseEndSequence = _responseOffset = null;
            _responseElapsed = null;
            _responseBytes = 0;
            _status = null;
            _upload = null;
            _responseText.Clear();
            _responsePreviewTruncated = false;
            _binaryPreview.Clear();
            _payload = 0;
        }
        private readonly List<byte> _clientLine = new();
        private readonly List<byte> _serverLine = new();
        private long _serverLineSequence;
        private readonly byte[] _header = new byte[4];
        private Phase _phase = Phase.Greeting;
        private int _headerCount;
        private long _remaining, _payload;
        private bool _final, _ended;
        private long _receivedIn, _receivedOut, _forwardIn, _forwardOut;

        public bool Forward(bool inbound, long offset, int length)
        {
            ref long next = ref (inbound ? ref _forwardIn : ref _forwardOut);
            long received = inbound ? _receivedIn : _receivedOut;
            if (offset != next || length > received - next) return false;
            next += length;
            return true;
        }

        public void Client(CaptureEntry entry, byte[] bytes)
        {
            _receivedIn += bytes.Length;
            if (_phase is Phase.Unknown or Phase.Notifications) return;
            for (int i = 0; i < bytes.Length; i++)
            {
                if (_phase == Phase.UploadData)
                {
                    int n = (int)Math.Min(_remaining, bytes.Length - i);
                    var upload = _upload!;
                    if (owner.Inspecting)
                        for (int j = 0; j < n && _binaryPreview.Count < 64; j++)
                            _binaryPreview.Add(bytes[i + j]);
                    _remaining -= n;
                    _payload += n;
                    _upload = upload with
                    {
                        FirstPayloadSequence = upload.FirstPayloadSequence ?? entry.Sequence,
                        LastPayloadSequence = entry.Sequence,
                        RetainedBytes = _payload,
                        PayloadComplete = _remaining == 0
                    };
                    if (_remaining == 0) _phase = Phase.UploadFinal;
                    i += n - 1;
                    continue;
                }
                // No speculative pipelining into or out of a binary conversation.
                if (_phase == Phase.UploadFinal || _uploadQueued)
                { Fail(entry); return; }
                byte b = bytes[i];
                if (_clientLine.Count == 0)
                {
                    _requestSequence = entry.Sequence;
                    _requestOffset = entry.Traffic!.Offset + i;
                    _requestElapsed = entry.Elapsed;
                    (_requestMarkerSequence, _requestMarker) = owner.Marker(entry);
                }
                if (!LineByte(_clientLine, b, out var line)) { Fail(entry); return; }
                if (line is null) continue;
                string text = line.TrimStart(' ', '\t');
                int split = text.IndexOfAny([' ', '\t']);
                string verb = (split < 0 ? text : text[..split]).ToLowerInvariant();
                if (verb.Length is < 1 or > 64 || !verb.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '!'))
                { Fail(entry); return; }
                var counts = owner.Command(verb);
                counts.Requests++;
                string? uploadPath = null;
                uint? uploadLength = null;
                if (verb == "sendfile" && split >= 0 &&
                    XbdmArguments.TryParse(text[split..], out var args) && args.Count == 2 &&
                    args.TryGetValue("name", out var name) && name.Length != 0 &&
                    args.TryGetUInt32("length", out uint length))
                {
                    uploadPath = name;
                    uploadLength = length;
                }
                var request = new Request(verb, counts, owner.RequestText(line),
                    _requestMarker, _requestMarkerSequence, _requestSequence, entry.Sequence,
                    _requestOffset, line.Length + 2, _requestElapsed, uploadPath, uploadLength);
                if (_pending.Count == MaxPending)
                {
                    counts.Unresolved++;
                    Fail(entry);
                    Emit(request, "Unresolved: pending limit", false);
                    return;
                }
                _pending.Enqueue(request);
                if (verb == "sendfile") _uploadQueued = true;
            }
        }

        public void Server(CaptureEntry entry, byte[] bytes)
        {
            _receivedOut += bytes.Length;
            int i = 0;
            while (i < bytes.Length)
            {
                if (_phase == Phase.Unknown) return;
                // A terminal response before the declared input arrives is not a
                // supported exchange. Preserve raw evidence and stop decoding.
                if (_phase == Phase.UploadData) { Fail(entry); return; }
                if (_phase is Phase.MemoryData or Phase.FileData or Phase.ScreenshotData)
                {
                    int n = (int)Math.Min(_remaining, bytes.Length - i);
                    Received(entry, i, n);
                    if (owner.Inspecting)
                        for (int j = 0; j < n && _binaryPreview.Count < 64; j++)
                            _binaryPreview.Add(bytes[i + j]);
                    i += n;
                    _remaining -= n;
                    _payload += n;
                    if (_remaining == 0)
                    {
                        if (_phase is Phase.FileData or Phase.ScreenshotData || _final) Complete();
                        else _phase = Phase.MemoryHeader;
                    }
                    continue;
                }
                if (_phase is Phase.MemoryHeader or Phase.FileHeader)
                {
                    int size = _phase == Phase.MemoryHeader ? 2 : 4;
                    Received(entry, i, 1);
                    _header[_headerCount++] = bytes[i++];
                    if (_headerCount != size) continue;
                    _headerCount = 0;
                    if (_phase == Phase.MemoryHeader)
                    {
                        ushort word = BinaryPrimitives.ReadUInt16LittleEndian(_header);
                        _remaining = word & 0x7fff;
                        _final = (word & 0x8000) != 0;
                        if (_remaining > 1024 || (!_final && _remaining == 0) ||
                            _payload + _remaining > MaxBinary) { Fail(entry); return; }
                        if (_remaining == 0) Complete();
                        else _phase = Phase.MemoryData;
                    }
                    else
                    {
                        _remaining = BinaryPrimitives.ReadUInt32LittleEndian(_header);
                        if (_remaining > MaxBinary) { Fail(entry); return; }
                        if (_remaining == 0) Complete();
                        else _phase = Phase.FileData;
                    }
                    continue;
                }

                if (_serverLine.Count == 0) _serverLineSequence = entry.Sequence;
                Received(entry, i, 1);
                if (!LineByte(_serverLine, bytes[i++], out var line)) { Fail(entry); return; }
                if (line is null) continue;
                if (_phase == Phase.Notifications) { owner.Notification(); continue; }
                if (_phase == Phase.ScreenshotMetadata)
                {
                    TextPreview(line);
                    // The observed format has a separate ASCII metadata line, with an
                    // optional comma separator. Do not infer length from pixel format.
                    if (line.Length > 1024 ||
                        !XbdmArguments.TryParse(line.Replace(',', ' '), out var metadata) ||
                        !metadata.TryGetUInt32("pitch", out uint pitch) || pitch == 0 ||
                        !metadata.TryGetUInt32("width", out uint width) || width == 0 ||
                        !metadata.TryGetUInt32("height", out uint height) || height == 0 ||
                        !metadata.TryGetUInt32("format", out _) ||
                        !metadata.TryGetUInt32("framebuffersize", out uint size) ||
                        size == 0 || size > MaxBinary || size < pitch)
                    { Fail(entry); return; }
                    _remaining = size;
                    _phase = Phase.ScreenshotData;
                    continue;
                }
                if (_phase == Phase.Multiline)
                {
                    TextPreview(line);
                    if (line == ".") Complete();
                    continue;
                }
                if (line.Length < 4 || line[3] != '-' ||
                    !char.IsAsciiDigit(line[0]) || !char.IsAsciiDigit(line[1]) ||
                    !char.IsAsciiDigit(line[2]))
                { Fail(entry); return; }
                int status = (line[0] - '0') * 100 + (line[1] - '0') * 10 + line[2] - '0';
                if (_phase == Phase.Greeting)
                {
                    if (status != 201) { Fail(entry); return; }
                    _phase = Phase.Status;
                    continue;
                }
                if (!_pending.TryPeek(out var request)) { Fail(entry); return; }
                _status = status;
                TextPreview(line);
                if (_phase == Phase.UploadFinal)
                {
                    if (status != 200 && status is not (>= 400 and <= 599))
                    { Fail(entry); return; }
                    _upload = _upload! with { TerminalStatusObserved = true };
                    Complete(error: status != 200);
                    continue;
                }
                if (status is >= 400 and <= 599) { Complete(error: true); continue; }
                switch (status)
                {
                    case 200: Complete(); break;
                    case 202: _phase = Phase.Multiline; break;
                    case 203 when request.Verb == "getmemex": _phase = Phase.MemoryHeader; break;
                    case 203 when request.Verb == "getfile": _phase = Phase.FileHeader; break;
                    case 203 when request.Verb == "screenshot": _phase = Phase.ScreenshotMetadata; break;
                    case 204 when request.Verb == "sendfile":
                        // Source-backed subset: exactly one outstanding request,
                        // positive explicit length, no client bytes after the command.
                        if (_pending.Count != 1 || _clientLine.Count != 0 ||
                            request.UploadPath is not string remotePath ||
                            request.UploadLength is not uint declared || declared == 0 || declared > MaxBinary ||
                            _receivedIn != request.Offset + request.Bytes)
                        { Fail(entry); return; }
                        _remaining = declared;
                        _upload = new(remotePath, declared, _receivedIn, null, null, 0, false, false);
                        _phase = Phase.UploadData;
                        break;
                    case 205:
                        Complete();
                        if (_pending.Count != 0) { Fail(entry); return; }
                        _phase = Phase.Notifications;
                        break;
                    // Unknown binary framing and unsupported transitions:
                    // never search through payload bytes for a plausible next status.
                    default: Fail(entry); return;
                }
            }
        }

        private void Complete(bool error = false)
        {
            var request = _pending.Dequeue();
            if (request.Verb == "sendfile") _uploadQueued = false;
            request.Counts.Complete++;
            if (error) request.Counts.Errors++;
            request.Counts.Payload += _payload;
            Emit(request, error ? "Error response" : "Framed response", true);
            ResetResponse();
            _phase = Phase.Status;
        }

        private void Fail(CaptureEntry entry)
        {
            if (_phase == Phase.Unknown) return;
            owner.Unsupported(connection, entry.Sequence);
            _phase = Phase.Unknown;
            EndPending("Unresolved: unsupported framing");
        }

        private void EndPending(string outcome)
        {
            bool first = true;
            while (_pending.TryDequeue(out var request))
            {
                request.Counts.Unresolved++;
                Emit(request, outcome, first);
                first = false;
            }
            ResetResponse();
        }

        public void End()
        {
            if (_ended) return;
            _ended = true;
            // An unfinished line never enters the request queue. Link to its first
            // byte without inventing a command or counting an earlier stop twice.
            if (_phase != Phase.Unknown)
            {
                long? first = _clientLine.Count > 0 ? _requestSequence : null;
                if (_serverLine.Count > 0 && (first is null || _serverLineSequence < first))
                    first = _serverLineSequence;
                if (first is long sequence) owner.Unsupported(connection, sequence);
            }
            EndPending("Unresolved: stream ended");
        }

        private static bool LineByte(List<byte> buffer, byte b, out string? line)
        {
            line = null;
            if (b == '\n')
            {
                if (buffer.Count == 0 || buffer[^1] != '\r') return false;
                buffer.RemoveAt(buffer.Count - 1);
                line = Encoding.ASCII.GetString(buffer.ToArray());
                buffer.Clear();
                return true;
            }
            if (buffer.Count >= MaxLine || (buffer.Count != 0 && buffer[^1] == '\r') ||
                (b != '\r' && b != '\t' && (b < 32 || b > 126))) return false;
            buffer.Add(b);
            return true;
        }
    }
}
