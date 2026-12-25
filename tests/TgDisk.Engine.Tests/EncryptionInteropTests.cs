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

public class EncryptedResumeTests
{
    private static int Count(Env e) => e.Tg.ReadHistoryAsync(e.Ch, 0, default).ToBlockingEnumerable().Count();

    private static async Task WaitFor(Func<bool> cond, int ms = 10_000)
    {
        for (int i = 0; i < ms / 20 && !cond(); i++) await Task.Delay(20);
        Assert.True(cond(), "kutilgan holat yuz bermadi");
    }

    private static async Task<(TgDisk.Core.Models.Node Node, byte[] Data)> InterruptedAsync(Env e)
    {
        e.Engine.PauseQueue();
        var d = RandomNumberGenerator.GetBytes(5 * 1024 * 1024); var n = await e.PutAsync(@"\iso.bin", d);
        int calls = 0;
        e.Tg.UploadGate = ct => Interlocked.Increment(ref calls) >= 3 ? Task.Delay(Timeout.Infinite, ct) : Task.CompletedTask;
        e.Engine.ResumeQueue();
        await WaitFor(() => Volatile.Read(ref calls) >= 3 && Count(e) == 2 && e.Engine.GetUploadQueue() is [{ State: UploadItemState.Uploading }]);
        e.Engine.PauseUpload(n.Id);
        await WaitFor(() => e.Engine.GetUploadQueue() is [{ State: UploadItemState.Paused }]);
        return (n, d);
    }

    [Fact]
    public async Task Encrypted_Upload_ResumesWithMissingChunkOnly_AfterPause()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.Crypto = new EngineCrypto(RandomNumberGenerator.GetBytes(32), true);
        var (n, d) = await InterruptedAsync(e);
        Assert.Equal(2, Count(e));
        Assert.InRange(e.Engine.GetUploadQueue()[0].Fraction, 0.5, 0.95);

        int uploads = 0;
        e.Tg.UploadGate = _ => { Interlocked.Increment(ref uploads); return Task.CompletedTask; };
        e.Engine.ResumeUpload(n.Id);
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 0);
        Assert.Equal(1, uploads);
        Assert.Equal(3, Count(e));
        Assert.True(e.Meta.Get(n.Id)!.Current!.Encrypted);
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));      // barcha bo'laklar bitta nonce bilan: butun fayl to'g'ri ochiladi
    }

    [Fact]
    public async Task Encrypted_Resume_AfterRestart_WithSameKey_Works()
    {
        await using var e = await Env.CreateAsync();
        var master = RandomNumberGenerator.GetBytes(32);
        e.Engine.Crypto = new EngineCrypto(master, true);
        var (n, d) = await InterruptedAsync(e);
        await e.Engine.DisposeAsync(); await Env.CreateAsync(reuse: e);
        e.Engine.Crypto = new EngineCrypto(master, true);
        int uploads = 0;
        e.Tg.UploadGate = _ => { Interlocked.Increment(ref uploads); return Task.CompletedTask; };
        e.Engine.ResumeUpload(n.Id);
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 0);
        Assert.Equal(1, uploads);
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));
    }

    [Fact]
    public async Task Encrypted_Resume_WithDifferentKey_RestartsFromScratch_NoOrphans()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.Crypto = new EngineCrypto(RandomNumberGenerator.GetBytes(32), true);
        var (n, d) = await InterruptedAsync(e);
        await e.Engine.DisposeAsync(); await Env.CreateAsync(reuse: e);
        var newMaster = RandomNumberGenerator.GetBytes(32);
        e.Engine.Crypto = new EngineCrypto(newMaster, true);        // kalit almashgan (shifrlash o'chirilib qayta yoqilgan)
        int uploads = 0;
        e.Tg.UploadGate = _ => { Interlocked.Increment(ref uploads); return Task.CompletedTask; };
        e.Engine.ResumeUpload(n.Id);
        await WaitFor(() => e.Engine.GetUploadQueue().Count == 0);
        Assert.Equal(3, uploads);                                   // eski bo'laklar yaroqsiz: hammasi qayta yuklandi
        Assert.Equal(3, Count(e));                                  // eskilari kanaldan o'chirildi
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));
    }
}
