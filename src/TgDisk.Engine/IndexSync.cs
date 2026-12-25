using System.Text.Json;
using System.Text.Json.Serialization;
using TgDisk.Core.Crypto;
using TgDisk.Core.Metadata;
using TgDisk.Core.Models;
using TgDisk.Telegram;

namespace TgDisk.Engine;

/// <summary>Kanal ichidagi indeks xabarining sarlavhasi. Shifrlash yoqilgan bo'lsa Kb — parol bilan o'ralgan kalit (yangi qurilma uchun).</summary>
public sealed record IndexCaption(
    [property: JsonPropertyName("app")] string App,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("v")] int V,
    [property: JsonPropertyName("dev")] string Dev,
    [property: JsonPropertyName("enc")] int Enc,
    [property: JsonPropertyName("ts")] long Ts,
    [property: JsonPropertyName("kb")] KeyBundle? Kb)
{
    public const string IndexKind = "index";

    public static IndexCaption? TryParse(string? caption)
    {
        if (string.IsNullOrEmpty(caption) || caption[0] != '{') return null;
        try
        {
            var c = JsonSerializer.Deserialize<IndexCaption>(caption);
            return c is { App: CaptionHeader.AppId, Kind: IndexKind } ? c : null;
        }
        catch (JsonException) { return null; }
    }
}

public sealed record PullResult(int Merged, int DevicesRead, int Skipped);

/// <summary>
/// Ko'p qurilma sinxronlash: har qurilma o'z indeks snapshot'ini kanalga yuklaydi (pin qilinadi), boshqalarni o'qib HLC bo'yicha birlashtiradi.
/// Shuningdek, qurilma yo'qolganda yoki qayta o'rnatilganda indeks kanaldan tiklanadi.
/// </summary>
public sealed class IndexSync(MetadataStore meta, ITelegramGateway tg, ChannelRef channel, Guid deviceId, FloodPolicy? policy = null)
{
    private readonly FloodPolicy _policy = policy ?? new FloodPolicy();
    private readonly Dictionary<string, int> _seen = new();
    private int? _lastPushed;
    private readonly Dictionary<string, (ChannelMessage Msg, IndexCaption Cap)> _latest = new();
    private int _scanned; // kanal tarixida ko'rilgan eng katta xabar ID (keyingi skanerlash shundan boshlanadi)

    /// <summary>Indeks shifrlanadigan bo'lsa (kalit mavjud) — o'rnatiladi; kalit bundle'i ham yuboriladi.</summary>
    public IIndexProtector? Protector { get; set; }
    public KeyBundle? Bundle { get; set; }
    /// <summary>Indeksga kiritilmaydigan tugunlar (masalan, sinxronlanmaydigan vaqtinchalik fayllar).</summary>
    public Func<Node, bool>? SkipNode { get; set; }
    public Action<string>? Log { get; set; }

    private string? _lastHash;
    private readonly List<int> _stale = [];

    private string Dev => deviceId.ToString("N");

    /// <summary>Joriy indeksni kanalga yuklaydi va pin qiladi; eski nusxani o'chiradi. Qaytadi: xabar ID.</summary>
    private readonly Dictionary<string, SortedSet<int>> _idsByDev = [];
    private Dictionary<Guid, string>? _prevNodes;

    /// <summary>Diagnostika: indeks nima uchun qayta yuklanayotganini log'ga yozadi (qaysi tugunlar o'zgargan).</summary>
    private void LogChanges(byte[] raw)
    {
        if (Log is null) return;
        try
        {
            var cur = MetadataStore.ParseSnapshot(raw).ToDictionary(n => n.Id, n => $"{n.Name} [{n.Clock.WallTicks}.{n.Clock.Counter}] size={n.Size} del={n.Deleted}");
            if (_prevNodes is null) Log($"Indeks yuklanmoqda: {cur.Count} ta tugun (birinchi marta).");
            else
            {
                var diff = cur.Where(kv => !_prevNodes.TryGetValue(kv.Key, out var o) || o != kv.Value).Select(kv => kv.Value)
                    .Concat(_prevNodes.Where(kv => !cur.ContainsKey(kv.Key)).Select(kv => "yo'qoldi: " + kv.Value)).ToList();
                Log(diff.Count == 0
                    ? "Indeks tugunlari o'zgarmagan (yuklash sababi: kalit/shifrlash sozlamasi yoki eski nusxalar)."
                    : $"Indeks o'zgargan tugunlar ({diff.Count}): " + string.Join("; ", diff.Take(5)));
            }
            _prevNodes = cur;
        }
        catch (Exception e) { Log("Indeks diagnostikasi bajarilmadi: " + e.Message); }
    }


