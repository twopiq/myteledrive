using TgDisk.Core.Metadata;
using TgDisk.Core.Models;

namespace TgDisk.Core.Tests;

public class MetadataStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tgdisk-" + Guid.NewGuid().ToString("N"));
    private readonly Guid _dev = Guid.NewGuid();
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private MetadataStore Open(int snapEvery = 1000) => new(_dir, _dev, snapEvery);

    private static FileVersion Ver(int v = 1) =>
        new(v, "abc", false, null, [new Chunk(0, 0, 10, 1, 5, 9, 8, [1, 2], 2)]);

    [Fact]
    public void CreateResolveRenameMoveDelete()
    {
        using var s = Open();
        var docs = s.Create(Node.RootId, "Docs", NodeKind.Folder);
        var f = s.Create(docs.Id, "a.txt", NodeKind.File);
        Assert.Equal(f.Id, s.Resolve(@"\docs\A.TXT")?.Id);

        var moved = s.Rename(f.Id, Node.RootId, "b.txt");
        Assert.Equal(f.Id, moved.Id);
        Assert.Null(s.Resolve(@"\Docs\a.txt"));
        Assert.NotNull(s.Resolve("/b.txt"));

        s.Delete(f.Id);
        Assert.Null(s.Resolve(@"\b.txt"));
        Assert.DoesNotContain(s.Children(Node.RootId), n => n.Name == "b.txt");
    }

    [Fact]
    public void Rejects_DuplicateName_BadName_NonEmptyFolderDelete_CycleMove()
    {
        using var s = Open();
        var a = s.Create(Node.RootId, "A", NodeKind.Folder);
        var b = s.Create(a.Id, "B", NodeKind.Folder);
        s.Create(Node.RootId, "x", NodeKind.File);
        Assert.Throws<NameCollisionException>(() => s.Create(Node.RootId, "X", NodeKind.File));
        Assert.Throws<ArgumentException>(() => s.Create(Node.RootId, "a:b", NodeKind.File));
        Assert.Throws<FolderNotEmptyException>(() => s.Delete(a.Id));
        Assert.Throws<InvalidOperationException>(() => s.Rename(a.Id, b.Id, "A"));
    }

    [Fact]
    public void State_SurvivesReopen_ViaJournalOnly()
    {
        Guid id;
        using (var s = Open())
        {
            var f = s.Create(Node.RootId, "f.bin", NodeKind.File);
            s.SetContent(f.Id, Ver(), 10);
            id = f.Id;
        }
        using var s2 = Open();
        var n = s2.Get(id)!;
        Assert.Equal(10, n.Size);
        Assert.Equal([1, 2], n.Current!.Chunks[0].FileReference);
    }

    [Fact]
    public void Snapshot_TruncatesJournal_AndReopenRestoresEverything()
    {
        using (var s = Open(snapEvery: 5))
            for (int i = 0; i < 23; i++) s.Create(Node.RootId, $"f{i}", NodeKind.File);
        Assert.True(File.Exists(Path.Combine(_dir, "snapshot.json.gz")));
        using var s2 = Open(5);
        Assert.Equal(23, s2.Children(Node.RootId).Count);
    }

    [Fact]
    public void TornLastJournalLine_IsIgnored()
    {
        using (var s = Open()) s.Create(Node.RootId, "ok", NodeKind.File);
        File.AppendAllText(Path.Combine(_dir, $"journal-{_dev:N}.jsonl"), "{\"Id\":\"broken");
        using var s2 = Open();
        Assert.NotNull(s2.Resolve("ok"));
    }

    [Fact]
    public void Clock_IsMonotonicAcrossOperations()
    {
        using var s = Open();
        var f = s.Create(Node.RootId, "f", NodeKind.File);
        var r = s.Rename(f.Id, Node.RootId, "g");
        Assert.True(r.Clock.CompareTo(f.Clock) > 0);
    }
}
