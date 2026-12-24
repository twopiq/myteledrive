using System.Security.Cryptography;
using System.Text.Json;

namespace TgDisk.Engine;

/// <summary>Bitta ulashish havolasi. Token — tasodifiy 128 bit (URL'da); faqat shu fayl, muddati va yuklashlar soni cheklangan.</summary>
public sealed record ShareLink(string Token, Guid FileId, string FileName, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, int MaxDownloads, int Downloads)
{
    public bool IsActiveAt(DateTimeOffset now) => now < ExpiresAt && (MaxDownloads <= 0 || Downloads < MaxDownloads);
}

/// <summary>Ulashish havolalari ombori (mahalliy JSON). Bekor qilingan havola darhol o'chiriladi.</summary>
public sealed class ShareStore
{
    private readonly string _path;
    private readonly Func<DateTimeOffset> _now;
    private readonly object _gate = new();
    private readonly Dictionary<string, ShareLink> _links = new(StringComparer.Ordinal);

    public ShareStore(string path, Func<DateTimeOffset>? now = null)
    {
        _path = path; _now = now ?? (() => DateTimeOffset.UtcNow);
        try { if (File.Exists(path) && JsonSerializer.Deserialize<List<ShareLink>>(File.ReadAllText(path)) is { } l) foreach (var x in l) _links[x.Token] = x; }
        catch (Exception e) when (e is IOException or JsonException) { }
    }

    /// <param name="hours">Amal qilish muddati, soat (1..24*365).</param>
    /// <param name="maxDownloads">0 — cheksiz.</param>
    public ShareLink Create(Guid fileId, string fileName, int hours, int maxDownloads)
    {
        hours = Math.Clamp(hours, 1, 24 * 365); maxDownloads = Math.Clamp(maxDownloads, 0, 100_000);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        var now = _now();
        var link = new ShareLink(token, fileId, fileName, now, now.AddHours(hours), maxDownloads, 0);
        lock (_gate) { _links[token] = link; Save(); }
        return link;
    }

    public bool Revoke(string token) { lock (_gate) { var ok = _links.Remove(token); if (ok) Save(); return ok; } }

    /// <summary>Faol havolalar (muddati o'tmagan, limiti tugamagan). Eskirganlari tozalanadi.</summary>
    public IReadOnlyList<ShareLink> Active()
    {
        lock (_gate)
        {
            var now = _now();
            var dead = _links.Values.Where(l => !l.IsActiveAt(now)).Select(l => l.Token).ToList();
            if (dead.Count > 0) { foreach (var t in dead) _links.Remove(t); Save(); }
            return [.. _links.Values.OrderByDescending(l => l.CreatedAt)];
        }
    }

    public ShareLink? Find(string token)
    {
        lock (_gate) return _links.TryGetValue(token, out var l) && l.IsActiveAt(_now()) ? l : null;
    }

    /// <summary>Yuklash boshlanganda chaqiriladi: faol bo'lsa hisoblagichni oshiradi va havolani qaytaradi, aks holda null.</summary>
    public ShareLink? TryConsume(string token)
    {
        lock (_gate)
        {
            if (!_links.TryGetValue(token, out var l) || !l.IsActiveAt(_now())) return null;
            var n = l with { Downloads = l.Downloads + 1 };
            _links[token] = n; Save();
            return n;
        }
    }

    /// <summary>Fayl o'chirilganda uning havolalari ham bekor qilinadi.</summary>
    public int RevokeForFile(Guid fileId)
    {
        lock (_gate)
        {
            var t = _links.Values.Where(l => l.FileId == fileId).Select(l => l.Token).ToList();
            foreach (var x in t) _links.Remove(x);
            if (t.Count > 0) Save();
            return t.Count;
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
            var tmp = _path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(_links.Values.ToList()));
            File.Move(tmp, _path, overwrite: true);
        }
        catch (IOException) { }
    }
}
