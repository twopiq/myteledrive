using System.Security.Cryptography;

namespace TgDisk.Core.Crypto;

/// <summary>Lokal indeks/jurnalni IndexKey bilan shifrlaydi (fayl nomlari diskda ochiq qolmasligi uchun). Format: nonce(12)||cipher||tag(16).</summary>
public interface IIndexProtector
{
    byte[] Protect(byte[] plain);
    byte[] Unprotect(byte[] protectedData);
}

public sealed class AesGcmIndexProtector(byte[] indexKey) : IIndexProtector
{
    public byte[] Protect(byte[] plain)
    {
        var nonce = RandomNumberGenerator.GetBytes(12);
        var res = new byte[12 + plain.Length + 16];
        nonce.CopyTo(res, 0);
        using var aes = new AesGcm(indexKey, 16);
        aes.Encrypt(nonce, plain, res.AsSpan(12, plain.Length), res.AsSpan(12 + plain.Length, 16), "tgdisk-index"u8);
        return res;
    }

    public byte[] Unprotect(byte[] d)
    {
        if (d.Length < 28) throw new CryptographicException("Indeks yozuvi juda qisqa.");
        var plain = new byte[d.Length - 28];
        using var aes = new AesGcm(indexKey, 16);
        aes.Decrypt(d.AsSpan(0, 12), d.AsSpan(12, plain.Length), d.AsSpan(12 + plain.Length, 16), plain, "tgdisk-index"u8);
        return plain;
    }
}
