namespace TgDisk.Infrastructure;

public enum VaultMode { None, MachineBound, Portable }

/// <summary>Sirlar ombori (api_hash, sessiya, ...). Ikki rejim: DPAPI (shu kompyuter) va parol (portable).</summary>
public interface ISecretVault
{
    bool Exists { get; }
    bool IsUnlocked { get; }
    string? Get(string key);
    void Set(string key, string value);
    void Remove(string key);
    void Lock();
}

public static class VaultDetector
{
    /// <summary>vault.bin boshidagi sehrli baytlardan rejimni aniqlaydi.</summary>
    public static VaultMode Detect(string path)
    {
        if (!File.Exists(path)) return VaultMode.None;
        Span<byte> m = stackalloc byte[4];
        using var fs = File.OpenRead(path);
        if (fs.Read(m) < 4) return VaultMode.None;
        if (m.SequenceEqual("TGV1"u8)) return VaultMode.Portable;
        if (m.SequenceEqual("TGD1"u8) || m.SequenceEqual("TGD2"u8)) return VaultMode.MachineBound;
        return VaultMode.None;
    }
}
