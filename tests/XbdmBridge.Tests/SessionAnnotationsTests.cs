using XbdmBridge.Core;
using XbdmBridge.Server;
using Xunit;

namespace XbdmBridge.Tests;

public sealed class SessionAnnotationsTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("XbdmBridge-notes-");

    [Fact]
    public void AddEditAndClearNoteLeaveArchiveBytesUnchanged()
    {
        var capture = new ResearchCapture(new TransportLimits());
        Assert.True(capture.Mark("Original action marker"));
        Assert.True(capture.Raw(ConnectionId.New(), TrafficDirection.ClientToSimulator, 0, [0, 13, 10, 255]));
        var session = capture.SnapshotSession();
        var path = Path.Combine(_directory.FullName, "capture.json");
        SessionArchive.SaveNew(path, session);
        var before = File.ReadAllBytes(path);
        var notesDirectory = Path.Combine(_directory.FullName, "annotations");
        var key = EventNoteKey.From(session.Entries[1]);

        new SessionAnnotations(notesDirectory).SaveNote(session, 1, null, "First note");
        var reopened = SessionArchive.Load(path);
        var store = new SessionAnnotations(notesDirectory);
        Assert.Equal("First note", store.Load(reopened.Id)[key]);
        store.SaveNote(reopened, 1, "First note", "Edited note");
        Assert.Equal("Edited note", new SessionAnnotations(notesDirectory).Load(session.Id)[key]);
        store.SaveNote(reopened, 1, "Edited note", "");
        Assert.Empty(store.Load(session.Id));
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal("Original action marker", reopened.Entries[0].Detail);
        Assert.Equal("000D0AFF", reopened.Entries[1].Hex);
    }

    [Fact]
    public void EarlierSnapshotPreservesNotesOnLaterEventsAndStaleEditsAreRejected()
    {
        var capture = new ResearchCapture(new TransportLimits());
        Assert.True(capture.Mark("First action"));
        var earlier = capture.SnapshotSession();
        Assert.True(capture.Mark("Later action"));
        var later = capture.SnapshotSession();
        var firstKey = EventNoteKey.From(later.Entries[0]);
        var laterKey = EventNoteKey.From(later.Entries[1]);
        var store = new SessionAnnotations(_directory.FullName);
        store.SaveNote(later, 1, null, "Later evidence");
        store.SaveNote(earlier, 0, null, "First evidence");
        Assert.Throws<IOException>(() => store.SaveNote(earlier, 0, null, "Stale draft"));

        var reopened = store.Load(later.Id);
        Assert.Equal("First evidence", reopened[firstKey]);
        Assert.Equal("Later evidence", reopened[laterKey]);
        Assert.False(reopened.ContainsKey(firstKey with { CapturedAt = firstKey.CapturedAt.AddTicks(1) }));
    }

    [Fact]
    public void MalformedNotesArePreservedOnReadAndWriteFailure()
    {
        var capture = new ResearchCapture(new TransportLimits());
        Assert.True(capture.Mark("Captured action"));
        var session = capture.SnapshotSession();
        var path = Path.Combine(_directory.FullName, session.Id + ".json");
        const string invalid = """{"Schema":1,"Notes":[null]}""";
        File.WriteAllText(path, invalid);
        var store = new SessionAnnotations(_directory.FullName);

        Assert.Throws<InvalidDataException>(() => store.Load(session.Id));
        Assert.Throws<InvalidDataException>(() => store.SaveNote(session, 0, null, "Attempted edit"));
        Assert.Equal(invalid, File.ReadAllText(path));
    }

    public void Dispose() => _directory.Delete(recursive: true);
}
