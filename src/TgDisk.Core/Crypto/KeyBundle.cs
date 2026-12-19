using System.Security.Cryptography;
using System.Text.Json;

namespace TgDisk.Core.Crypto;

/// <summary>
/// Parol bilan o'ralgan MasterKey (+ tekshiruv qiymati). Parolni o'zgartirish faqat qayta o'rashni talab qiladi — fayllar qayta shifrlanmaydi.
/// Tiklash kaliti — MasterKey'ning o'zi (hex), parol unutilganda yagona yo'l.
/// </summary>
public sealed record KeyBundle(int V, int MemoryKiB, int Iterations, int Parallelism, byte[] Salt, byte[] Wrapped, byte[] Check)
{
    public static (KeyBundle Bundle, byte[] MasterKey) Create(string password, Argon2Params? p = null)
    {
        var master = KeyHierarchy.NewMasterKey();
        return (Wrap(password, master, p ?? Argon2Params.Default), master);
    }

    public static KeyBundle Wrap(string password, byte[] master, Argon2Params? p = null)
    {
        var ap = p ?? Argon2Params.Default;
        var salt = KeyHierarchy.NewSalt();
        var kek = KeyHierarchy.DeriveKek(password, salt, ap);
        try { return new KeyBundle(1, ap.MemoryKiB, ap.Iterations, ap.Parallelism, salt, KeyHierarchy.Wrap(kek, master), CheckValue(master)); }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    /// <summary>Parol noto'g'ri bo'lsa <see cref="CryptographicException"/>.</summary>
    public byte[] Unwrap(string password)
    {
        if (string.IsNullOrEmpty(password)) throw new CryptographicException("Parol bo'sh.");
        var kek = KeyHierarchy.DeriveKek(password, Salt, new Argon2Params(MemoryKiB, Iterations, Parallelism));
        try { return KeyHierarchy.Unwrap(kek, Wrapped); }
        finally { CryptographicOperations.ZeroMemory(kek); }
    }

    public KeyBundle Rewrap(string oldPassword, string newPassword) =>
        Wrap(newPassword, Unwrap(oldPassword), new Argon2Params(MemoryKiB, Iterations, Parallelism));

    public bool Matches(byte[] master) => CryptographicOperations.FixedTimeEquals(Check, CheckValue(master));

    private static byte[] CheckValue(byte[] master) => HMACSHA256.HashData(master, "tgdisk-keycheck"u8)[..8];

    public string ToJson() => JsonSerializer.Serialize(this);
    public static KeyBundle? FromJson(string? json)
    {
        if (string.IsNullOrEmpty(json)) return null;
        try { return JsonSerializer.Deserialize<KeyBundle>(json); } catch (JsonException) { return null; }
    }

    /// <summary>"ABCD-EF01-..." ko'rinishidagi 64 belgili hex (qog'ozga yozib qo'yish uchun).</summary>
    public static string ExportRecoveryKey(byte[] master)
    {
        var hex = Convert.ToHexString(master);
        return string.Join('-', Enumerable.Range(0, hex.Length / 4).Select(i => hex.Substring(i * 4, 4)));
    }

    public static byte[]? TryParseRecoveryKey(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var hex = new string(text.Where(char.IsLetterOrDigit).ToArray());
        if (hex.Length != KeyHierarchy.KeySize * 2) return null;
        try { return Convert.FromHexString(hex); } catch (FormatException) { return null; }
    }
}
