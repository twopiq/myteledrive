namespace TgDisk.Infrastructure;

/// <summary>Barcha ma'lumot .exe yonidagi TgDisk-data\ papkasida; yozib bo'lmasa ogohlantirish bilan zaxira joy.</summary>
public sealed class PortablePaths
{
    public const string DataFolderName = "TgDisk-data";
    public string Root { get; }
    public bool UsingFallback { get; }

    public string Config => Path.Combine(Root, "config.json");
    public string Vault => Path.Combine(Root, "vault.bin");
    public string Logs => Path.Combine(Root, "logs");
    public string Staging => Path.Combine(Root, "staging");
    public string BlockCache => Path.Combine(Root, "cache", "blocks");
    public string Thumbs => Path.Combine(Root, "cache", "thumbs");
    public string AccountDir(string accountId) => Path.Combine(Root, "accounts", accountId);
    public string IndexDir(string accountId) => Path.Combine(AccountDir(accountId), "index");

    private PortablePaths(string root, bool fallback) { Root = root; UsingFallback = fallback; }

    /// <param name="exeDir">.exe joylashgan papka.</param>
    /// <param name="allowFallback">Yozib bo'lmasa %LOCALAPPDATA%\TgDisk ga o'tishga ruxsat (foydalanuvchi roziligi bilan).</param>
    public static PortablePaths Resolve(string exeDir, bool allowFallback = false, string? fallbackRoot = null)
    {
        var primary = Path.Combine(exeDir, DataFolderName);
        if (TryPrepare(primary)) return Create(primary, false);
        if (!allowFallback) throw new UnauthorizedAccessException($"'{primary}' papkasiga yozib bo'lmaydi.");
        var fb = fallbackRoot ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TgDisk");
        if (!TryPrepare(fb)) throw new UnauthorizedAccessException($"'{fb}' papkasiga ham yozib bo'lmaydi.");
        return Create(fb, true);
    }

    private static PortablePaths Create(string root, bool fb)
    {
        var p = new PortablePaths(root, fb);
        foreach (var d in new[] { p.Logs, p.Staging, p.BlockCache, p.Thumbs })
            Directory.CreateDirectory(d);
        return p;
    }

    private static bool TryPrepare(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            var probe = Path.Combine(dir, $".w{Guid.NewGuid():N}");
            File.WriteAllBytes(probe, [0]);
            File.Delete(probe);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
