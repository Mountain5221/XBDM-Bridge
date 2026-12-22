using System.Text.Json;
using System.Text.Json.Serialization;
using XbdmBridge.Core;

namespace XbdmBridge.Server;

public sealed record EventNoteKey(long Sequence, DateTimeOffset CapturedAt, ConnectionId Connection, string Kind)
{
    public static EventNoteKey From(CaptureEntry entry) => new(entry.Sequence, entry.At, entry.Connection, entry.Kind);
}

/// <summary>Local notes kept independently of immutable session archives.</summary>
public sealed class SessionAnnotations(string directory)
{
    public const int MaxNoteLength = 1024;
    private const int MaxNotes = 1024;
    private const int MaxFileBytes = 8 * 1024 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        MaxDepth = 8,
        AllowDuplicateProperties = false,
        RespectRequiredConstructorParameters = true,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    private readonly string _directory = Path.GetFullPath(directory);
    private sealed record Note(EventNoteKey Event, string Text);
    private sealed record Document(int Schema, SessionId Session, Note[] Notes);

    public IReadOnlyDictionary<EventNoteKey, string> Load(SessionId session) => Read(session, GetPath(session));

    public IReadOnlyDictionary<EventNoteKey, string> SaveNote(ResearchSession session, long sequence,
        string? expected, string text, CancellationToken cancellation = default)
    {
        if (sequence < 0 || sequence >= session.Entries.Count)
            throw new ArgumentOutOfRangeException(nameof(sequence));
        ArgumentNullException.ThrowIfNull(text);
        if (text.Length > MaxNoteLength) throw new ArgumentException("Notes are limited to 1,024 characters.", nameof(text));
        var key = EventNoteKey.From(session.Entries[(int)sequence]);
        var path = GetPath(session.Id);
        cancellation.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_directory);
        using var lease = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var notes = Read(session.Id, path);
        notes.TryGetValue(key, out var current);
        if (!string.Equals(current, expected, StringComparison.Ordinal))
            throw new IOException("This note changed in another window. Reopen the capture before editing it.");

        if (string.IsNullOrWhiteSpace(text)) notes.Remove(key);
        else notes[key] = text;
        if (notes.Count > MaxNotes) throw new InvalidDataException("A session can have up to 1,024 local notes.");
        cancellation.ThrowIfCancellationRequested();

        var document = new Document(1, session.Id,
            notes.Select(pair => new Note(pair.Key, pair.Value)).OrderBy(note => note.Event.Sequence).ToArray());
        var temporary = Path.Combine(_directory, $".xbdmbridge-notes-{Guid.NewGuid():N}.tmp");
        var created = false;
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                created = true;
                JsonSerializer.Serialize(stream, document, Options);
                if (stream.Length > MaxFileBytes) throw new InvalidDataException("Local notes exceed 8 MiB.");
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(temporary, path, overwrite: true);
            created = false;
            return notes;
        }
        finally
        {
            if (created) File.Delete(temporary);
        }
    }

    private Dictionary<EventNoteKey, string> Read(SessionId session, string path)
    {
        try
        {
            using var stream = File.OpenRead(path);
            if (stream.Length is < 1 or > MaxFileBytes) throw new InvalidDataException("Invalid local notes file size.");
            var document = JsonSerializer.Deserialize<Document>(stream, Options);
            if (document is null || document.Schema != 1 || document.Session != session ||
                document.Notes is null || document.Notes.Length > MaxNotes)
                throw new InvalidDataException("Invalid local notes metadata.");
            var result = new Dictionary<EventNoteKey, string>();
            foreach (var note in document.Notes)
            {
                if (note?.Event is not { } key || key.Sequence is < 0 or >= SessionArchive.MaxEntries ||
                    string.IsNullOrWhiteSpace(key.Kind) || key.Kind.Length > 128 ||
                    string.IsNullOrWhiteSpace(note.Text) || note.Text.Length > MaxNoteLength ||
                    !result.TryAdd(key, note.Text))
                    throw new InvalidDataException("Invalid or duplicate local event note.");
            }
            return result;
        }
        catch (FileNotFoundException) { return []; }
        catch (DirectoryNotFoundException) { return []; }
        catch (JsonException ex) { throw new InvalidDataException("Invalid local notes JSON.", ex); }
    }

    private string GetPath(SessionId session)
    {
        if (session.Value == Guid.Empty) throw new ArgumentException("A session ID is required.", nameof(session));
        return Path.Combine(_directory, session + ".json");
    }
}
