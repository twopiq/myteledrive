using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using TgDisk.Core.Crypto;

namespace TgDisk.Infrastructure;

/// <summary>
/// "Portable (parol bilan)" vault: vault.bin = "TGV1" | m | t | p | salt16 | nonce12 | tag16 | cipher.
/// KEK = Argon2id(parol, salt). Istalgan kompyuterda parol bilan ochiladi.
/// </summary>
public sealed class PasswordVault : ISecretVault
{
    private static readonly byte[] Magic = "TGV1"u8.ToArray();
    private const int HeaderSize = 4 + 12 + 16;

    private readonly string _path;
    private readonly Argon2Params _params;
    private readonly Dictionary<string, string> _data = new();
    private byte[] _salt = [];
    private byte[]? _kek;

    public PasswordVault(string path, Argon2Params? p = null) { _path = path; _params = p ?? Argon2Params.Default; }

    public bool Exists => File.Exists(_path);
    public bool IsUnlocked => _kek is not null;

    public void Create(string password)
    {
        _salt = KeyHierarchy.NewSalt();
        _kek = KeyHierarchy.DeriveKek(password, _salt, _params);
        _data.Clear();
        Save();
    }

    /// <summary>Parol noto'g'ri yoki fayl buzilgan bo'lsa false.</summary>
    public bool TryUnlock(string password)
    {
        var raw = File.ReadAllBytes(_path);
        if (raw.Length < HeaderSize + 28 || !raw.AsSpan(0, 4).SequenceEqual(Magic)) return false;
        var p = new Argon2Params(BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(4)),
            BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(8)), BinaryPrimitives.ReadInt32BigEndian(raw.AsSpan(12)));
        var salt = raw.AsSpan(16, 16).ToArray();
        var kek = KeyHierarchy.DeriveKek(password, salt, p);
        int off = 32;
        var nonce = raw.AsSpan(off, 12); var tag = raw.AsSpan(off + 12, 16);
        var cipher = raw.AsSpan(off + 28);
        var plain = new byte[cipher.Length];
        try
        {
            using var aes = new AesGcm(kek, 16);
            aes.Decrypt(nonce, cipher, tag, plain, raw.AsSpan(0, 32));
        }
        catch (CryptographicException) { CryptographicOperations.ZeroMemory(kek); return false; }
        _data.Clear();
        foreach (var kv in JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? []) _data[kv.Key] = kv.Value;
        CryptographicOperations.ZeroMemory(plain);
        _salt = salt; _kek = kek;
        return true;
    }

    public string? Get(string key) { lock (_gate) return _data.GetValueOrDefault(key); }
    private readonly object _gate = new();
    public void Set(string key, string value) { lock (_gate) { Require(); _data[key] = value; Save(); } }
    public void Remove(string key) { lock (_gate) { Require(); if (_data.Remove(key)) Save(); } }

    public void Lock()
    {
        if (_kek is not null) CryptographicOperations.ZeroMemory(_kek);
        _kek = null; _data.Clear();
    }

    private void Require() { if (_kek is null) throw new InvalidOperationException("Vault qulflangan."); }

    private void Save()
    {
        Require();
        var plain = JsonSerializer.SerializeToUtf8Bytes(_data);
        var header = new byte[32];
        Magic.CopyTo(header, 0);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), _params.MemoryKiB);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(8), _params.Iterations);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(12), _params.Parallelism);
        _salt.CopyTo(header, 16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var cipher = new byte[plain.Length]; var tag = new byte[16];
        using (var aes = new AesGcm(_kek!, 16)) aes.Encrypt(nonce, plain, cipher, tag, header);
        CryptographicOperations.ZeroMemory(plain);
        var tmp = _path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            fs.Write(header); fs.Write(nonce); fs.Write(tag); fs.Write(cipher); fs.Flush(true);
        }
        if (File.Exists(_path)) File.Replace(tmp, _path, null); else File.Move(tmp, _path);
    }
}
