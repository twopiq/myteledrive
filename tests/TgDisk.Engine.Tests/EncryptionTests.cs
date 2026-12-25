using System.Security.Cryptography;
using TgDisk.Core.Crypto;
using TgDisk.Core.Models;
using TgDisk.Engine;
using TgDisk.Telegram;

namespace TgDisk.Engine.Tests;

public class EncryptionEngineTests
{
    private const long MiB = Env.MiB;
    private static EngineCrypto NewCrypto(bool encryptNew = true) => new(RandomNumberGenerator.GetBytes(32), encryptNew);

    private static async Task<List<ChannelMessage>> HistoryAsync(Env e)
    {
        var l = new List<ChannelMessage>();
        await foreach (var m in e.Tg.ReadHistoryAsync(e.Ch, 0, default)) l.Add(m);
        return l;
    }

    [Fact]
    public async Task EncryptedRoundTrip_AcrossChunks_AndRandomSeeks()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        e.Engine.Crypto = NewCrypto();
        var data = RandomNumberGenerator.GetBytes((int)(5 * MiB + 777));
        var n = await e.PutAsync(@"\gizli.bin", data);
        Assert.True(n.Current!.Encrypted);
        Assert.Equal(3, n.Current.Chunks.Count);
        Assert.Equal(data, await e.ReadAllAsync(n.Id, data.Length));

