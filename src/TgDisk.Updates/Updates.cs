using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace TgDisk.Updates;

/// <summary>SemVer: major.minor.patch[-prerelease]. Oldidagi "v" va build metadata (+...) e'tiborga olinmaydi.</summary>
public readonly record struct SemVer(int Major, int Minor, int Patch, string Pre) : IComparable<SemVer>
{
    private static readonly Regex Rx = new(@"^v?(\d+)\.(\d+)\.(\d+)(?:-([0-9A-Za-z.-]+))?(?:\+.*)?$", RegexOptions.Compiled);

    public static bool TryParse(string? s, out SemVer v)
    {
        v = default;
        var m = Rx.Match(s?.Trim() ?? "");
        if (!m.Success || !int.TryParse(m.Groups[1].Value, out var a) || !int.TryParse(m.Groups[2].Value, out var b) || !int.TryParse(m.Groups[3].Value, out var c)) return false;
        v = new SemVer(a, b, c, m.Groups[4].Value);
        return true;
    }

    public int CompareTo(SemVer o)
    {
        int c = Major.CompareTo(o.Major); if (c != 0) return c;
        c = Minor.CompareTo(o.Minor); if (c != 0) return c;
        c = Patch.CompareTo(o.Patch); if (c != 0) return c;
        if (Pre.Length == 0 && o.Pre.Length == 0) return 0;
        if (Pre.Length == 0) return 1;      // 1.0.0 > 1.0.0-rc1
        if (o.Pre.Length == 0) return -1;
        return ComparePre(Pre, o.Pre);
    }

    private static int ComparePre(string a, string b)
    {
        var x = a.Split('.'); var y = b.Split('.');
        for (int i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            bool nx = int.TryParse(x[i], out var ix), ny = int.TryParse(y[i], out var iy);
            int c = nx && ny ? ix.CompareTo(iy) : nx ? -1 : ny ? 1 : string.CompareOrdinal(x[i], y[i]);
            if (c != 0) return c;
        }
        return x.Length.CompareTo(y.Length);
    }

    public override string ToString() => $"{Major}.{Minor}.{Patch}" + (Pre.Length > 0 ? "-" + Pre : "");
}

public sealed record ReleaseInfo(SemVer Version, string Tag, string PageUrl, string ZipName, string ZipUrl, string SumsUrl);

public sealed class UpdateException(string message) : Exception(message);

public interface IUpdateService
{
    /// <summary>Joriy versiyadan yangi release bo'lsa qaytaradi, aks holda null.</summary>
    Task<ReleaseInfo?> CheckAsync(string currentVersion, CancellationToken ct = default);
    /// <summary>Zip'ni yuklaydi, SHA-256 ni tekshiradi va <paramref name="destDir"/> ga ochadi. Qaytadi: ochilgan papka.</summary>
    Task<string> DownloadAsync(ReleaseInfo release, string destDir, IProgress<double>? progress = null, CancellationToken ct = default);
}

/// <summary>
/// GitHub Releases orqali yangilanish: faqat oddiy GET (hech qanday foydalanuvchi ma'lumoti yuborilmaydi), faqat HTTPS va
/// ishonchli GitHub hostlari. Hech narsani almashtirmaydi va kod bajarmaydi — ochilgan papka haqida xabar beradi.
/// </summary>
public sealed class GitHubUpdateService(HttpClient http, string repo) : IUpdateService
{
    private static readonly Regex RepoRx = new(@"^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$", RegexOptions.Compiled);
    private static readonly Regex ZipRx = new(@"^TgDisk-.+-win-x64(-UNSIGNED)?\.zip$", RegexOptions.Compiled);
    private static readonly string[] TrustedHosts = ["github.com", "api.github.com", "objects.githubusercontent.com", "release-assets.githubusercontent.com"];

