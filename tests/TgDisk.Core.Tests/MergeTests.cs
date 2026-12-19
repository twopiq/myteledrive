using TgDisk.Core.Metadata;
using TgDisk.Core.Models;

namespace TgDisk.Core.Tests;

public class MergeTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "tgdisk-m-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_root, true); } catch { } }
    private MetadataStore Open(string name) => new(Path.Combine(_root, name), Guid.NewGuid());
    private static void Sync(MetadataStore from, MetadataStore to) => to.Merge(MetadataStore.ParseSnapshot(from.ExportSnapshot()));

    [Fact]
    public void NewNodes_Propagate_AndMergeIsIdempotent()
    {
        using var a = Open("a"); using var b = Open("b");
        var d = a.Create(Node.RootId, "Docs", NodeKind.Folder);
        a.Create(d.Id, "x.txt", NodeKind.File);
        Sync(a, b);
        Assert.NotNull(b.Resolve(@"\docs\x.txt"));
        Assert.Equal(0, b.Merge(MetadataStore.ParseSnapshot(a.ExportSnapshot())));
    }

    [Fact]
    public void LastWriterWins_OnRename_AndDeleteTombstonePropagates()
    {
        using var a = Open("a"); using var b = Open("b");
        var f = a.Create(Node.RootId, "old.txt", NodeKind.File);
        var g = a.Create(Node.RootId, "gone.txt", NodeKind.File);
        Sync(a, b);
        b.Rename(f.Id, Node.RootId, "new.txt");
        b.Delete(g.Id);
        Sync(b, a);
        Assert.NotNull(a.Resolve(@"\new.txt"));
        Assert.Null(a.Resolve(@"\old.txt"));
        Assert.Null(a.Resolve(@"\gone.txt"));
    }

    [Fact]
    public void ConcurrentSameName_GetsConflictSuffix_NoneLost()
    {
        using var a = Open("a"); using var b = Open("b");
        a.Create(Node.RootId, "report.txt", NodeKind.File);
        b.Create(Node.RootId, "report.txt", NodeKind.File);
        Sync(a, b);
        var names = b.Children(Node.RootId).Select(n => n.Name).ToList();
        Assert.Equal(2, names.Count);
        Assert.Contains("report.txt", names);
        Assert.Contains(names, n => n.StartsWith("report (conflict ") && n.EndsWith(").txt"));
    }

    [Fact]
    public void MovesFormingCycle_AreBrokenToRoot()
    {
        using var a = Open("a"); using var b = Open("b");
        var x = a.Create(Node.RootId, "X", NodeKind.Folder);
        var y = a.Create(Node.RootId, "Y", NodeKind.Folder);
        Sync(a, b);
        a.Rename(x.Id, y.Id, "X");   // X ichiga Y emas, Y ichiga X
        b.Rename(y.Id, x.Id, "Y");   // Y ni X ichiga
        Sync(a, b); Sync(b, a);
        // sikl yo'q: har bir tugundan ildizga yetib boriladi
        foreach (var s in new[] { a, b })
            foreach (var id in new[] { x.Id, y.Id })
            {
                var cur = s.Get(id)!; int guard = 0;
                while (cur.Id != Node.RootId && guard++ < 10) cur = s.Get(cur.ParentId)!;
                Assert.True(guard < 10);
            }
    }

    [Fact]
    public void ChildOfDeletedParent_IsMovedToRoot()
    {
        using var a = Open("a"); using var b = Open("b");
        var folder = a.Create(Node.RootId, "F", NodeKind.Folder);
        Sync(a, b);
        a.Delete(folder.Id);
        var child = b.Create(folder.Id, "late.txt", NodeKind.File);
        Sync(a, b);
        Assert.Equal(Node.RootId, b.Get(child.Id)!.ParentId);
    }
}