        var rnd = new Random(5);
        for (int i = 0; i < 40; i++)
        {
            long off = rnd.NextInt64(0, data.Length);
            int len = rnd.Next(1, 600_000);
            var buf = new byte[len];
            int got = await e.Engine.ReadAsync(n.Id, off, buf);
            Assert.Equal((int)Math.Min(len, data.Length - off), got);
            Assert.True(buf.AsSpan(0, got).SequenceEqual(data.AsSpan((int)off, got)));
        }
    }

    [Fact]
    public async Task SegmentAlignedAndTinyFiles_RoundTrip()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        e.Engine.Crypto = NewCrypto();
        foreach (var size in new[] { 1, SegmentCipher.PlainSegment, SegmentCipher.PlainSegment * 2, SegmentCipher.PlainSegment * 4 })
        {
            var data = RandomNumberGenerator.GetBytes(size);
            var n = await e.PutAsync($@"\f{size}.bin", data);
            Assert.Equal(data, await e.ReadAllAsync(n.Id, size));
        }
    }

    [Fact]
    public async Task Telegram_SeesNoNamesNoPlaintextNoHash()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        e.Engine.Crypto = NewCrypto();
        var marker = System.Text.Encoding.ASCII.GetBytes("MAXFIY-MATN-MAXFIY-MATN");
        var data = new byte[3 * MiB];
        for (int i = 0; i + marker.Length < data.Length; i += marker.Length) marker.CopyTo(data, i);
        await e.PutAsync(@"\Pasport skani.pdf", data);

        var hist = await HistoryAsync(e);
        Assert.NotEmpty(hist);
        foreach (var m in hist)
        {
            Assert.EndsWith(".bin", m.FileName);
            Assert.DoesNotContain("Pasport", m.FileName);
            var h = CaptionHeader.TryParse(m.Caption)!;
            Assert.Equal(1, h.Enc);
            Assert.Null(h.Name);
            Assert.Equal("", h.Sha256);
            Assert.DoesNotContain("Pasport", m.Caption);
            var raw = e.Tg.RawData(e.Ch, m.Id)!;
            Assert.Equal(-1, raw.AsSpan().IndexOf(marker));
        }
    }

    [Fact]
    public async Task Tamper_IsDetected()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        e.Engine.Crypto = NewCrypto();
        var data = RandomNumberGenerator.GetBytes((int)(3 * MiB));
        var n = await e.PutAsync(@"\t.bin", data);
        e.Tg.Corrupt(e.Ch, n.Current!.Chunks[0].MessageId, 100);
        await Assert.ThrowsAnyAsync<CryptographicException>(() => e.ReadAllAsync(n.Id, data.Length));
    }

    [Fact]
    public async Task Cache_HoldsCiphertextOnly()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        e.Engine.Crypto = NewCrypto();
        var marker = System.Text.Encoding.ASCII.GetBytes("KESH-SIR-KESH-SIR");
        var data = new byte[MiB];
        for (int i = 0; i + marker.Length < data.Length; i += marker.Length) marker.CopyTo(data, i);
        var n = await e.PutAsync(@"\k.bin", data);
        await e.ReadAllAsync(n.Id, data.Length / 2); // yarmini o'qiymiz: to'liq ketma-ket o'qishda kesh avtomatik tozalanadi
        foreach (var f in Directory.EnumerateFiles(Path.Combine(e.Dir, "cache"), "*", SearchOption.AllDirectories))
            Assert.Equal(-1, File.ReadAllBytes(f).AsSpan().IndexOf(marker));
        int calls = e.Tg.ReadBlockCalls;
        await e.ReadAllAsync(n.Id, data.Length / 2);
        Assert.Equal(calls, e.Tg.ReadBlockCalls); // ikkinchi o'qish keshdan
    }

    [Fact]
    public async Task ClearCaches_RemovesReadCache_ButKeepsPendingUploads()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        var data = new byte[MiB];
        Random.Shared.NextBytes(data);
        var n = await e.PutAsync(@"\c.bin", data);
        e.Engine.ClearCaches(); // yuklangan faylning mahalliy nusxasi o'chadi, o'qish Telegram orqali keshni to'ldiradi
        await e.ReadAllAsync(n.Id, data.Length / 2);
        var cacheDir = Path.Combine(e.Dir, "cache");
        Assert.NotEmpty(Directory.EnumerateFiles(cacheDir, "*", SearchOption.AllDirectories));
        e.Engine.ClearCaches();
        Assert.Empty(Directory.EnumerateFiles(cacheDir, "*", SearchOption.AllDirectories));
        Assert.Equal(data.Length, (await e.ReadAllAsync(n.Id, data.Length)).Length); // kesh o'chgach ham o'qiladi (Telegram'dan)
    }

    [Fact]
    public async Task RetainedCopies_AreTrimmedToLimit_OldestFirst()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB, retainMax: 3 * MiB / 2); // 1.5 MiB: ikkita 1 MiB nusxa sig'maydi
        var d1 = RandomNumberGenerator.GetBytes((int)MiB); var d2 = RandomNumberGenerator.GetBytes((int)MiB);
        var a = await e.PutAsync(@".bin", d1);
        var b = await e.PutAsync(@".bin", d2);
        var staging = Path.Combine(e.Dir, "staging");
        var left = Directory.EnumerateFiles(staging, "*.tmp").ToList();
        Assert.Single(left);                                            // faqat oxirgisi (b) qoldi
        Assert.EndsWith(b.Id.ToString("N") + ".tmp", left[0]);
        Assert.Equal(d1, await e.ReadAllAsync(a.Id, d1.Length));        // o'chirilgan nusxa Telegram'dan o'qiladi
        Assert.Equal(d2, await e.ReadAllAsync(b.Id, d2.Length));
    }

    [Fact]
    public async Task RetainedLimitZero_DropsCopyImmediately()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB, retainMax: 0);
        var d = RandomNumberGenerator.GetBytes((int)MiB);
        var n = await e.PutAsync(@".bin", d);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(e.Dir, "staging"), "*.tmp"));
        Assert.Equal(d, await e.ReadAllAsync(n.Id, d.Length));
    }

    [Fact]
    public async Task NoKey_ReadingEncryptedFile_Throws()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        e.Engine.Crypto = NewCrypto();
        var n = await e.PutAsync(@"\a.bin", RandomNumberGenerator.GetBytes((int)MiB));
        e.Engine.Crypto = null;
        await Assert.ThrowsAsync<KeyUnavailableException>(() => e.ReadAllAsync(n.Id, MiB));
    }

    [Fact]
    public async Task EditEncryptedFile_Rehydrates_AndReencrypts_WithNewVersion()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        e.Engine.Crypto = NewCrypto();
        var data = RandomNumberGenerator.GetBytes((int)(3 * MiB));
        var n = await e.PutAsync(@"\e.bin", data);
        var prefix1 = n.Current!.NoncePrefix;

        await e.Engine.PrepareWriteAsync(n.Id, truncate: false);
        var patch = new byte[] { 1, 2, 3, 4, 5 };
        e.Engine.Write(n.Id, 1_500_000, patch);
        await e.Engine.FlushAsync(n.Id);
        patch.CopyTo(data, 1_500_000);

        var n2 = e.Meta.Get(n.Id)!;
        Assert.Equal(2, n2.Current!.Version);
        Assert.NotEqual(prefix1, n2.Current.NoncePrefix);
        Assert.Equal(data, await e.ReadAllAsync(n.Id, data.Length));
    }

    [Fact]
    public async Task MixedPlainAndEncrypted_AndToggle()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        var crypto = NewCrypto(encryptNew: false);
        e.Engine.Crypto = crypto;
        var d1 = RandomNumberGenerator.GetBytes((int)(2 * MiB + 5));
        var d2 = RandomNumberGenerator.GetBytes((int)(2 * MiB + 9));
        var p = await e.PutAsync(@"\ochiq.bin", d1);
        crypto.EncryptNew = true;
        var s = await e.PutAsync(@"\shifr.bin", d2);
        Assert.False(p.Current!.Encrypted);
        Assert.True(s.Current!.Encrypted);
        e.Engine.Crypto = null; // kalitsiz ochiq fayl hamon o'qiladi
        Assert.Equal(d1, await e.ReadAllAsync(p.Id, d1.Length));
        e.Engine.Crypto = crypto;
        Assert.Equal(d2, await e.ReadAllAsync(s.Id, d2.Length));
    }

    [Fact]
    public async Task SequentialReadAhead_WorksForEncrypted()
    {
        await using var e = await Env.CreateAsync(chunk: 4 * MiB, readAhead: 4);
        e.Engine.Crypto = NewCrypto();
        var data = RandomNumberGenerator.GetBytes((int)(6 * MiB));
        var n = await e.PutAsync(@"\s.bin", data);
        Assert.Equal(data, await e.ReadAllAsync(n.Id, data.Length, step: 200_000));
        await e.Engine.DrainBackgroundAsync();
    }
}
