using System.Security.Cryptography;
using System.Text.Json;

namespace TgDisk.Infrastructure;

/// <summary>
/// "Shu kompyuterda eslab qol" rejimi: vault.bin = "TGD2" || DPAPI(LocalMachine, entropy)(JSON) — shu kompyuterdagi BARCHA Windows
/// foydalanuvchilari ochadi (qayta login kerak emas). Eski "TGD1" (CurrentUser) seyf egasi ochganda TGD2 ga ko'chiriladi.
/// Boshqa kompyuterda ochilmaydi (TryOpen false) — portable parol rejimiga o'tish yoki qayta kirish kerak.
/// DIQQAT: LocalMachine — shu kompyuterdagi har qanday foydalanuvchi/jarayon seyfni o'qiy oladi; ko'proq himoya uchun portable parol seyfi.
/// </summary>
public sealed class DpapiVault : ISecretVault
{
    private static readonly byte[] Magic = "TGD2"u8.ToArray();
    private static readonly byte[] LegacyMagic = "TGD1"u8.ToArray();
    private static readonly byte[] Entropy = "TgDisk.AppSalt.v1"u8.ToArray();

    private readonly string _path;
    private readonly Func<byte[], byte[]> _protect;
    private readonly Func<byte[], byte[]> _unprotect;
    private readonly Dictionary<string, string> _data = new();
    private bool _open;

    public DpapiVault(string path, Func<byte[], byte[]>? protect = null, Func<byte[], byte[]>? unprotect = null)
    {
        _path = path;
        _protect = protect ?? DefaultProtect;
        _unprotect = unprotect ?? DefaultUnprotect; // instance metod: _legacyFile ga qaraydi
    }

    private bool _legacyFile; // ochilgan fayl TGD1 (CurrentUser) edi

    private static byte[] DefaultProtect(byte[] d) =>
        OperatingSystem.IsWindows() ? ProtectedData.Protect(d, Entropy, DataProtectionScope.LocalMachine)
                                    : throw new PlatformNotSupportedException("DPAPI faqat Windows'da.");

    private byte[] DefaultUnprotect(byte[] d) =>
        OperatingSystem.IsWindows() ? ProtectedData.Unprotect(d, Entropy, _legacyFile ? DataProtectionScope.CurrentUser : DataProtectionScope.LocalMachine)
                                    : throw new PlatformNotSupportedException("DPAPI faqat Windows'da.");

    public bool Exists => File.Exists(_path);
    public bool IsUnlocked => _open;

    public void Create() { _data.Clear(); _open = true; Save(); }

    /// <summary>Boshqa mashina/foydalanuvchi yoki buzilgan fayl bo'lsa false.</summary>
    public bool TryOpen()
    {
        try
        {
            var raw = File.ReadAllBytes(_path);
            if (raw.Length <= 4) return false;
            _legacyFile = raw.AsSpan(0, 4).SequenceEqual(LegacyMagic);
            if (!_legacyFile && !raw.AsSpan(0, 4).SequenceEqual(Magic)) return false;
            var plain = _unprotect(raw[4..]);
            _data.Clear();
            foreach (var kv in JsonSerializer.Deserialize<Dictionary<string, string>>(plain) ?? []) _data[kv.Key] = kv.Value;
            CryptographicOperations.ZeroMemory(plain);
            _open = true;
            if (_legacyFile)
            {
                // egasi ochdi: butun kompyuter uchun TGD2 ga ko'chiramiz (yozib bo'lmasa — eski holatda qoladi)
                try { Save(); _legacyFile = false; } catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException) { }
            }
            return true;
        }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException) { return false; }
    }

    public string? Get(string key) { lock (_gate) return _data.GetValueOrDefault(key); }
    private readonly object _gate = new();
    public void Set(string key, string value) { lock (_gate) { Require(); _data[key] = value; Save(); } }
    public void Remove(string key) { lock (_gate) { Require(); if (_data.Remove(key)) Save(); } }
    public void Lock() { _data.Clear(); _open = false; }

    private void Require() { if (!_open) throw new InvalidOperationException("Vault ochilmagan."); }

    private void Save()
    {
        var plain = JsonSerializer.SerializeToUtf8Bytes(_data);
        var prot = _protect(plain);
        CryptographicOperations.ZeroMemory(plain);
        var tmp = _path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            fs.Write(Magic); fs.Write(prot); fs.Flush(true);
        }
        if (File.Exists(_path)) File.Replace(tmp, _path, null); else File.Move(tmp, _path);
    }
}