    private void CollectStale(int keepId)
    {
        // bu qurilmaning tarixdagi barcha eski indeks xabarlari (oldingi ishga tushirish/versiyalardan qolganlari ham)
        foreach (var id in _idsByDev.GetValueOrDefault(Dev) ?? []) if (id < keepId) _stale.Add(id);
        // boshqa qurilmalarning ham eskirgan (yangisi bor) nusxalari ortiqcha — faqat eng yangisi qoladi
        foreach (var (dev, ids) in _idsByDev) if (dev != Dev && ids.Count > 1) foreach (var id in ids.Take(ids.Count - 1)) _stale.Add(id);
    }

    private async Task DeleteStaleAsync(int keepId)
    {
        var del = _stale.Distinct().Where(i => i != keepId).ToList();
        if (del.Count == 0) { _stale.Clear(); return; }
        try
        {
            await tg.DeleteMessagesAsync(channel, del, CancellationToken.None).ConfigureAwait(false);
            foreach (var set in _idsByDev.Values) set.RemoveWhere(del.Contains);
            _stale.Clear();
            Log?.Invoke($"Eski indeks nusxalari o'chirildi: {del.Count}.");
        }
        catch (Exception e) { Log?.Invoke($"Eski indeks xabarlarini o'chirib bo'lmadi (keyingi sinxronlashda qayta uriniladi): {e.GetType().Name}: {e.Message}"); }
    }

    public async Task<int> PushAsync(CancellationToken ct = default)
    {
        var raw = meta.ExportSnapshot(SkipNode);
        // indeks o'zgarmagan bo'lsa qayta yuklamaymiz (aks holda har sinxronlashda yangi .bin xabari va eski nusxalar to'planadi)
        // shifrlash yoqilishi / kalit bundle'i o'zgarishi ham yangi yuklashni talab qiladi (indeks mazmuni o'zgarmasa ham)
        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(raw))
            + (Protector is null ? "|0|" : "|1|") + JsonSerializer.Serialize(Bundle);
        if (_lastPushed is { } already && hash == _lastHash)
        {
            // yuklash shart emas, lekin ortiqcha eski nusxalar qolgan bo'lsa tozalaymiz
            CollectStale(already);
            if (_stale.Count > 0) await DeleteStaleAsync(already).ConfigureAwait(false);
            else Log?.Invoke("Indeks o'zgarmagan — qayta yuklanmadi.");
            return already;
        }
        LogChanges(raw);
        var payload = Protector is null ? raw : Protector.Protect(raw);
        var cap = new IndexCaption(CaptionHeader.AppId, IndexCaption.IndexKind, 1, Dev, Protector is null ? 0 : 1,
            DateTimeOffset.UtcNow.ToUnixTimeSeconds(), Bundle);
        var json = JsonSerializer.Serialize(cap);
        var up = await _policy.ExecuteAsync(async () =>
        {
            using var ms = new MemoryStream(payload, writable: false);
            return await tg.UploadStreamAsync(channel, ms, payload.Length, "tgdisk-index.bin", json, null, ct).ConfigureAwait(false);
        }, ct).ConfigureAwait(false);
        // qadash faqat ko'rinish uchun (indeks tarixdan topiladi): FLOOD_WAIT bo'lsa sinxronlashni 5 daqiqagacha kutdirmaymiz
        try { await _policy.ExecuteAsync(async () => { await tg.PinAsync(channel, up.MessageId, ct).ConfigureAwait(false); return 0; }, TimeSpan.FromSeconds(5), ct).ConfigureAwait(false); }
        catch (Exception e) when (e is TelegramFloodException or TelegramTransientException)
        { Log?.Invoke($"Indeks xabarini qadab bo'lmadi (e'tiborsiz qoldirildi): {e.Message}"); }

