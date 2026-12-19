using System.Buffers.Binary;
using System.Security.Cryptography;

namespace TgDisk.Core.Crypto;

/// <summary>
/// Segmentli AES-256-GCM (STREAM uslubi). Shifrlangan segment = 1 048 576 bayt
/// (1 048 560 ochiq matn + 16 teg) — Telegram 1 MiB bloki bilan 1:1 mos.
/// Nonce = 4 bayt prefiks || 8 bayt segment indeksi. AAD = fileId || version || index || isLast.
/// </summary>
public static class SegmentCipher
{
    public const int TagSize = 16;
    public const int NonceSize = 12;
    public const int PrefixSize = 4;
    public const int CipherSegment = 1_048_576;
    public const int PlainSegment = CipherSegment - TagSize;

    public static long CipherLength(long plainLength)
    {
        if (plainLength == 0) return TagSize; // bo'sh fayl: bitta bo'sh segment
        long full = plainLength / PlainSegment, rest = plainLength % PlainSegment;
        return full * CipherSegment + (rest > 0 ? rest + TagSize : 0);
    }

    public static long PlainLength(long cipherLength)
    {
        if (cipherLength == TagSize) return 0;
        long full = cipherLength / CipherSegment, rest = cipherLength % CipherSegment;
        if (rest != 0 && rest <= TagSize) throw new CryptographicException("Shifrlangan uzunlik noto'g'ri.");
        return full * PlainSegment + (rest > 0 ? rest - TagSize : 0);
    }

    public static long SegmentCount(long plainLength) =>
        plainLength == 0 ? 1 : (plainLength + PlainSegment - 1) / PlainSegment;

    public static long PlainToCipherOffset(long plainOffset) =>
        plainOffset / PlainSegment * CipherSegment;

    public static void EncryptSegment(AesGcm aes, ReadOnlySpan<byte> prefix, long index, bool isLast,
        ReadOnlySpan<byte> fileId, int version, ReadOnlySpan<byte> plain, Span<byte> output)
    {
        if (plain.Length > PlainSegment) throw new ArgumentException("Segment juda katta.", nameof(plain));
        if (output.Length < plain.Length + TagSize) throw new ArgumentException("Chiqish buferi kichik.", nameof(output));
        Span<byte> nonce = stackalloc byte[NonceSize];
        Span<byte> aad = stackalloc byte[fileId.Length + 13];
        Build(prefix, index, isLast, fileId, version, nonce, aad);
        aes.Encrypt(nonce, plain, output[..plain.Length], output.Slice(plain.Length, TagSize), aad);
    }

    /// <summary>Yaxlitlik buzilgan bo'lsa <see cref="CryptographicException"/> tashlaydi.</summary>
    public static int DecryptSegment(AesGcm aes, ReadOnlySpan<byte> prefix, long index, bool isLast,
        ReadOnlySpan<byte> fileId, int version, ReadOnlySpan<byte> cipherWithTag, Span<byte> plainOut)
    {
        if (cipherWithTag.Length < TagSize) throw new CryptographicException("Segment juda qisqa.");
        int n = cipherWithTag.Length - TagSize;
        if (plainOut.Length < n) throw new ArgumentException("Chiqish buferi kichik.", nameof(plainOut));
        Span<byte> nonce = stackalloc byte[NonceSize];
        Span<byte> aad = stackalloc byte[fileId.Length + 13];
        Build(prefix, index, isLast, fileId, version, nonce, aad);
        aes.Decrypt(nonce, cipherWithTag[..n], cipherWithTag[n..], plainOut[..n], aad);
        return n;
    }

    private static void Build(ReadOnlySpan<byte> prefix, long index, bool isLast,
        ReadOnlySpan<byte> fileId, int version, Span<byte> nonce, Span<byte> aad)
    {
        if (prefix.Length != PrefixSize) throw new ArgumentException("Prefiks 4 bayt bo'lishi shart.", nameof(prefix));
        prefix.CopyTo(nonce);
        BinaryPrimitives.WriteInt64BigEndian(nonce[PrefixSize..], index);
        fileId.CopyTo(aad);
        int p = fileId.Length;
        BinaryPrimitives.WriteInt32BigEndian(aad[p..], version);
        BinaryPrimitives.WriteInt64BigEndian(aad[(p + 4)..], index);
        aad[p + 12] = isLast ? (byte)1 : (byte)0;
    }

    /// <summary>Butun oqimni shifrlaydi; chiqish uzunligi <see cref="CipherLength"/> ga teng.</summary>
    public static void EncryptStream(ReadOnlySpan<byte> fileKey, ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> fileId,
        int version, Stream input, Stream output)
    {
        using var aes = new AesGcm(fileKey, TagSize);
        var plain = new byte[PlainSegment];
        var cipher = new byte[CipherSegment];
        int n = ReadFull(input, plain);
        long index = 0;
        while (true)
        {
            // keyingi segmentni oldindan o'qib, oxirgisini aniqlaymiz
            var next = new byte[PlainSegment];
            int m = n == PlainSegment ? ReadFull(input, next) : 0;
            bool last = m == 0;
            EncryptSegment(aes, prefix, index, last, fileId, version, plain.AsSpan(0, n), cipher);
            output.Write(cipher, 0, n + TagSize);
            if (last) break;
            plain = next; n = m; index++;
        }
    }

    public static void DecryptStream(ReadOnlySpan<byte> fileKey, ReadOnlySpan<byte> prefix, ReadOnlySpan<byte> fileId,
        int version, Stream input, Stream output)
    {
        using var aes = new AesGcm(fileKey, TagSize);
        var cipher = new byte[CipherSegment];
        var plain = new byte[PlainSegment];
        int n = ReadFull(input, cipher);
        if (n == 0) throw new CryptographicException("Bo'sh shifrlangan oqim.");
        long index = 0;
        while (true)
        {
            var next = new byte[CipherSegment];
            int m = n == CipherSegment ? ReadFull(input, next) : 0;
            bool last = m == 0;
            int len = DecryptSegment(aes, prefix, index, last, fileId, version, cipher.AsSpan(0, n), plain);
            output.Write(plain, 0, len);
            if (last) break;
            cipher = next; n = m; index++;
        }
    }

    private static int ReadFull(Stream s, byte[] buf)
    {
        int total = 0;
        while (total < buf.Length)
        {
            int r = s.Read(buf, total, buf.Length - total);
            if (r == 0) break;
            total += r;
        }
        return total;
    }
}
