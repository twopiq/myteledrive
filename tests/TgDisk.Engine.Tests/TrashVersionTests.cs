using System.Security.Cryptography;
using TgDisk.Engine;

namespace TgDisk.Engine.Tests;

public class TrashVersionTests
{
    private static int Count(Env e) => e.Tg.ReadHistoryAsync(e.Ch, 0, default).ToBlockingEnumerable().Count();
    private static byte[] Data(int n = 40_000) => RandomNumberGenerator.GetBytes(n);

    private static async Task Overwrite(Env e, Guid id, byte[] d)
    {
        await e.Engine.PrepareWriteAsync(id, true); // kesilgan, yangi mazmun
        e.Engine.Write(id, 0, d);
        await e.Engine.FlushAsync(id);
    }

    [Fact]
    public async Task Delete_GoesToTrash_MessagesKept_RestoreWorks()
    {
        await using var e = await Env.CreateAsync(retentionDays: 30);
        e.Engine.PurgeDelaySeconds = 0;
        var d = Data(); var n = await e.PutAsync(@"\a.bin", d);
        e.Engine.Delete(@"\a.bin");
        await e.Engine.PurgeDeletedAsync();
        Assert.Equal(1, Count(e));                       // xabar saqlandi
        Assert.Null(e.Engine.Stat(@"\a.bin"));
        var item = Assert.Single(e.Engine.GetTrash());
        Assert.Equal("a.bin", item.Name);
        Assert.NotNull(item.ExpiresAt);

        Assert.Equal(@"\a.bin", e.Engine.RestoreFromTrash(item.Id));
        Assert.Empty(e.Engine.GetTrash());
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));
    }

    [Fact]
    public async Task Restore_NameTaken_AddsSuffix_AndMissingParent_GoesToRoot()
    {
        await using var e = await Env.CreateAsync(retentionDays: 30);
        e.Engine.CreateFolder(@"\f");
        var n = await e.PutAsync(@"\f\x.txt", Data());
        e.Engine.Delete(@"\f\x.txt"); e.Engine.Delete(@"\f");
        await e.PutAsync(@"\x.txt", Data());
        var path = e.Engine.RestoreFromTrash(n.Id);
        Assert.Equal(@"\x (tiklandi).txt", path);
    }

    [Fact]
    public async Task Trash_IsPurgedAfterRetention_AndDeleteForeverIsImmediate()
    {
        await using var e = await Env.CreateAsync(retentionDays: 30);
        var a = await e.PutAsync(@"\a.bin", Data()); var b = await e.PutAsync(@"\b.bin", Data());
        e.Engine.Delete(@"\a.bin"); e.Engine.Delete(@"\b.bin");
        await e.Engine.PurgeDeletedAsync();
        Assert.Equal(2, Count(e));
        await e.Engine.DeleteForeverAsync(a.Id);
        Assert.Equal(1, Count(e));
        Assert.Single(e.Engine.GetTrash());
        Assert.Equal(1, await e.Engine.EmptyTrashAsync());
        Assert.Equal(0, Count(e));
        Assert.Empty(e.Engine.GetTrash());
    }

    [Fact]
    public async Task RetentionZero_KeepsOldBehavior_DeletesImmediately()
    {
        await using var e = await Env.CreateAsync();
        await e.PutAsync(@"\a.bin", Data());
        e.Engine.Delete(@"\a.bin");
        await e.Engine.PurgeDeletedAsync();
        Assert.Equal(0, Count(e));
    }

    [Fact]
    public async Task Versions_AreKept_UpToLimit_AndOldestPurged_AndRestoreSwaps()
    {
        await using var e = await Env.CreateAsync(keepVersions: 2);
        var v1 = Data(30_000); var n = await e.PutAsync(@"\doc.bin", v1);
        var v2 = Data(31_000); await Overwrite(e, n.Id, v2);
        var v3 = Data(32_000); await Overwrite(e, n.Id, v3);
        Assert.Equal(3, Count(e));
        Assert.Equal(2, e.Engine.GetVersions(n.Id).Count);

        var v4 = Data(33_000); await Overwrite(e, n.Id, v4);
        Assert.Equal(3, Count(e));                       // eng eskisi (v1) kanaldan o'chdi
        var vers = e.Engine.GetVersions(n.Id);
        Assert.Equal([3, 2], vers.Select(v => v.Version));
        Assert.Equal(v4, await e.ReadAllAsync(n.Id, v4.Length));

        e.Engine.RestoreVersion(n.Id, 2);                // v2 joriy bo'ldi
        Assert.Equal(v2.Length, e.Engine.Stat(@"\doc.bin")!.Size);
        Assert.Equal(v2, await e.ReadAllAsync(n.Id, v2.Length));
        Assert.Equal([4, 3], e.Engine.GetVersions(n.Id).Select(v => v.Version));
        Assert.Equal(3, Count(e));
    }

    [Fact]
    public async Task KeepZero_DeletesReplacedVersionImmediately()
    {
        await using var e = await Env.CreateAsync();
        var n = await e.PutAsync(@"\d.bin", Data());
        await Overwrite(e, n.Id, Data(50_000));
        Assert.Equal(1, Count(e));
        Assert.Empty(e.Engine.GetVersions(n.Id));
    }

    [Fact]
    public async Task DeletingFile_PurgesItsOldVersionsToo()
    {
        await using var e = await Env.CreateAsync(keepVersions: 3);
        var n = await e.PutAsync(@"\d.bin", Data());
        await Overwrite(e, n.Id, Data(50_000));
        Assert.Equal(2, Count(e));
        e.Engine.Delete(@"\d.bin");
        await e.Engine.DeleteForeverAsync(n.Id);
        Assert.Equal(0, Count(e));
    }

    [Fact]
    public async Task TrashAndHistory_SurviveRestart()
    {
        await using var e = await Env.CreateAsync(retentionDays: 30, keepVersions: 2);
        var n = await e.PutAsync(@"\k.bin", Data());
        await Overwrite(e, n.Id, Data(45_000));
        var other = await e.PutAsync(@"\t.bin", Data());
        e.Engine.Delete(@"\t.bin");
        await e.Engine.DisposeAsync(); e.Meta.Dispose(); await Env.CreateAsync(reuse: e);
        Assert.Single(e.Engine.GetVersions(n.Id));
        Assert.Equal(other.Id, Assert.Single(e.Engine.GetTrash()).Id);
    }
}