        if (_lastPushed is { } last) _stale.Add(last);
        else
            await foreach (var m in tg.ReadHistoryAsync(channel, 0, ct).ConfigureAwait(false))
                if (m.Id < up.MessageId && IndexCaption.TryParse(m.Caption) is { } c && c.Dev == Dev) _stale.Add(m.Id);
        CollectStale(up.MessageId);
        await DeleteStaleAsync(up.MessageId).ConfigureAwait(false);
        _lastHash = hash;
        _lastPushed = up.MessageId;
        if (!_idsByDev.TryGetValue(Dev, out var mine)) _idsByDev[Dev] = mine = [];
        mine.Add(up.MessageId);
        return up.MessageId;
    }

    /// <summary>Boshqa qurilmalarning eng yangi indekslarini o'qib birlashtiradi. Kalit yo'q bo'lsa shifrlangan indekslar o'tkazib yuboriladi.</summary>
    public async Task<PullResult> PullAsync(CancellationToken ct = default)
    {
        var latest = await LatestIndexMessagesAsync(ct).ConfigureAwait(false);
        int merged = 0, read = 0, skipped = 0;
        foreach (var (dev, (msg, cap)) in latest)
        {
            if (dev == Dev) continue;
            if (_seen.TryGetValue(dev, out var seen) && seen >= msg.Id) continue;
            if (cap.Enc == 1 && Protector is null) { skipped++; continue; }
            var data = await DownloadAsync(msg.Document!, ct).ConfigureAwait(false);
            IReadOnlyList<Core.Models.Node> nodes;
            try
            {
                if (cap.Enc == 1) data = Protector!.Unprotect(data);
                nodes = MetadataStore.ParseSnapshot(data);
            }
            catch (System.Security.Cryptography.CryptographicException) { skipped++; continue; } // boshqa kalit
            merged += meta.Merge(nodes);
            _seen[dev] = msg.Id; read++;
        }
        return new PullResult(merged, read, skipped);
    }

    /// <summary>Kanaldagi eng yangi indeksdan kalit bundle'ini oladi (yangi qurilmada parol bilan ochish uchun). Yo'q bo'lsa null.</summary>
    public async Task<KeyBundle?> FetchKeyBundleAsync(CancellationToken ct = default)
    {
        var latest = await LatestIndexMessagesAsync(ct).ConfigureAwait(false);
        return latest.Values.Where(v => v.Cap.Kb is not null).OrderByDescending(v => v.Msg.Id).Select(v => v.Cap.Kb).FirstOrDefault();
    }

    private async Task<Dictionary<string, (ChannelMessage Msg, IndexCaption Cap)>> LatestIndexMessagesAsync(CancellationToken ct)
    {
        // birinchi marta — to'liq skan, keyin faqat yangi xabarlar (indeks xabarlari har doim yangi ID bilan qo'yiladi)
        await foreach (var m in tg.ReadHistoryAsync(channel, _scanned, ct).ConfigureAwait(false))
        {
            _scanned = Math.Max(_scanned, m.Id);
            if (m.Document is null || IndexCaption.TryParse(m.Caption) is not { } c) continue;
            if (!_idsByDev.TryGetValue(c.Dev, out var set)) _idsByDev[c.Dev] = set = [];
            set.Add(m.Id);
            if (!_latest.TryGetValue(c.Dev, out var cur) || cur.Msg.Id < m.Id) _latest[c.Dev] = (m, c);
        }
        return new Dictionary<string, (ChannelMessage Msg, IndexCaption Cap)>(_latest);
    }

    private async Task<byte[]> DownloadAsync(DocLocation loc, CancellationToken ct)
    {
        var buf = new byte[loc.Size];
        const int Block = 1 << 20;
        for (long off = 0; off < loc.Size; off += Block)
        {
            int want = (int)Math.Min(Block, loc.Size - off);
            long o = off;
            int got = await _policy.ExecuteAsync(() => tg.ReadBlockAsync(loc, o, buf.AsMemory((int)o, want), ct), ct).ConfigureAwait(false);
            if (got != want) throw new IOException("Indeks to'liq yuklanmadi.");
        }
        return buf;
    }
}
