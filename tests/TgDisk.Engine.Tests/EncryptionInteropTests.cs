using System.Security.Cryptography;
using TgDisk.Engine;

namespace TgDisk.Engine.Tests;

/// <summary>Shifrlash + savat + versiyalar + yaxlitlik tekshiruvi o'zaro ta'siri (Bosqich 4).</summary>
public class EncryptionInteropTests
{
    private static int Count(Env e) => e.Tg.ReadHistoryAsync(e.Ch, 0, default).ToBlockingEnumerable().Count();
    private static byte[] Data(int n = 40_000) => RandomNumberGenerator.GetBytes(n);

    private static async Task Overwrite(Env e, Guid id, byte[] d)
    {
        await e.Engine.PrepareWriteAsync(id, true);
        e.Engine.Write(id, 0, d);
        await e.Engine.FlushAsync(id);
    }

    private static async Task<Env> EncEnv(int keep = 2, int retention = 30)
    {
        var e = await Env.CreateAsync(retentionDays: retention, keepVersions: keep);
        e.Engine.Crypto = new EngineCrypto(RandomNumberGenerator.GetBytes(32), true);
        return e;
    }

    [Fact]
    public async Task EncryptedFile_Trash_Restore_ReadsBack()
    {
        await using var e = await EncEnv();
        var d = Data(); var n = await e.PutAsync(@"\s.bin", d);
        Assert.True(e.Meta.Get(n.Id)!.Current!.Encrypted);
        e.Engine.Delete(@"\s.bin");
        await e.Engine.PurgeDeletedAsync();
        Assert.Equal(1, Count(e));
        e.Engine.RestoreFromTrash(n.Id);
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));
    }

    [Fact]
    public async Task EncryptedVersions_AreKept_AndRestoredReadable()
    {
        await using var e = await EncEnv(keep: 2);
        var v1 = Data(30_000); var n = await e.PutAsync(@"\doc.bin", v1);
        var v2 = Data(31_000); await Overwrite(e, n.Id, v2);
        var v3 = Data(32_000); await Overwrite(e, n.Id, v3);
        Assert.Equal(3, Count(e));
        e.Engine.RestoreVersion(n.Id, 1);
        Assert.Equal(v1, await e.ReadAllAsync(n.Id, v1.Length));
        Assert.True(e.Meta.Get(n.Id)!.Current!.Encrypted);
    }

    [Fact]
    public async Task Verify_WorksForEncryptedFiles_AndDetectsMissingChunk()
    {
        await using var e = await EncEnv();
        var n = await e.PutAsync(@"\s.bin", Data(5 * 1024 * 1024));
        var ok = await e.Engine.VerifyIntegrityAsync();
        Assert.True(ok.IsHealthy); Assert.Equal(1, ok.FilesChecked);
        await e.Tg.DeleteMessagesAsync(e.Ch, [e.Meta.Get(n.Id)!.Current!.Chunks[0].MessageId], default);
        Assert.Single((await e.Engine.VerifyIntegrityAsync()).Problems);
    }

    [Fact]
    public async Task Search_FindsEncryptedFiles_ByName()
    {
        await using var e = await EncEnv();
        await e.PutAsync(@"\maxfiy-hisobot.txt", Data());
        Assert.Equal(@"\maxfiy-hisobot.txt", Assert.Single(e.Engine.Search("HISOBOT")).Path);
    }
}

public class EncryptionDisableCleanupTests
{
    [Fact]
    public async Task PurgeEncryptedLeftovers_RemovesEncryptedHistoryAndTrash_KeepsPlainOnes()
    {
        await using var e = await Env.CreateAsync(retentionDays: 30, keepVersions: 3);
        e.Engine.Crypto = new EngineCrypto(RandomNumberGenerator.GetBytes(32), true);
        var n = await e.PutAsync(@"\a.bin", RandomNumberGenerator.GetBytes(30_000));
        var t = await e.PutAsync(@"\t.bin", RandomNumberGenerator.GetBytes(30_000));
        e.Engine.Delete(@"\t.bin");
        e.Engine.Crypto.EncryptNew = false;                       // endi ochiq yuklanadi
        await e.Engine.PrepareWriteAsync(n.Id, true); e.Engine.Write(n.Id, 0, RandomNumberGenerator.GetBytes(31_000)); await e.Engine.FlushAsync(n.Id);
        Assert.Single(e.Engine.GetVersions(n.Id));
        Assert.Equal(3, e.Tg.ReadHistoryAsync(e.Ch, 0, default).ToBlockingEnumerable().Count());

        Assert.Equal(2, await e.Engine.PurgeEncryptedLeftoversAsync());
        Assert.Empty(e.Engine.GetVersions(n.Id));
        Assert.Empty(e.Engine.GetTrash());
        Assert.Single(e.Tg.ReadHistoryAsync(e.Ch, 0, default).ToBlockingEnumerable());   // faqat joriy ochiq versiya
        Assert.Equal(31_000, e.Engine.Stat(@"\a.bin")!.Size);
    }
}
