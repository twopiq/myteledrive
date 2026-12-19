using System.Security.Cryptography;
using TgDisk.Core.Crypto;
using TgDisk.Core.Metadata;
using TgDisk.Core.Models;

namespace TgDisk.Core.Tests;

public class KeyBundleTests
{
    private static readonly Argon2Params Fast = new(1024, 1, 1);

    [Fact]
    public void CreateUnwrap_RoundTrips_AndWrongPasswordFails()
    {
        var (b, master) = KeyBundle.Create("parol", Fast);
        Assert.Equal(master, b.Unwrap("parol"));
        Assert.ThrowsAny<CryptographicException>(() => b.Unwrap("xato"));
        Assert.True(b.Matches(master));
        Assert.False(b.Matches(new byte[32]));
    }

    [Fact]
    public void Rewrap_ChangesPassword_KeepsMasterKey()
    {
        var (b, master) = KeyBundle.Create("eski", Fast);
        var b2 = b.Rewrap("eski", "yangi");
        Assert.Equal(master, b2.Unwrap("yangi"));
        Assert.ThrowsAny<CryptographicException>(() => b2.Unwrap("eski"));
        Assert.ThrowsAny<CryptographicException>(() => b.Rewrap("noto'g'ri", "x"));
        Assert.NotEqual(b.Salt, b2.Salt);
    }

    [Fact]
    public void RecoveryKey_RoundTrips_AndRejectsGarbage()
    {
        var (_, master) = KeyBundle.Create("p", Fast);
        var text = KeyBundle.ExportRecoveryKey(master);
        Assert.Equal(64 + 15, text.Length);
        Assert.Equal(master, KeyBundle.TryParseRecoveryKey(text.ToLowerInvariant() + " "));
        Assert.Null(KeyBundle.TryParseRecoveryKey("1234"));
        Assert.Null(KeyBundle.TryParseRecoveryKey(null));
        Assert.Null(KeyBundle.TryParseRecoveryKey(new string('Z', 64)));
    }

    [Fact]
    public void Json_RoundTrips()
    {
        var (b, master) = KeyBundle.Create("p", Fast);
        var back = KeyBundle.FromJson(b.ToJson());
        Assert.NotNull(back);
        Assert.Equal(master, back!.Unwrap("p"));
        Assert.Null(KeyBundle.FromJson("{buzuq"));
        Assert.Null(KeyBundle.FromJson(null));
    }

    [Fact]
    public void EncryptingReadStream_MatchesEncryptStream_AcrossChunks()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var prefix = RandomNumberGenerator.GetBytes(4);
        var fid = Guid.NewGuid().ToByteArray();
        int total = SegmentCipher.PlainSegment * 5 + 1234;
        var plain = RandomNumberGenerator.GetBytes(total);
        using var whole = new MemoryStream();
        SegmentCipher.EncryptStream(key, prefix, fid, 3, new MemoryStream(plain), whole);

        long chunk = SegmentCipher.PlainSegment * 2L;
        var joined = new MemoryStream();
        for (long off = 0; off < total; off += chunk)
        {
            int len = (int)Math.Min(chunk, total - off);
            bool last = off + len >= total;
            using var s = new EncryptingReadStream(new MemoryStream(plain, (int)off, len), len, key, prefix, fid, 3,
                off / SegmentCipher.PlainSegment, last);
            Assert.Equal(SegmentCipher.CipherLength(len), s.Length);
            var tmp = new MemoryStream(); s.CopyTo(tmp);
            Assert.Equal(s.Length, tmp.Length);
            tmp.Position = 0; tmp.CopyTo(joined);
        }
        Assert.Equal(whole.ToArray(), joined.ToArray());
    }

    [Fact]
    public void EncryptingReadStream_SegmentAlignedFile_MarksLastSegment()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var prefix = RandomNumberGenerator.GetBytes(4);
        var fid = Guid.NewGuid().ToByteArray();
        var plain = RandomNumberGenerator.GetBytes(SegmentCipher.PlainSegment * 2);
        using var whole = new MemoryStream();
        SegmentCipher.EncryptStream(key, prefix, fid, 1, new MemoryStream(plain), whole);
        using var s = new EncryptingReadStream(new MemoryStream(plain), plain.Length, key, prefix, fid, 1, 0, true);
        var o = new MemoryStream(); s.CopyTo(o);
        Assert.Equal(whole.ToArray(), o.ToArray());
    }
}

public class MetadataStoreProtectionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tgdisk-p-" + Guid.NewGuid().ToString("N"));
    private readonly Guid _dev = Guid.NewGuid();
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }
    private static AesGcmIndexProtector Prot(byte b = 7) => new(Enumerable.Repeat(b, 32).ToArray());

    private string AllBytesText() =>
        string.Concat(Directory.GetFiles(_dir).Select(f => System.Text.Encoding.Latin1.GetString(ReadShared(f))));

    /// <summary>Jurnal yozish uchun ochiq (Windows'da File.ReadAllBytes FileShare.Read bilan to'qnashadi).</summary>
    private static byte[] ReadShared(string f)
    {
        using var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream(); fs.CopyTo(ms); return ms.ToArray();
    }

    [Fact]
    public void Journal_AndSnapshot_AreEncrypted_AndReopenable()
    {
        using (var s = new MetadataStore(_dir, _dev, 2, null, Prot()))
        {
            s.Create(Node.RootId, "SirliHujjat.txt", NodeKind.File);
            s.Create(Node.RootId, "Boshqa.txt", NodeKind.File);
            s.Create(Node.RootId, "Uchinchi.txt", NodeKind.File);
        }
        Assert.DoesNotContain("SirliHujjat", AllBytesText());
        using var again = new MetadataStore(_dir, _dev, 1000, null, Prot());
        Assert.NotNull(again.Resolve(@"\sirlihujjat.txt"));
        Assert.NotNull(again.Resolve(@"\uchinchi.txt"));
    }

    [Fact]
    public void WrongOrMissingKey_Fails()
    {
        using (var s = new MetadataStore(_dir, _dev, 1000, null, Prot()))
            s.Create(Node.RootId, "a.txt", NodeKind.File);
        Assert.ThrowsAny<Exception>(() => new MetadataStore(_dir, _dev, 1000, null, Prot(9)));
        Assert.ThrowsAny<Exception>(() => new MetadataStore(_dir, _dev));
    }

    [Fact]
    public void SetProtector_MigratesPlaintextIndex()
    {
        using (var s = new MetadataStore(_dir, _dev))
        {
            s.Create(Node.RootId, "OchiqNom.txt", NodeKind.File);
            Assert.Contains("OchiqNom", AllBytesText());
            s.SetProtector(Prot());
            s.Create(Node.RootId, "KeyingiNom.txt", NodeKind.File);
        }
        var text = AllBytesText();
        Assert.DoesNotContain("OchiqNom", text);
        Assert.DoesNotContain("KeyingiNom", text);
        using var again = new MetadataStore(_dir, _dev, 1000, null, Prot());
        Assert.NotNull(again.Resolve(@"\ochiqnom.txt"));
        Assert.NotNull(again.Resolve(@"\keyingiNom.txt"));
    }
}
