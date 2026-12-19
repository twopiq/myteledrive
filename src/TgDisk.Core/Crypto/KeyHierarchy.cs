using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;

namespace TgDisk.Core.Crypto;

public readonly record struct Argon2Params(int MemoryKiB, int Iterations, int Parallelism)
{
    /// <summary>RFC 9106 tavsiyasi: m=64 MiB, t=3, p=1.</summary>
    public static readonly Argon2Params Default = new(64 * 1024, 3, 1);
}

/// <summary>Parol → KEK → MasterKey → FileKey/IndexKey ierarxiyasi.</summary>
public static class KeyHierarchy
{
    public const int KeySize = 32;
    public const int SaltSize = 16;

    public static byte[] DeriveKek(ReadOnlySpan<char> password, byte[] salt, Argon2Params p)
    {
        byte[] pw = Encoding.UTF8.GetBytes(password.ToArray());
        try
        {
            using var argon = new Argon2id(pw)
            {
                Salt = salt,
                MemorySize = p.MemoryKiB,
                Iterations = p.Iterations,
                DegreeOfParallelism = p.Parallelism,
            };
            return argon.GetBytes(KeySize);
        }
        finally { CryptographicOperations.ZeroMemory(pw); }
    }

    public static byte[] NewMasterKey() => RandomNumberGenerator.GetBytes(KeySize);
    public static byte[] NewSalt() => RandomNumberGenerator.GetBytes(SaltSize);

    /// <summary>MasterKey'ni KEK bilan o'raydi: nonce(12) || cipher(32) || tag(16).</summary>
    public static byte[] Wrap(byte[] kek, byte[] masterKey)
    {
        var nonce = RandomNumberGenerator.GetBytes(SegmentCipher.NonceSize);
        var output = new byte[nonce.Length + masterKey.Length + SegmentCipher.TagSize];
        nonce.CopyTo(output, 0);
        using var aes = new AesGcm(kek, SegmentCipher.TagSize);
        aes.Encrypt(nonce, masterKey, output.AsSpan(nonce.Length, masterKey.Length),
            output.AsSpan(nonce.Length + masterKey.Length, SegmentCipher.TagSize), "tgdisk-master"u8);
        return output;
    }

    /// <summary>Parol noto'g'ri bo'lsa <see cref="CryptographicException"/>.</summary>
    public static byte[] Unwrap(byte[] kek, byte[] wrapped)
    {
        int keyLen = wrapped.Length - SegmentCipher.NonceSize - SegmentCipher.TagSize;
        if (keyLen <= 0) throw new CryptographicException("O'ralgan kalit noto'g'ri.");
        var key = new byte[keyLen];
        using var aes = new AesGcm(kek, SegmentCipher.TagSize);
        aes.Decrypt(wrapped.AsSpan(0, SegmentCipher.NonceSize), wrapped.AsSpan(SegmentCipher.NonceSize, keyLen),
            wrapped.AsSpan(SegmentCipher.NonceSize + keyLen, SegmentCipher.TagSize), key, "tgdisk-master"u8);
        return key;
    }

    public static byte[] DeriveFileKey(byte[] masterKey, ReadOnlySpan<byte> fileId, int version)
    {
        var info = new byte[4 + fileId.Length + 4];
        "file"u8.CopyTo(info);
        fileId.CopyTo(info.AsSpan(4));
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(info.AsSpan(4 + fileId.Length), version);
        return HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, KeySize, info: info);
    }

    public static byte[] DeriveIndexKey(byte[] masterKey) =>
        HKDF.DeriveKey(HashAlgorithmName.SHA256, masterKey, KeySize, info: "index"u8.ToArray());
}