    public static HttpClient CreateClient()
    {
        var c = new HttpClient(new HttpClientHandler { MaxAutomaticRedirections = 5 }) { Timeout = TimeSpan.FromMinutes(30) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("TgDisk"); // umumiy nom: shaxsiy ma'lumot yo'q
        c.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return c;
    }

    public async Task<ReleaseInfo?> CheckAsync(string currentVersion, CancellationToken ct = default)
    {
        if (!RepoRx.IsMatch(repo)) throw new UpdateException("Noto'g'ri repozitoriy nomi.");
        if (!SemVer.TryParse(currentVersion, out var current)) throw new UpdateException("Joriy versiya noma'lum: " + currentVersion);
        var json = await GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest", ct).ConfigureAwait(false);
        return ParseRelease(json, current);
    }

    /// <summary>GitHub javobidan yangi (current'dan katta) release'ni ajratadi; draft/prerelease yoki mos zip yo'q bo'lsa null.</summary>
    public static ReleaseInfo? ParseRelease(string json, SemVer current)
    {
        JsonElement root;
        try { root = JsonDocument.Parse(json).RootElement; }
        catch (JsonException) { throw new UpdateException("GitHub javobi noto'g'ri."); }
        if (root.ValueKind != JsonValueKind.Object) throw new UpdateException("GitHub javobi noto'g'ri.");
        if (Bool(root, "draft") || Bool(root, "prerelease")) return null;
        var tag = Str(root, "tag_name");
        if (!SemVer.TryParse(tag, out var v) || v.CompareTo(current) <= 0) return null;
        string? zipName = null, zipUrl = null, sums = null;
        if (root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            foreach (var a in assets.EnumerateArray())
            {
                var name = Str(a, "name"); var url = Str(a, "browser_download_url");
                if (ZipRx.IsMatch(name)) { zipName = name; zipUrl = url; }
                else if (name == "SHA256SUMS.txt") sums = url;
            }
        if (zipUrl is null || sums is null) return null; // to'liq (zip + hash) bo'lmagan release e'lon qilinmaydi
        return new ReleaseInfo(v, tag, Str(root, "html_url"), zipName!, zipUrl, sums);
    }

    public async Task<string> DownloadAsync(ReleaseInfo r, string destDir, IProgress<double>? progress = null, CancellationToken ct = default)
    {
        var dir = Path.Combine(destDir, r.Version.ToString());
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(dir);
        var zipPath = Path.Combine(dir, Path.GetFileName(r.ZipName));
        try
        {
            var sums = await GetStringAsync(r.SumsUrl, ct).ConfigureAwait(false);
            var expected = ExpectedHash(sums, r.ZipName) ?? throw new UpdateException("SHA256SUMS.txt da zip uchun hash yo'q.");
            await DownloadFileAsync(r.ZipUrl, zipPath, progress, ct).ConfigureAwait(false);
            var actual = await HashAsync(zipPath, ct).ConfigureAwait(false);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                throw new UpdateException("SHA-256 mos kelmadi — yuklangan fayl o'chirildi.");
            var extracted = Path.Combine(dir, "TgDisk");
            SafeExtract(zipPath, extracted);
            return extracted;
        }
        catch { try { Directory.Delete(dir, true); } catch (IOException) { } throw; }
    }

    public static string? ExpectedHash(string sums, string fileName)
    {
        foreach (var line in sums.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var m = Regex.Match(line.Trim(), @"^([0-9a-fA-F]{64})\s+\*?(.+)$");
            if (m.Success && m.Groups[2].Value.Trim() == fileName) return m.Groups[1].Value.ToLowerInvariant();
        }
        return null;
    }

    /// <summary>Zip-slip'dan himoyalangan ochish: papkadan tashqariga chiqadigan yozuv xato.</summary>
    public static void SafeExtract(string zip, string dest)
    {
        Directory.CreateDirectory(dest);
        var root = Path.GetFullPath(dest) + Path.DirectorySeparatorChar;
        using var z = ZipFile.OpenRead(zip);
        foreach (var e in z.Entries)
        {
            var target = Path.GetFullPath(Path.Combine(dest, e.FullName));
            if (!target.StartsWith(root, StringComparison.Ordinal)) throw new UpdateException("Zip ichida xavfli yo'l: " + e.FullName);
            if (e.FullName.EndsWith('/') || e.FullName.EndsWith('\\')) { Directory.CreateDirectory(target); continue; }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            e.ExtractToFile(target, overwrite: true);
        }
    }

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var f = File.OpenRead(path);
        return Convert.ToHexString(await SHA256.HashDataAsync(f, ct).ConfigureAwait(false)).ToLowerInvariant();
    }

    private static void CheckUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps || !TrustedHosts.Contains(u.Host, StringComparer.OrdinalIgnoreCase))
            throw new UpdateException("Ishonchsiz manzil: " + url);
    }

    private async Task<string> GetStringAsync(string url, CancellationToken ct)
    {
        CheckUrl(url);
        using var resp = await http.GetAsync(url, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new UpdateException($"GitHub javobi: {(int)resp.StatusCode}");
        CheckUrl(resp.RequestMessage?.RequestUri?.ToString() ?? url); // yo'naltirishdan keyin ham ishonchli host
        return await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
    }

    private async Task DownloadFileAsync(string url, string path, IProgress<double>? progress, CancellationToken ct)
    {
        CheckUrl(url);
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) throw new UpdateException($"Yuklash xatosi: {(int)resp.StatusCode}");
        CheckUrl(resp.RequestMessage?.RequestUri?.ToString() ?? url);
        long total = resp.Content.Headers.ContentLength ?? -1, done = 0;
        await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true);
        var buf = new byte[1 << 16]; int n;
        while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
        {
            await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
            done += n;
            if (total > 0) progress?.Report((double)done / total);
        }
    }

    private static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString()! : "";
    private static bool Bool(JsonElement e, string name) => e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;
}
