using System.Security.Cryptography;
using TgDisk.Core.Crypto;

namespace TgDisk.Core.Tests;

public class SegmentCipherTests
{
    private static readonly byte[] Key = RandomNumberGenerator.GetBytes(32);
    private static readonly byte[] Prefix = [1, 2, 3, 4];
    private static readonly byte[] FileId = RandomNumberGenerator.GetBytes(16);

    private static byte[] Enc(byte[] plain)
    {
        using var o = new MemoryStream();
        SegmentCipher.EncryptStream(Key, Prefix, FileId, 1, new MemoryStream(plain), o);
        return o.ToArray();
    }

    private static byte[] Dec(byte[] cipher, int version = 1)
    {
        using var o = new MemoryStream();
        SegmentCipher.DecryptStream(Key, Prefix, FileId, version, new MemoryStream(cipher), o);
        return o.ToArray();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(SegmentCipher.PlainSegment - 1)]
    [InlineData(SegmentCipher.PlainSegment)]
    [InlineData(SegmentCipher.PlainSegment + 1)]
    [InlineData(SegmentCipher.PlainSegment * 3 + 77)]
    public void RoundTrip_AndLengthMath(int len)
    {
        var plain = RandomNumberGenerator.GetBytes(len);
        var cipher = Enc(plain);
        Assert.Equal(SegmentCipher.CipherLength(len), cipher.Length);
        Assert.Equal(len, SegmentCipher.PlainLength(cipher.Length));
        Assert.Equal(plain, Dec(cipher));
    }

    [Fact]
    public void FullSegmentIsExactlyOneMiB() =>
        Assert.Equal(1_048_576, Enc(new byte[SegmentCipher.PlainSegment]).Length);

    [Fact]
    public void TamperedByte_IsDetected()
    {
        var c = Enc(RandomNumberGenerator.GetBytes(SegmentCipher.PlainSegment * 2));
        c[1500] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => Dec(c));
    }

    [Fact]
    public void SwappedSegments_AreDetected()
    {
        var c = Enc(RandomNumberGenerator.GetBytes(SegmentCipher.PlainSegment * 2 + 10));
        var s = (byte[])c.Clone();
        Array.Copy(c, SegmentCipher.CipherSegment, s, 0, SegmentCipher.CipherSegment);
        Array.Copy(c, 0, s, SegmentCipher.CipherSegment, SegmentCipher.CipherSegment);
        Assert.ThrowsAny<CryptographicException>(() => Dec(s));
    }

    [Fact]
    public void TruncatedAtSegmentBoundary_IsDetected()
    {
        var c = Enc(RandomNumberGenerator.GetBytes(SegmentCipher.PlainSegment * 2 + 10));
        Assert.ThrowsAny<CryptographicException>(() => Dec(c[..(SegmentCipher.CipherSegment * 2)]));
    }

    [Fact]
    public void WrongVersion_Fails() =>
        Assert.ThrowsAny<CryptographicException>(() => Dec(Enc([1, 2, 3]), version: 2));

    [Fact]
    public void RandomAccess_DecryptsSingleSegmentByOffsetMap()
    {
        var plain = RandomNumberGenerator.GetBytes(SegmentCipher.PlainSegment * 3 + 5);
        var c = Enc(plain);
        long want = SegmentCipher.PlainSegment * 2 + 100; // 3-segment ichida
        long co = SegmentCipher.PlainToCipherOffset(want);
        Assert.Equal(2L * SegmentCipher.CipherSegment, co);
        using var aes = new AesGcm(Key, 16);
        var outBuf = new byte[SegmentCipher.PlainSegment];
        int n = SegmentCipher.DecryptSegment(aes, Prefix, 2, false, FileId, 1,
            c.AsSpan((int)co, SegmentCipher.CipherSegment), outBuf);
        Assert.Equal(plain.AsSpan(SegmentCipher.PlainSegment * 2, n).ToArray(), outBuf[..n]);
    }
}
