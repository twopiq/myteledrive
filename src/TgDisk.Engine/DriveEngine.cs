using System.Collections.Concurrent;
using System.Security.Cryptography;
using TgDisk.Core.Chunking;
using TgDisk.Core.Crypto;
using TgDisk.Core.Metadata;
using TgDisk.Core.Models;
using TgDisk.Telegram;

namespace TgDisk.Engine;

public sealed record EngineOptions(
    long ChunkSize = ChunkPlanner.DefaultChunk,
    int ReadAheadBlocks = 8,
    int SequentialThreshold = 3,
    /// <summary>Fayl boshidan oxirigacha ketma-ket to'liq o'qilgach (masalan, nusxalash tugagach) uning keshdagi bloklarini o'chiradi.</summary>
    bool EvictCacheAfterFullRead = true,
    /// <summary>Yuklab bo'lingan fayllarning mahalliy nusxalari (kesh) jami hajmi chegarasi; oshsa eng uzoq ishlatilmaganlari o'chadi.</summary>
    long RetainMaxBytes = long.MaxValue,
    /// <summary>O'chirilgan fayl xabarlari Telegram'da shuncha kun saqlanadi (savat). 0 — darhol o'chiriladi.</summary>
    int RetentionDays = 0,
    /// <summary>Fayl almashtirilganda oldingi versiyalardan nechtasi saqlanadi. 0 — saqlanmaydi.</summary>
    int KeepVersions = 0);

/// <summary>
/// Virtual disk dvigateli: metadata + Telegram + kesh. Mount qatlami (WinFsp va h.k.) faqat shu sinfni chaqiradi.
/// Yozish — write-back: staging faylga yoziladi, Flush'da bo'laklab yuklanadi (outbox orqali, qayta tiklanadigan).
/// </summary>
/// <summary>Staging yopilgan yoki ochilmagan: yozishdan oldin PrepareWriteAsync chaqirilishi kerak.</summary>
/// <summary>Dvigatel shifrlash holati. MasterKey bo'lsa shifrlangan fayllar o'qiladi; EncryptNew bo'lsa yangi yuklashlar shifrlanadi.</summary>
public sealed class EngineCrypto(byte[] masterKey, bool encryptNew)
{
    public byte[] MasterKey { get; } = masterKey;
    public volatile bool EncryptNew = encryptNew;
}

/// <summary>Shifrlangan versiyani o'qish uchun kalit yo'q (qulflangan / kalit tiklanmagan).</summary>
public sealed class KeyUnavailableException() : InvalidOperationException("Shifrlash kaliti mavjud emas.");

public sealed class NotPreparedException() : InvalidOperationException("Avval PrepareWriteAsync.");

public sealed class DriveEngine : IAsyncDisposable
{
    private const long Block = ChunkPlanner.BlockSize;

    private readonly MetadataStore _meta;
    private readonly ITelegramGateway _tg;
    private readonly BlockCache _cache;
    private readonly Outbox _outbox;
    private readonly string _stagingDir;
    private readonly EngineOptions _opt;
    private readonly FloodPolicy _policy;
    private readonly ConcurrentDictionary<long, ChannelRef> _channels = new();
    private readonly ChannelRef _channel;

    /// <summary>Shifrlashni ish vaqtida yoqish/o'chirish mumkin (null — shifrlash yo'q).</summary>
    public volatile EngineCrypto? Crypto;

    /// <summary>"Papka = kanal": yoqilgan bo'lsa, ildizdagi har bir papka birinchi yuklashda o'z Telegram kanalini oladi.</summary>
    public volatile bool FolderChannels;
    public string ChannelTitlePrefix { get; set; } = "TgDisk";

    private readonly ConcurrentDictionary<Guid, Staging> _staging = new();
    /// <summary>Yuklab bo'lingan fayllarning mahalliy nusxasi (kesh): dastur yopilguncha saqlanadi va o'qishlar shundan beriladi. Qiymat — versiya.</summary>
    private readonly ConcurrentDictionary<Guid, int> _retained = new();
    private readonly ConcurrentDictionary<Guid, long> _retainedUsed = new(); // oxirgi foydalanish (tick) — LRU uchun
    private long _useTick;
    private readonly ConcurrentDictionary<(long Doc, long Block), Task<byte[]>> _inflight = new();
    private readonly ConcurrentDictionary<Guid, (long NextOffset, int Streak)> _seq = new();
    private readonly ConcurrentBag<Task> _background = new();
    private readonly SemaphoreSlim _outboxLock = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();

    /// <summary>Chiqishda: davom etayotgan yuklashlarni to'xtatadi (fayllar staging va outbox'da qoladi, keyingi ishga tushirishda davom etadi).</summary>
    public void CancelUploads() { try { _shutdown.Cancel(); } catch (ObjectDisposedException) { } }

    private sealed class Staging(FileStream fs)
    {
        public FileStream Fs { get; } = fs;
        public bool Dirty;
        public volatile bool Closed;   // yuklangandan keyin staging yopiladi; yozuvchi qayta Prepare qilishi kerak
        public readonly SemaphoreSlim Gate = new(1, 1);
    }

    /// <summary>Ixtiyoriy tashxis logi (masalan, har bir chunk yuklash tezligi).</summary>
    public Action<string>? Log { get; set; }

    /// <summary>
    /// Papka ⇄ shaxsiy kanal ikki tomonlama: "{prefiks} · Nom" nomli o'z kanallari (masalan telefonda yaratilgan) avtomatik papka bo'ladi,
    /// papka/kanal nomi o'zgarsa ikkinchisi ham o'zgaradi, kanalga tashlangan begona fayllar papkada ko'rinadi.
    /// Kanal HECH QACHON yaratilmaydi/o'chirilmaydi (kanal soni limiti uchun); o'chirilgan papka qayta tiklanmaydi.
    /// </summary>
    public bool SyncChannelFolders { get; set; }
    private readonly ConcurrentDictionary<long, int> _folderScanned = new();
    private static Guid ChannelFolderId(long channelId) =>
        new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes($"tgdisk-chanfolder:{channelId}")));
    private string TitlePrefix => ChannelTitlePrefix + " · ";

    /// <summary>Qaytadi: o'zgarishlar soni (yangi papka, nom o'zgarishi, import qilingan fayl).</summary>
    public async Task<int> SyncChannelFoldersAsync(CancellationToken ct = default)
    {
        if (!SyncChannelFolders) return 0;
        var own = await _policy.ExecuteAsync(() => _tg.ListOwnChannelsAsync(ct), ct).ConfigureAwait(false);
        int changes = 0;
        foreach (var ch in own)
        {
            if (ch.Id == _channel.Id) continue;
            var bound = _meta.FindByChannel(ch.Id);
            if (bound is null)
            {
                if (!ch.Title.StartsWith(TitlePrefix, StringComparison.Ordinal)) continue;
                var name = SanitizeName(ch.Title[TitlePrefix.Length..]);
                var id = ChannelFolderId(ch.Id);
                if (name is null || _meta.ExistsIncludingDeleted(id)) continue; // foydalanuvchi papkani o'chirgan bo'lsa qayta tiklanmaydi
                var f = _meta.EnsureFolderWithId(id, Node.RootId, name);
                _meta.SetChannel(f.Id, ch.Id, ch.Title);
                _channels[ch.Id] = ch; changes++;
                Log?.Invoke($"Telegram kanali papka bo'ldi: '{ch.Title}' → \\{f.Name}.");
                continue;
            }
            _channels[ch.Id] = ch;
            if (ch.Title != bound.ChannelTitle) // Telegram tomonida nom o'zgargan
            {
                if (ch.Title.StartsWith(TitlePrefix, StringComparison.Ordinal) && SanitizeName(ch.Title[TitlePrefix.Length..]) is { } nn && nn != bound.Name)
                {
                    try { _meta.Rename(bound.Id, bound.ParentId, nn); Log?.Invoke($"Kanal nomi o'zgargan: papka '{bound.Name}' → '{nn}'."); }
                    catch (Exception e) when (e is IOException or InvalidOperationException) { Log?.Invoke($"Papkani qayta nomlab bo'lmadi ('{nn}'): {e.Message}"); continue; }
                }
                _meta.SetChannel(bound.Id, ch.Id, ch.Title); changes++;
            }
        }
        changes += await ImportFolderChannelsAsync(ct).ConfigureAwait(false);
        return changes;
    }

    private async Task<int> ImportFolderChannelsAsync(CancellationToken ct)
    {
        int added = 0;
        foreach (var f in _meta.ChannelFolders())
        {
            if (!_channels.TryGetValue(f.ChannelId!.Value, out var ch)) continue;
            await foreach (var m in _tg.ReadHistoryAsync(ch, _folderScanned.GetValueOrDefault(ch.Id), ct).ConfigureAwait(false))
            {
                _folderScanned[ch.Id] = Math.Max(_folderScanned.GetValueOrDefault(ch.Id), m.Id);
                if (m.Document is not { } d || d.Size <= 0 || IsOwnCaption(m.Caption)) continue;
                var id = ImportId(d.Channel.Id, m.Id);
                if (_meta.ExistsIncludingDeleted(id)) continue;
                string name = SanitizeName(m.FileName) ?? $"telegram_{m.Id}";
                var chunk = new Chunk(0, 0, d.Size, d.Channel.Id, m.Id, d.DocumentId, d.AccessHash, d.FileReference, d.DcId, d.PhotoSize);
                if (_meta.ImportFile(id, f.Id, name, d.Size, m.Date, new FileVersion(1, "", false, null, [chunk])) is not null) added++;
            }
        }
        if (added > 0) Log?.Invoke($"Papka kanallaridan {added} ta fayl diskka qo'shildi.");
        return added;
    }

    /// <summary>Import qilingan fayllar "Telegram" ichida turi bo'yicha papkalarga (Rasmlar, Videolar, ...) joylansin.</summary>
    public bool ImportByCategory { get; set; }

    /// <summary>Kanalga tashqaridan (forward/qo'lda) qo'yilgan hujjatlarni diskda ko'rsatish uchun papka nomi.</summary>
    public string ImportFolderName { get; set; } = "Telegram";
    private int _importScanned; // kanal tarixida ko'rilgan eng katta xabar ID (keyingi skanerlash shundan boshlanadi)
    private static readonly Guid ImportFolderId = new("7e1e6a00-0000-4000-8000-000000000001");

    private static Guid ImportId(long channelId, int messageId) =>
        new(System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes($"tgdisk-import:{channelId}:{messageId}")));

    private static bool IsOwnCaption(string? caption) =>
        !string.IsNullOrEmpty(caption) && caption[0] == '{' && caption.Contains("\"app\":\"" + CaptionHeader.AppId + "\"", StringComparison.Ordinal);

    /// <summary>
    /// Asosiy kanaldagi TgDisk'ga tegishli bo'lmagan hujjatlarni (masalan, telefondan forward qilingan fayllar) "Telegram" papkasida ko'rsatadi.
    /// Qayta yuklanmaydi — mavjud xabarga havola qilinadi. ID barqaror: qurilmalar o'rtasida va qayta skanerlashda takrorlanmaydi,
    /// o'chirilgan fayl qayta tiklanmaydi. Qaytadi: qo'shilgan fayllar soni.
    /// </summary>
    public async Task<int> ImportForeignAsync(CancellationToken ct = default)
    {
        int added = 0;
        await foreach (var m in _tg.ReadHistoryAsync(_channel, _importScanned, ct).ConfigureAwait(false))
        {
            _importScanned = Math.Max(_importScanned, m.Id);
            if (m.Document is not { } d || d.Size <= 0 || IsOwnCaption(m.Caption)) continue;
            var id = ImportId(d.Channel.Id, m.Id);
            if (_meta.ExistsIncludingDeleted(id)) continue;
            var folder = _meta.EnsureFolderWithId(ImportFolderId, Node.RootId, ImportFolderName);
            string name = SanitizeName(m.FileName) ?? $"telegram_{m.Id}";
            if (ImportByCategory)
            {
                var cat = ImportCategories.Of(name);
                folder = _meta.EnsureFolderWithId(ImportCategories.FolderId(cat), folder.Id, cat);
            }
            var chunk = new Chunk(0, 0, d.Size, d.Channel.Id, m.Id, d.DocumentId, d.AccessHash, d.FileReference, d.DcId, d.PhotoSize);
            var ver = new FileVersion(1, "", false, null, [chunk]);
            if (_meta.ImportFile(id, folder.Id, name, d.Size, m.Date, ver) is not null) { added++; _channels[d.Channel.Id] = d.Channel; }
        }
        if (added > 0) Log?.Invoke($"Kanaldan {added} ta fayl diskka qo'shildi ('{ImportFolderName}' papkasi).");
        return added;
    }

    /// <summary>
    /// Yaxlitlikni tekshiradi (faqat o'qiydi, hech narsani o'zgartirmaydi): har bir yuklangan faylning barcha bo'laklari xabarlari kanalda mavjudmi
    /// va bo'laklar hajmi yig'indisi fayl hajmiga mosmi. Yuklanayotgan/navbatdagi fayllar o'tkazib yuboriladi.
    /// </summary>
    public async Task<IntegrityReport> VerifyIntegrityAsync(CancellationToken ct = default)
    {
        var files = _meta.LiveFilesWithContent()
            .Where(n => !_staging.ContainsKey(n.Id) && !_outbox.Pending.Contains(n.Id)).ToList();
        var problems = new List<IntegrityProblem>();
        var existing = new Dictionary<long, HashSet<int>>();
        int chunkCount = 0;
        foreach (var g in files.SelectMany(n => n.Current!.Chunks).GroupBy(c => c.ChannelId))
        {
            var ch = await ResolveChannelAsync(g.Key).ConfigureAwait(false);
            var ids = g.Select(c => c.MessageId).Distinct().ToList();
            chunkCount += ids.Count;
            var set = new HashSet<int>();
            // katta ro'yxatni bo'laklab so'raymiz (har so'rovda ko'pi bilan 100 xabar)
            foreach (var part in ids.Chunk(100))
                set.UnionWith(await _policy.ExecuteAsync(() => _tg.GetExistingMessageIdsAsync(ch, part, ct), ct).ConfigureAwait(false));
            existing[g.Key] = set;
        }
        foreach (var n in files)
        {
            var chunks = n.Current!.Chunks;
            var missing = chunks.Where(c => !existing[c.ChannelId].Contains(c.MessageId)).Select(c => c.Index + 1).ToList();
            if (missing.Count > 0)
                problems.Add(new IntegrityProblem(n.Id, PathOf(n), IntegrityProblemKind.MissingChunks,
                    $"Telegram'da yo'q bo'laklar: {string.Join(", ", missing)} / {chunks.Count}"));
            else if (chunks.Sum(c => c.Length) != n.Size)
                problems.Add(new IntegrityProblem(n.Id, PathOf(n), IntegrityProblemKind.SizeMismatch,
                    $"bo'laklar yig'indisi {chunks.Sum(c => c.Length)} B, fayl hajmi {n.Size} B"));
        }
        Log?.Invoke($"Yaxlitlik tekshiruvi: {files.Count} fayl, {chunkCount} xabar, muammo: {problems.Count}.");
        return new IntegrityReport(files.Count, chunkCount, problems);
    }

    /// <summary>Butun disk bo'yicha nom qidiruvi; (tugun, "\\papka\\yo'li") juftliklari.</summary>
    public IReadOnlyList<(Node Node, string Path)> Search(string text, int limit = 500) =>
        [.. _meta.SearchByName(text, limit).Select(WithLiveSize).Select(n => (n, PathOf(n)))];

    private string PathOf(Node n)
    {
        var parts = new List<string> { n.Name };
        var cur = n;
        for (int i = 0; i < 64 && _meta.Get(cur.ParentId) is { } p && p.Id != Node.RootId; i++) { parts.Add(p.Name); cur = p; }
        parts.Reverse();
        return "\\" + string.Join("\\", parts);
    }

    /// <summary>
    /// Telegram'da (qo'lda) o'chirib yuborilgan fayllarni diskdan ham olib tashlaydi: fayl bo'laklaridan birortasining xabari kanalda
    /// qolmagan bo'lsa, fayl o'chirilgan deb belgilanadi (qolgan bo'laklari ham tozalanadi). Xato bo'lsa hech narsa o'chirilmaydi.
    /// Qaytadi: diskdan olib tashlangan fayllar soni.
    /// </summary>
    public async Task<int> RemoveVanishedAsync(CancellationToken ct = default)
    {
        var files = _meta.LiveFilesWithContent()
            .Where(n => !_staging.ContainsKey(n.Id) && !_outbox.Pending.Contains(n.Id)).ToList(); // yuklanayotganlarga tegmaymiz
        if (files.Count == 0) return 0;

        var existing = new Dictionary<long, HashSet<int>>();
        foreach (var g in files.SelectMany(n => n.Current!.Chunks).GroupBy(c => c.ChannelId))
        {
            var ch = await ResolveChannelAsync(g.Key).ConfigureAwait(false);
            var ids = g.Select(c => c.MessageId).Distinct().ToList();
            existing[g.Key] = [.. await _tg.GetExistingMessageIdsAsync(ch, ids, ct).ConfigureAwait(false)];
        }

        var gone = files.Where(n => n.Current!.Chunks.Any(c => !existing[c.ChannelId].Contains(c.MessageId))).ToList();
        // himoya: hamma narsa "yo'q" ko'rinsa — bu kanal/ruxsat muammosi bo'lishi mumkin, hech narsani o'chirmaymiz
        if (gone.Count == files.Count && files.Count >= 5) { Log?.Invoke("Telegram'da barcha fayl xabarlari yo'q ko'rindi — ehtimol kanal/ruxsat muammosi, diskdan o'chirilmadi."); return 0; }

        int removed = 0;
        foreach (var n in gone)
        {
            var cur = _meta.Get(n.Id);
            if (cur is null || cur.Current?.Version != n.Current!.Version || _staging.ContainsKey(n.Id) || _outbox.Pending.Contains(n.Id)) continue; // oraliqda o'zgargan
            _meta.Delete(n.Id); // Current saqlanadi: PurgeDeletedAsync qolgan bo'laklarni kanaldan o'chiradi
            removed++;
        }
        if (removed > 0) Log?.Invoke($"Telegram'dan o'chirilgan {removed} ta fayl diskdan ham olib tashlandi.");
        return removed;
    }

    private static string? SanitizeName(string? n)
    {
        if (string.IsNullOrWhiteSpace(n)) return null;
        foreach (var c in Path.GetInvalidFileNameChars()) n = n.Replace(c, '_');
        return n.Trim().TrimEnd('.');
    }

    /// <summary>Sinxronlanmaydigan fayllar (vaqtinchalik fayllar). null — hammasi sinxronlanadi.</summary>
    public ExcludeMatcher? Exclude { get; set; }
    public bool IsExcluded(string fileName) => Exclude?.IsExcluded(fileName) == true;

    public DriveEngine(MetadataStore meta, ITelegramGateway tg, ChannelRef channel, BlockCache cache,
        string stagingDir, string outboxPath, EngineOptions? options = null, FloodPolicy? policy = null)
    {
        _meta = meta; _tg = tg; _channel = channel; _cache = cache; _stagingDir = stagingDir;
        _opt = options ?? new EngineOptions();
        _policy = policy ?? new FloodPolicy();
        if (_opt.ChunkSize <= 0 || _opt.ChunkSize % Block != 0) throw new ArgumentException("ChunkSize 1 MiB ga karrali bo'lishi shart.");
        Directory.CreateDirectory(stagingDir);
        _outbox = new Outbox(outboxPath);
        _partial = new PartialUploadStore(outboxPath + ".partial");
        _channels[channel.Id] = channel;
        ReconcileLocalOnlySizes();
    }

    private readonly PartialUploadStore _partial;

    /// <summary>
    /// Telegram'da hali nusxasi yo'q (yangi, navbatdagi yoki navbatdan olib tashlangan) fayllarning mahalliy nusxasi bor, lekin metadata'da hajmi 0 bo'lishi
    /// mumkin (dastur qayta ishga tushgandan keyin fayl bo'sh ko'rinardi). Mahalliy fayl uzunligi metadata'ga yoziladi.
    /// </summary>
    private void ReconcileLocalOnlySizes()
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(_stagingDir, "*.tmp"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(f), "N", out var id)) continue;
                if (_meta.Get(id) is not { Kind: NodeKind.File, Current: null } n) continue;
                long len = new FileInfo(f).Length;
                if (len > 0 && n.Size != len) _meta.SetLocalSize(id, len);
            }
        }
        catch (IOException) { }
    }

    // ---------------- daraxt amallari ----------------

    public Node? Stat(string path)
    {
        var n = _meta.Resolve(path);
        return n is null ? null : WithLiveSize(n);
    }

    public IReadOnlyList<Node> List(string path)
    {
        var n = _meta.Resolve(path) ?? throw new DirectoryNotFoundException(path);
        if (n.Kind != NodeKind.Folder) throw new IOException("Papka emas.");
        return _meta.Children(n.Id).Select(WithLiveSize).ToList();
    }

    private Node WithLiveSize(Node n)
    {
        if (n.Kind != NodeKind.File || !_staging.TryGetValue(n.Id, out var s) || s.Closed) return n;
        try { return n with { Size = s.Fs.Length }; }
        catch (ObjectDisposedException) { return _meta.Get(n.Id) ?? n; }
    }

    /// <summary>ID bo'yicha tugun (yozilayotgan faylning joriy hajmi bilan).</summary>
    public Node? Get(Guid id) => _meta.Get(id) is { } n ? WithLiveSize(n) : null;

    public Node CreateFolder(string path)
    {
        var (parent, name) = SplitParent(path);
        return _meta.Create(parent.Id, name, NodeKind.Folder);
    }

    public Node CreateFile(string path)
    {
        var (parent, name) = SplitParent(path);
        var n = _meta.Create(parent.Id, name, NodeKind.File);
        OpenStagingFile(n.Id, create: true);
        return n;
    }

    /// <summary>rename/move: faqat indeks o'zgaradi, qayta yuklash yo'q.</summary>
    public Node Rename(string from, string to)
    {
        var n = _meta.Resolve(from) ?? throw new FileNotFoundException(from);
        var (parent, name) = SplitParent(to);
        var renamed = _meta.Rename(n.Id, parent.Id, name);
        if (SyncChannelFolders && n.Kind == NodeKind.Folder && n.ChannelId is { } chId && n.ChannelTitle is not null && parent.Id == Node.RootId && name != n.Name)
            _background.Add(RenameChannelBackgroundAsync(n.Id, chId, $"{TitlePrefix}{name}"));
        // Office kabi dasturlar avval vaqtinchalik nom bilan yozib, keyin haqiqiy nomga o'zgartiradi: endi yuklanishi kerak
        bool localOnly = _staging.TryGetValue(n.Id, out var st) ? st.Dirty : n.Current is null && File.Exists(StagingPath(n.Id)); // qayta ishga tushgandan keyin ham
        if (IsExcluded(n.Name) && !IsExcluded(name) && localOnly)
        {
            _outbox.Add(n.Id);
            _ = Task.Run(async () => { try { await Task.Delay(2000).ConfigureAwait(false); await RunOutboxAsync().ConfigureAwait(false); } catch (Exception e) { Log?.Invoke("Yuklash xatosi: " + e.Message); } });
        }
        return renamed;
    }

    public void Delete(string path)
    {
        var n = _meta.Resolve(path) ?? throw new FileNotFoundException(path);
        _outbox.Remove(n.Id);
        AbortActive(n.Id); // hozir yuklanayotgan bo'lsa darhol to'xtatiladi (aks holda joriy bo'lak tugaguncha navbat qotib turardi)
        DropStaging(n.Id);
        DiscardPartial(n.Id);
        _meta.Delete(n.Id);
        SchedulePurge();
    }

    private int _purgeRunning;

    /// <summary>O'chirilgan fayllarning Telegram xabarlarini fonda (qisqa kechikish bilan) o'chiradi. Xato bo'lsa — keyingi davriy sinxronlashda qayta uriniladi.</summary>
    private void SchedulePurge()
    {
        if (Interlocked.CompareExchange(ref _purgeRunning, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(PurgeDelaySeconds)).ConfigureAwait(false); await PurgeDeletedAsync().ConfigureAwait(false); }
            catch (Exception e) { Log?.Invoke("Telegram'dan o'chirish xatosi (keyin qayta uriniladi): " + e.Message); }
            finally { Interlocked.Exchange(ref _purgeRunning, 0); }
        });
    }

    /// <summary>O'chirishdan Telegram'dan tozalashgacha kutish (ketma-ket ko'p faylni bitta partiyaga yig'ish uchun). Testlarda 0.</summary>
    public double PurgeDelaySeconds { get; set; } = 2;

    public void SetAttributes(string path, FileAttributes attrs, DateTimeOffset? modified = null)
    {
        var n = _meta.Resolve(path) ?? throw new FileNotFoundException(path);
        _meta.SetAttributes(n.Id, attrs, modified);
    }

    private (Node Parent, string Name) SplitParent(string path)
    {
        var parts = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) throw new ArgumentException("Yo'l bo'sh.");
        var parentPath = string.Join('\\', parts[..^1]);
        var parent = _meta.Resolve(parentPath) ?? throw new DirectoryNotFoundException(parentPath);
        return (parent, parts[^1]);
    }

    // ---------------- o'qish ----------------

    /// <summary>Faylning [offset, offset+dest.Length) qismini o'qiydi; fayl oxirida kamroq qaytishi mumkin.</summary>
    public async Task<int> ReadAsync(Guid nodeId, long offset, Memory<byte> dest, CancellationToken ct = default)
    {
        var node = _meta.Get(nodeId) ?? throw new FileNotFoundException();
        if (node.Kind != NodeKind.File) throw new IOException("Fayl emas.");

        if (_staging.TryGetValue(nodeId, out var st)) // yozilayotgan/yuklanmagan fayl — staging'dan
        {
            // MUHIM: yuklash (RunOutboxAsync) Gate'ni butun yuklash davomida ushlab turadi. Shuning uchun o'qish Gate'ni KUTMAYDI —
            // aks holda yuklanayotgan faylni (masalan, .exe) ochish daqiqalarga qotib, Windows "fayl tizimi tanilmadi" xatosini beradi.
            // O'rniga pozitsion o'qish (RandomAccess): oqim pozitsiyasiga tegmaydi, yozuvchi/xeshlovchi bilan to'qnashmaydi.
            if (!st.Closed)
            {
                bool locked = st.Gate.Wait(0); // bo'sh bo'lsa: yozilgan, lekin bufferdagi baytlar ko'rinishi uchun flush
                try
                {
                    if (locked) st.Fs.Flush();
                    long len = st.Fs.Length;
                    if (offset >= len) return 0;
                    int n = (int)Math.Min(dest.Length, len - offset);
                    int got = 0;
                    while (got < n)
                    {
                        int r = RandomAccess.Read(st.Fs.SafeFileHandle, dest.Span.Slice(got, n - got), offset + got);
                        if (r <= 0) break;
                        got += r;
                    }
                    return got;
                }
                catch (ObjectDisposedException) { /* staging yuklanib yopildi — pastda yangi versiyadan o'qiladi */ }
                finally { if (locked) st.Gate.Release(); }
            }
            node = _meta.Get(nodeId) ?? throw new FileNotFoundException(); // staging yuklanib yopilgan — yangi versiya
        }

        var ver = node.Current;
        if (offset >= node.Size) return 0;
        int total = (int)Math.Min(dest.Length, node.Size - offset);
        if (ver is null) // Telegram'da nusxasi yo'q: sinxronlanmaydigan (chiqarib tashlangan) fayl — mahalliy nusxadan (dastur qayta ishga tushgandan keyin ham)
            return TryReadLocalCopy(nodeId, node.Size, offset, dest.Span[..total], out int lg) ? lg : 0;

        if (_retained.TryGetValue(nodeId, out var rv) && rv == ver.Version) // yuklab bo'lingan fayl mahalliy nusxadan o'qiladi (Telegram'ga bormaymiz)
        {
            _retainedUsed[nodeId] = Interlocked.Increment(ref _useTick);
            if (TryReadLocalCopy(nodeId, node.Size, offset, dest.Span[..total], out int got) && got == total) return got;
            _retained.TryRemove(nodeId, out _); // nusxa yaroqsiz — odatdagidek Telegram'dan
        }

        int done = 0;
        foreach (var chunk in ver.Chunks.OrderBy(c => c.Offset))
        {
            long want = offset + done;
            if (done >= total) break;
            if (want < chunk.Offset || want >= chunk.Offset + chunk.Length) continue;
            long inChunk = want - chunk.Offset;
            int len = (int)Math.Min(total - done, chunk.Length - inChunk);
            await ReadFromChunkAsync(node, ver, chunk, inChunk, dest.Slice(done, len), ct).ConfigureAwait(false);
            done += len;
        }
        TrackSequential(nodeId, ver, offset, done);
        if (_opt.EvictCacheAfterFullRead && done > 0 && offset + done >= node.Size
            && _seq.TryGetValue(nodeId, out var q) && q.Streak >= _opt.SequentialThreshold)
        {
            _seq.TryRemove(nodeId, out _);
            foreach (var c in ver.Chunks) _cache.RemoveDocument(c.DocumentId);
        }
        return done;
    }

    /// <summary>Staging fayldan (mahalliy nusxa) pozitsion o'qish. Fayl yo'q/uzunligi mos emas bo'lsa false.</summary>
    private bool TryReadLocalCopy(Guid nodeId, long expectedSize, long offset, Span<byte> dest, out int got)
    {
        got = 0;
        try
        {
            using var h = File.OpenHandle(StagingPath(nodeId), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (RandomAccess.GetLength(h) != expectedSize) return false;
            while (got < dest.Length)
            {
                int r = RandomAccess.Read(h, dest[got..], offset + got);
                if (r <= 0) break;
                got += r;
            }
            return true;
        }
        catch (IOException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    private static long StoredLength(FileVersion ver, Chunk c) => ver.Encrypted ? SegmentCipher.CipherLength(c.Length) : c.Length;
    private static long SegSize(FileVersion ver) => ver.Encrypted ? SegmentCipher.PlainSegment : Block;

    private async Task ReadFromChunkAsync(Node node, FileVersion ver, Chunk chunk, long inChunk, Memory<byte> dest, CancellationToken ct)
    {
        long stored = StoredLength(ver, chunk), seg = SegSize(ver);
        long first = inChunk / seg, last = (inChunk + dest.Length - 1) / seg;
        AesGcm? aes = null; byte[]? fileKey = null;
        if (ver.Encrypted)
        {
            var c = Crypto ?? throw new KeyUnavailableException();
            fileKey = KeyHierarchy.DeriveFileKey(c.MasterKey, node.Id.ToByteArray(), ver.Version);
            aes = new AesGcm(fileKey, SegmentCipher.TagSize);
        }
        try
        {
            for (long j = first; j <= last; j++)
            {
                long bs = j * Block;
                int bl = (int)Math.Min(Block, stored - bs);
                var data = await GetBlockAsync(chunk, stored, bs, bl, ct).ConfigureAwait(false);
                byte[] plain = data;
                if (aes is not null)
                {
                    plain = new byte[bl - SegmentCipher.TagSize];
                    long global = chunk.Offset / SegmentCipher.PlainSegment + j;
                    bool isLast = chunk.Offset + (j + 1) * seg >= node.Size;
                    SegmentCipher.DecryptSegment(aes, ver.NoncePrefix ?? throw new CryptographicException("Nonce prefiksi yo'q."),
                        global, isLast, node.Id.ToByteArray(), ver.Version, data, plain);
                }
                long segStart = j * seg;
                long from = Math.Max(inChunk, segStart);
                long to = Math.Min(inChunk + dest.Length, segStart + plain.Length);
                if (to <= from) continue;
                plain.AsMemory((int)(from - segStart), (int)(to - from)).CopyTo(dest.Slice((int)(from - inChunk), (int)(to - from)));
            }
        }
        finally { aes?.Dispose(); if (fileKey is not null) CryptographicOperations.ZeroMemory(fileKey); }
    }

    private Task<byte[]> GetBlockAsync(Chunk chunk, long stored, long blockStart, int blockLen, CancellationToken ct)
    {
        long blockNo = blockStart / Block;
        var cached = _cache.TryGet(chunk.DocumentId, blockNo);
        if (cached is not null) return Task.FromResult(cached);
        // bir xil blokni parallel so'rovlar bitta yuklashga birlashtiriladi (ct bo'yicha bekor qilinmaydi — boshqalar kutayotgan bo'lishi mumkin)
        return _inflight.GetOrAdd((chunk.DocumentId, blockNo), key => FetchAsync(key, chunk, stored, blockStart, blockLen));
    }

    private async Task<byte[]> FetchAsync((long Doc, long Block) key, Chunk chunk, long stored, long blockStart, int blockLen)
    {
        try
        {
            await Task.Yield();
            var ch = await ResolveChannelAsync(chunk.ChannelId).ConfigureAwait(false);
            var loc = new DocLocation(chunk.DocumentId, chunk.AccessHash, chunk.FileReference, chunk.DcId, stored, ch, chunk.MessageId, chunk.PhotoSize);
            var buf = new byte[blockLen];
            // Windows .exe ni ochganda sahifa o'qishlari xatoni kechirmaydi ("fayl tizimi tanilmadi"): vaqtinchalik xatolarda qayta uramiz
            for (int attempt = 1; ; attempt++)
            {
                try
                {
                    int got = await _tg.ReadBlockAsync(loc, blockStart, buf, CancellationToken.None).ConfigureAwait(false);
                    if (got != blockLen) throw new IOException($"Blok to'liq o'qilmadi ({got}/{blockLen}).");
                    break;
                }
                catch (Exception e) when (attempt < 3 && e is not OperationCanceledException and not TelegramFloodException)
                {
                    Log?.Invoke($"Blok o'qish xatosi (urinish {attempt}/3, hujjat {key.Doc}, blok {key.Block}): {e.GetType().Name}: {e.Message}");
                    await Task.Delay(attempt * 700).ConfigureAwait(false);
                }
            }
            _cache.Put(key.Doc, key.Block, buf);
            return buf;
        }
        finally { _inflight.TryRemove(key, out _); }
    }

    /// <summary>Ketma-ket o'qish aniqlansa, keyingi bloklar fon rejimida oldindan yuklanadi.</summary>
    private void TrackSequential(Guid id, FileVersion ver, long offset, int read)
    {
        if (read <= 0) return;
        var prev = _seq.GetValueOrDefault(id);
        int streak = prev.NextOffset == offset ? prev.Streak + 1 : 1;
        long next = offset + read;
        _seq[id] = (next, streak);
        if (_opt.ReadAheadBlocks <= 0 || streak < _opt.SequentialThreshold) return;

        foreach (var chunk in ver.Chunks)
        {
            if (next < chunk.Offset || next >= chunk.Offset + chunk.Length) continue;
            long inChunk = next - chunk.Offset;
            long stored = StoredLength(ver, chunk);
            long firstBlock = inChunk / SegSize(ver);
            for (long j = firstBlock; j < firstBlock + _opt.ReadAheadBlocks && j * Block < stored; j++)
            {
                long bs = j * Block; int bl = (int)Math.Min(Block, stored - bs);
                if (_cache.TryGet(chunk.DocumentId, j) is not null) continue;
                var t = GetBlockAsync(chunk, stored, bs, bl, CancellationToken.None);
                _background.Add(t.ContinueWith(_ => { }, TaskScheduler.Default)); // xatolar e'tiborsiz
            }
        }
    }

    private async Task RenameChannelBackgroundAsync(Guid folderId, long channelId, string title)
    {
        if (title.Length > 128) title = title[..128];
        try
        {
            var ch = await ResolveChannelAsync(channelId).ConfigureAwait(false);
            var renamed = await _policy.ExecuteAsync(() => _tg.RenameChannelAsync(ch, title, CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
            _channels[channelId] = renamed;
            if (_meta.Get(folderId) is not null) _meta.SetChannel(folderId, channelId, title);
            Log?.Invoke($"Papka nomi o'zgargani uchun Telegram kanali qayta nomlandi: '{title}'.");
        }
        catch (Exception e) when (e is not OperationCanceledException)
        { Log?.Invoke("Kanalni qayta nomlab bo'lmadi (keyingi safar uriniladi): " + e.Message); }
    }

    /// <summary>Papka ochilganda rasm/video/PDF/dastur fayllarining BOSHI (1 blok) fonda keshga olinadi — Explorer ikonka/eskizlari tez chiqadi.</summary>
    public bool ThumbnailPrefetch { get; set; }
    public const int PrefetchMaxFiles = 48;
    private static readonly HashSet<string> PrefetchExt = new(StringComparer.OrdinalIgnoreCase)
        { ".jpg", ".jpeg", ".png", ".gif", ".bmp", ".webp", ".heic", ".tif", ".tiff", ".mp4", ".mkv", ".avi", ".mov", ".wmv", ".webm", ".pdf", ".exe", ".msi", ".ico" };
    private readonly SemaphoreSlim _prefetchGate = new(3, 3);

    /// <summary>Papkadagi mos fayllarning birinchi blokini fonda yuklaydi (xatolar e'tiborsiz). Qaytadi: ishga tushirilgan yuklashlar soni.</summary>
    public int PrefetchFolderHeads(string folderPath)
    {
        if (!ThumbnailPrefetch) return 0;
        IReadOnlyList<Node> kids;
        try { kids = List(folderPath); } catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return 0; }
        int started = 0;
        foreach (var n in kids)
        {
            if (started >= PrefetchMaxFiles) break;
            if (n.Kind != NodeKind.File || n.Current is not { Encrypted: false, Chunks.Count: > 0 } ver || n.Size <= 0) continue;
            if (!PrefetchExt.Contains(Path.GetExtension(n.Name)) || _staging.ContainsKey(n.Id)) continue;
            var chunk = ver.Chunks[0];
            long stored = Math.Min(StoredLength(ver, chunk), Block);
            if (stored <= 0 || _cache.TryGet(chunk.DocumentId, 0) is not null) continue;
            started++;
            _background.Add(Task.Run(async () =>
            {
                await _prefetchGate.WaitAsync().ConfigureAwait(false);
                try { await GetBlockAsync(chunk, StoredLength(ver, chunk), 0, (int)stored, CancellationToken.None).ConfigureAwait(false); }
                catch (Exception) { /* e'tiborsiz */ }
                finally { _prefetchGate.Release(); }
            }));
        }
        return started;
    }

    /// <summary>Testlar va xavfsiz o'chirish uchun: fon yuklashlari tugashini kutadi.</summary>
    public async Task DrainBackgroundAsync()
    {
        while (_background.TryTake(out var t)) await t.ConfigureAwait(false);
    }

    // ---------------- yozish (write-back) ----------------

    /// <summary>Faylni yozish uchun tayyorlaydi. truncate=false bo'lsa mavjud tarkib staging'ga yuklab olinadi.</summary>
    public async Task PrepareWriteAsync(Guid nodeId, bool truncate, CancellationToken ct = default)
    {
        if (_staging.ContainsKey(nodeId)) { if (truncate) Truncate(nodeId, 0); return; }
        var node = _meta.Get(nodeId) ?? throw new FileNotFoundException();
        var st = OpenStagingFile(nodeId, create: true);
        if (!truncate && node.Current is not null && node.Size > 0)
        {
            var buf = new byte[1 << 20];
            long off = 0;
            // staging hozircha bo'sh bo'lgani uchun to'g'ridan-to'g'ri Telegram/keshdan o'qiymiz
            _staging.TryRemove(nodeId, out _);
            try
            {
                while (off < node.Size)
                {
                    int n = await ReadAsync(nodeId, off, buf, ct).ConfigureAwait(false);
                    if (n <= 0) throw new IOException("Faylni yuklab bo'lmadi.");
                    st.Fs.Write(buf, 0, n); off += n;
                }
            }
            finally { _staging[nodeId] = st; }
        }
        else if (truncate && node.Size > 0) st.Dirty = true; // 0 hajmga qisqartirish ham o'zgarish
    }

    public void Write(Guid nodeId, long offset, ReadOnlySpan<byte> data)
    {
        var st = _staging.GetValueOrDefault(nodeId) ?? throw new NotPreparedException();
        st.Gate.Wait();
        try
        {
            if (st.Closed) throw new NotPreparedException();
            st.Fs.Seek(offset, SeekOrigin.Begin);
            st.Fs.Write(data);
            st.Dirty = true;
        }
        finally { st.Gate.Release(); }
    }

    public void Truncate(Guid nodeId, long size)
    {
        var st = _staging.GetValueOrDefault(nodeId) ?? throw new NotPreparedException();
        st.Gate.Wait();
        try { if (st.Closed) throw new NotPreparedException(); st.Fs.SetLength(size); st.Dirty = true; }
        finally { st.Gate.Release(); }
    }

    private Staging OpenStagingFile(Guid id, bool create)
    {
        return _staging.GetOrAdd(id, _k =>
        {
            // yozish boshlanadi: kesh sifatida saqlangan eski nusxa endi yaroqsiz — uni bo'shatib boshlaymiz (aks holda eski baytlar dum bo'lib qoladi)
            bool wasRetained = _retained.TryRemove(id, out int _ver);
            var path = StagingPath(id);
            var mode = !create ? FileMode.Open : wasRetained ? FileMode.Create : FileMode.OpenOrCreate;
            var fs = new FileStream(path, mode, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
            return new Staging(fs);
        });
    }

    private string StagingPath(Guid id) => Path.Combine(_stagingDir, id.ToString("N") + ".tmp");

    /// <summary>Yuklab bo'lingach staging faylni O'CHIRMAYDI: u kesh sifatida dastur yopilguncha qoladi (shifrlanmagan fayllar uchun).</summary>
    private void RetainOrDropStaging(Guid id)
    {
        var cur = _meta.Get(id)?.Current;
        if (cur is null || cur.Encrypted || cur.Chunks.Count == 0) { DropStaging(id); return; } // shifrlangan faylning ochiq nusxasi diskda qolmaydi
        if (_staging.TryRemove(id, out var st)) st.Fs.Dispose();
        _retained[id] = cur.Version;
        _retainedUsed[id] = Interlocked.Increment(ref _useTick);
        TrimRetained();
    }

    /// <summary>Saqlangan nusxalar jami hajmi <see cref="EngineOptions.RetainMaxBytes"/> dan oshsa, eng uzoq ishlatilmaganlarini o'chiradi (Telegram'da fayl baribir bor).</summary>
    private void TrimRetained()
    {
        if (_opt.RetainMaxBytes == long.MaxValue) return;
        lock (_retained)
        {
            var items = new List<(Guid Id, long Size, long Used)>();
            long total = 0;
            foreach (var id in _retained.Keys)
            {
                long len;
                try { len = new FileInfo(StagingPath(id)).Length; } catch (IOException) { len = 0; }
                items.Add((id, len, _retainedUsed.GetValueOrDefault(id)));
                total += len;
            }
            foreach (var it in items.OrderBy(i => i.Used))
            {
                if (total <= _opt.RetainMaxBytes) break;
                if (_staging.ContainsKey(it.Id) || _outbox.Pending.Contains(it.Id)) continue;
                Log?.Invoke($"Mahalliy nusxa keshi chegaradan oshdi: eski nusxa o'chirildi ({it.Size / 1048576.0:F0} MiB)");
                _retained.TryRemove(it.Id, out _); _retainedUsed.TryRemove(it.Id, out _);
                try { File.Delete(StagingPath(it.Id)); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                total -= it.Size;
            }
        }
    }

    private void DropStaging(Guid id)
    {
        _retained.TryRemove(id, out _); _retainedUsed.TryRemove(id, out _);
        if (_staging.TryRemove(id, out var st)) st.Fs.Dispose();
        try { File.Delete(StagingPath(id)); } catch (IOException) { }
    }

    /// <summary>O'zgargan faylni outbox'ga qo'yadi va hammasini yuboradi.</summary>
    public async Task FlushAsync(Guid nodeId, CancellationToken ct = default)
    {
        if (_staging.TryGetValue(nodeId, out var ex) && ex.Dirty && IsExcluded(_meta.Get(nodeId)?.Name ?? ""))
        {
            // sinxronlanmaydi: faqat mahalliy; hajmini metadata'ga yozamiz (aks holda qayta ishga tushgandan keyin bo'sh ko'rinadi)
            ex.Gate.Wait(ct);
            try { ex.Fs.Flush(true); _meta.SetLocalSize(nodeId, ex.Fs.Length); } finally { ex.Gate.Release(); }
        }
        else if (_staging.TryGetValue(nodeId, out var st) && st.Dirty)
        {
            st.Gate.Wait(ct);
            try
            {
                // yuklash shu orada tugab staging yopilgan bo'lishi mumkin (poyga): u holda yozilgan ma'lumot allaqachon yuklangan
                if (!st.Closed)
                {
                    st.Fs.Flush(true);
                    if (_meta.Get(nodeId)?.Current is null) _meta.SetLocalSize(nodeId, st.Fs.Length); // hali Telegram'da yo'q: qayta ishga tushgandan keyin ham hajmi ko'rinsin
                }
            }
            catch (ObjectDisposedException) { }
            finally { st.Gate.Release(); }
            _outbox.Add(nodeId);
        }
        await RunOutboxAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Faylni diskka yozib navbatga qo'yadi, lekin yuklash tugashini KUTMAYDI (zaxiralash ko'p faylni ketma-ket qo'yadi).</summary>
    public void QueueUpload(Guid nodeId)
    {
        if (_staging.TryGetValue(nodeId, out var st) && st.Dirty)
        {
            if (IsExcluded(_meta.Get(nodeId)?.Name ?? "")) return;
            st.Gate.Wait();
            try
            {
                if (!st.Closed)
                {
                    st.Fs.Flush(true);
                    if (_meta.Get(nodeId)?.Current is null) _meta.SetLocalSize(nodeId, st.Fs.Length);
                }
            }
            catch (ObjectDisposedException) { }
            finally { st.Gate.Release(); }
            _outbox.Add(nodeId);
            KickOutbox();
        }
    }

    /// <summary>
    /// Yopilishda: o'qish keshi to'liq tozalanadi; yuklanib bo'lgan/kutilmayotgan staging fayllari o'chadi.
    /// Hali yuklanmagan (outbox'dagi) fayllar SAQLANADI — keyingi ishga tushirishda yuklanadi.
    /// </summary>
    public void ClearCaches()
    {
        _cache.Clear();
        try
        {
            foreach (var f in Directory.EnumerateFiles(_stagingDir, "*.tmp"))
            {
                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(f), "N", out var id)) continue;
                if (_outbox.Pending.Contains(id)) continue;
                // sinxronlanmaydigan (chiqarib tashlangan) fayl: mahalliy nusxa uning YAGONA nusxasi — o'chirmaymiz
                if (_meta.Get(id) is { Current: null }) continue;
                if (_staging.TryGetValue(id, out var st) && st.Dirty && !st.Closed) continue;
                _retained.TryRemove(id, out _);
                if (_staging.TryRemove(id, out var gone)) { try { gone.Fs.Dispose(); } catch (IOException) { } }
                try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        catch (IOException) { }
    }

    public int PendingUploads => _outbox.Pending.Count;
    public int ActiveUploads => _outbox.QueuePaused ? 0 : _outbox.Pending.Count(id => !_outbox.IsPaused(id));

    /// <summary>Joriy yuklash: foiz, tezlik, qolgan vaqt (yuklash bo'lmasa null).</summary>
    public UploadProgressInfo? UploadProgress => _progress.Snapshot();
    private readonly UploadProgressTracker _progress = new();

    /// <summary>
    /// Outbox'dagi fayllarni NAVBAT tartibida yuklaydi (dastur qayta ishga tushganda ham chaqiriladi). To'xtatilgan fayllar va
    /// to'xtatilgan navbat o'tkazib yuboriladi; har bir yuklash alohida bekor qilinishi mumkin (pauza / navbatdan olib tashlash).
    /// </summary>
    public async Task RunOutboxAsync(CancellationToken ct = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, _shutdown.Token);
        ct = linked.Token;
        await _outboxLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                if (_outbox.QueuePaused) break;
                if (_outbox.FirstRunnable() is not { } id) break;
                var node = _meta.Get(id);
                if (node is null || !File.Exists(StagingPath(id))) { DropStaging(id); _outbox.Remove(id); continue; }
                if (IsExcluded(node.Name)) { _outbox.Remove(id); continue; } // sinxronlanmaydigan fayl: faqat mahalliy (staging) da qoladi
                var st = OpenStagingFile(id, create: false);
                await st.Gate.WaitAsync(ct).ConfigureAwait(false);
                using var itemCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                lock (_activeGate) { _activeId = id; _activeCts = itemCts; }
                bool controlled = false;
                try
                {
                    var others = _outbox.Pending.Where(x => x != id).Select(x => _meta.Get(x)).Where(n => n is not null).ToList();
                    _progress.Begin(node.Name, st.Fs.Length, others.Count, others.Sum(n => n!.Size));
                    await UploadAsync(node, st, itemCts.Token).ConfigureAwait(false);
                    // yopish gate ichida: yuklash va yopish orasida yozuv sirg'alib o'tib yo'qolmaydi
                    st.Dirty = false; st.Closed = true;
                    _outbox.Remove(id);
                    RetainOrDropStaging(id);
                }
                // bekor qilish bilan bir vaqtda o'chirish staging faylini yopib qo'yishi mumkin: o'qish ObjectDisposed/IO xatosi bersa ham bu "boshqarilgan to'xtatish", navbat sikli o'lmasligi kerak
                catch (Exception e) when ((e is OperationCanceledException || (e is ObjectDisposedException or IOException && _meta.Get(id) is null)) && itemCts.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    controlled = true; // foydalanuvchi to'xtatdi/bekor qildi (UploadAsync yarim yuklangan bo'laklarni o'zi tozalagan)
                    Log?.Invoke($"Yuklash to'xtatildi: {node.Name}");
                }
                finally
                {
                    lock (_activeGate) { _activeId = Guid.Empty; _activeCts = null; }
                    st.Gate.Release(); _progress.End();
                }
                bool cancelWanted = _cancelRequested.TryRemove(id, out _);
                if (controlled && cancelWanted) FinishCancel(id);
            }
        }
        finally { _outboxLock.Release(); }
    }

    // ---------- yuklash navbatini boshqarish ----------
    private readonly object _activeGate = new();
    private Guid _activeId;
    private CancellationTokenSource? _activeCts;
    private readonly ConcurrentDictionary<Guid, byte> _cancelRequested = new();

    /// <summary>Butun navbat to'xtatilganmi (yangi yuklash boshlanmaydi).</summary>
    public bool QueuePaused => _outbox.QueuePaused;

    /// <summary>Navbatdagi fayllar, yuklash tartibida.</summary>
    public IReadOnlyList<UploadQueueItem> GetUploadQueue()
    {
        Guid active; lock (_activeGate) active = _activeId;
        var snap = _progress.Snapshot();
        var list = new List<UploadQueueItem>();
        foreach (var id in _outbox.Pending)
        {
            var node = _meta.Get(id);
            if (node is null) continue;
            long size = node.Size;
            try { var fi = new FileInfo(StagingPath(id)); if (fi.Exists) size = fi.Length; } catch (IOException) { }
            bool isActive = id == active;
            var state = _outbox.IsPaused(id) ? UploadItemState.Paused : isActive ? UploadItemState.Uploading : UploadItemState.Waiting;
            list.Add(new UploadQueueItem(id, node.Name, size, state, isActive && snap is not null ? snap.Fraction : PartialFraction(id, size)));
        }
        return list;
    }

    /// <summary>To'xtatilgan/kutayotgan faylning allaqachon Telegram'ga yuborilgan ulushi (0..1).</summary>
    private double PartialFraction(Guid id, long size)
    {
        if (size <= 0 || _partial.Load(id) is not { } r) return 0;
        return Math.Clamp((double)r.Chunks.Sum(c => c.Length) / size, 0, 1);
    }

    /// <summary>Barcha yuklashlarni to'xtatadi. Hozir yuklanayotgan fayl to'xtatiladi; tayyor bo'laklar saqlanadi va davom ettirilganda faqat qolgani yuklanadi.</summary>
    public void PauseQueue() { _outbox.QueuePaused = true; AbortActive(null); }

    public void ResumeQueue() { _outbox.QueuePaused = false; KickOutbox(); }

    /// <summary>Bitta faylni to'xtatadi (yuklanayotgan bo'lsa — tayyor bo'laklar saqlanib, davom ettirilganda qolgani yuklanadi).</summary>
    public void PauseUpload(Guid id) { if (_outbox.SetPaused(id, true)) AbortActive(id); }

    public void ResumeUpload(Guid id) { if (_outbox.SetPaused(id, false)) KickOutbox(); }

    /// <summary>Faylni navbatdan olib tashlaydi. Yangi (hali yuklanmagan) fayl mahalliy holda qoladi; o'zgartirilgan fayl avvalgi yuklangan versiyaga qaytadi.</summary>
    public void CancelUpload(Guid id)
    {
        if (!_outbox.Pending.Contains(id)) return;
        _outbox.Remove(id);
        // "faol" belgisini o'qish va bekor-qilish bayrog'ini qo'yish BIR qulf ichida: aks holda yuklash sikli shu oraliqda tugab,
        // bayroqni ko'rmay qolishi va yarim bo'laklar kanalda yetim qolishi mumkin edi (poyga)
        bool active;
        lock (_activeGate) { active = _activeId == id; if (active) _cancelRequested[id] = 0; }
        if (active) AbortActive(id); // tozalash yuklash sikli tomonidan (Gate bo'shagach)
        else FinishCancel(id);
    }

    /// <summary>Fayl hozir (yoki keyingi navbat tartibida) yuklanmasdan oldin turishi uchun navbat boshiga olib o'tadi.</summary>
    public void MoveUploadToFront(Guid id) => _outbox.MoveToFront(id);

    /// <summary>Navbatda <paramref name="delta"/> o'ringa siljitadi (manfiy — oldinga).</summary>
    public void MoveUpload(Guid id, int delta) => _outbox.Move(id, delta);

    private void AbortActive(Guid? only)
    {
        lock (_activeGate)
        {
            if (_activeCts is null || (only is { } o && _activeId != o)) return;
            try { _activeCts.Cancel(); } catch (ObjectDisposedException) { }
        }
    }

    private void FinishCancel(Guid id)
    {
        var node = _meta.Get(id);
        if (node is null) return;
        DiscardPartial(id);
        if (!_staging.TryGetValue(id, out var st))
        {
            // dastur qayta ishga tushgan: fayl ochiq emas, faqat diskdagi staging nusxasi bor
            if (node.Current is null)
            {
                try { var fi = new FileInfo(StagingPath(id)); if (fi.Exists) _meta.SetLocalSize(id, fi.Length); } catch (IOException) { }
            }
            else DropStaging(id);
            return;
        }
        if (!st.Gate.Wait(0)) return; // fayl hozir yozilmoqda: o'zgarishlar saqlanadi, keyingi yopilishda qayta navbatga tushadi
        try
        {
            if (node.Current is null)
            {
                // hali Telegram'da yo'q: mahalliy nusxa yagona — saqlaymiz va hajmini yozamiz (qayta ishga tushgandan keyin ham ko'rinsin)
                st.Fs.Flush(true); _meta.SetLocalSize(id, st.Fs.Length);
            }
            else { st.Closed = true; DropStaging(id); } // yuklangan oxirgi versiyaga qaytish
        }
        finally { st.Gate.Release(); }
    }

    /// <summary>Navbatni fonda boshlaydi (diskni ulashni kutdirmaydi).</summary>
    public void StartOutboxInBackground() => KickOutbox();

    private void KickOutbox() =>
        _ = Task.Run(async () =>
        {
            try { await RunOutboxAsync().ConfigureAwait(false); }
            catch (OperationCanceledException) { }
            catch (Exception e) { Log?.Invoke("Yuklash xatosi: " + e.Message); }
        });

    private async Task UploadAsync(Node node, Staging st, CancellationToken ct)
    {
        st.Fs.Flush(true);
        long size = st.Fs.Length;
        var old = node.Current;
        if (size == 0)
        {
            var evicted0 = _meta.ReplaceContent(node.Id, new FileVersion(Math.Max(old?.Version ?? 0, _meta.GetAny(node.Id)?.History?.Select(v => v.Version).DefaultIfEmpty(0).Max() ?? 0) + 1,
                Convert.ToHexString(SHA256.HashData([])).ToLowerInvariant(), false, null, [], null, DateTimeOffset.UtcNow), 0, _opt.KeepVersions);
            foreach (var v in evicted0) await DeleteVersionMessagesAsync(v, ct).ConfigureAwait(false);
            return;
        }

        string path = StagingPath(node.Id);
        st.Fs.Seek(0, SeekOrigin.Begin);
        string sha;
        using (var hasher = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var hbuf = new byte[1 << 20]; long hashed = 0; int hr;
            while ((hr = await st.Fs.ReadAsync(hbuf, ct).ConfigureAwait(false)) > 0)
            { hasher.AppendData(hbuf, 0, hr); hashed += hr; _progress.ReportHashed(hashed); }
            sha = Convert.ToHexString(hasher.GetHashAndReset()).ToLowerInvariant();
        }
        _progress.StartUploading();

        int version = Math.Max(old?.Version ?? 0, _meta.GetAny(node.Id)?.History?.Select(v => v.Version).DefaultIfEmpty(0).Max() ?? 0) + 1;
        var totalSw = System.Diagnostics.Stopwatch.StartNew();
        var crypto = Crypto;
        bool enc = crypto is { EncryptNew: true };
        byte[]? prefix = null, fileKey = null;
        long plainChunk = _opt.ChunkSize;
        string? keyCheck = null;
        if (enc)
        {
            prefix = RandomNumberGenerator.GetBytes(SegmentCipher.PrefixSize);
            fileKey = KeyHierarchy.DeriveFileKey(crypto!.MasterKey, node.Id.ToByteArray(), version);
            keyCheck = Convert.ToHexString(SHA256.HashData(fileKey))[..16];
            plainChunk = _opt.ChunkSize / Block * SegmentCipher.PlainSegment;
        }
        var target = await ChannelForUploadAsync(node, ct).ConfigureAwait(false);
        // davom ettirish: shifrlanmagan katta fayllar uchun avval yuklangan bo'laklar qayta yuklanmaydi. Bo'lak hajmi sozlamasi o'zgargan bo'lsa ham:
        // yarim yuklangan fayl o'zi boshlangan hajm bilan tugatiladi (yozuvdan yoki kanal caption'laridan aniqlanadi)
        long chunkSize = enc ? plainChunk : _opt.ChunkSize;
        Dictionary<int, Chunk> done = [];
        if (size > chunkSize)
        {
            byte[]? resumedPrefix;
            (chunkSize, done, resumedPrefix) = await ResolveResumeAsync(node, version, sha, size, target, enc, chunkSize, prefix, keyCheck, ct).ConfigureAwait(false);
            if (enc && done.Count > 0 && resumedPrefix is not null) prefix = resumedPrefix; // tayyor bo'laklar shu nonce bilan shifrlangan
        }
        var plan = enc ? ChunkPlanner.PlanRaw(size, chunkSize) : ChunkPlanner.Plan(size, chunkSize);
        bool resumable = plan.Count >= 2;
        if (!resumable) { _partial.Delete(node.Id); done = []; }
        var chunks = new List<Chunk>();
        long uploadedBefore = 0;
        long skippedBytes = 0;
        PartialUpload Record() => new(node.Id, version, sha, size, chunkSize, target.Id, [.. chunks], enc ? prefix : null, keyCheck);
        try
        {
            foreach (var span in plan)
            {
                if (done.TryGetValue(span.Index, out var have))
                {
                    chunks.Add(have); uploadedBefore += span.Length; skippedBytes += span.Length; _progress.ReportUploaded(uploadedBefore);
                    Log?.Invoke($"Yuklash: bo'lak {span.Index + 1}/{plan.Count} oldin yuklangan — davom etilmoqda");
                    continue;
                }
                // shifrlangan: Telegram'da na nom, na SHA — faqat tasodifiy ".bin" va strukturaviy ma'lumot
                var header = new CaptionHeader(1, CaptionHeader.AppId, node.Id.ToString("N"), version, span.Index + 1, plan.Count,
                    span.Offset, span.Length, size, enc ? "" : sha, enc ? 1 : 0, enc ? null : node.Name);
                string fileName = enc ? $"{Guid.NewGuid():N}.bin"
                    : plan.Count == 1 ? node.Name : $"{node.Name}.part{span.Index + 1:000}";
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var up = await _policy.ExecuteAsync(async () =>
                {
                    Stream sub = new SubStream(path, span.Offset, span.Length);
                    long uploadLen = span.Length, baseDone = uploadedBefore;
                    if (enc)
                    {
                        sub = new EncryptingReadStream(sub, span.Length, fileKey!, prefix!, node.Id.ToByteArray(), version,
                            span.Offset / SegmentCipher.PlainSegment, span.Index == plan.Count - 1);
                        uploadLen = SegmentCipher.CipherLength(span.Length);
                    }
                    await using (sub.ConfigureAwait(false))
                        return await _tg.UploadStreamAsync(target, sub, uploadLen, fileName, header.ToCaption(),
                            new Progress<long>(t => _progress.ReportUploaded(baseDone + (uploadLen <= 0 ? 0 : (long)((double)Math.Min(t, uploadLen) / uploadLen * span.Length)))), ct).ConfigureAwait(false);
                }, ct).ConfigureAwait(false);
                var l = up.Location;
                Log?.Invoke($"Yuklash: bo'lak {span.Index + 1}/{plan.Count}, {span.Length / 1048576.0:F0} MiB, {sw.Elapsed.TotalSeconds:F1} s, {span.Length / 1048576.0 / Math.Max(sw.Elapsed.TotalSeconds, 0.001):F2} MiB/s");
                uploadedBefore += span.Length; _progress.ReportUploaded(uploadedBefore);
                chunks.Add(new Chunk(span.Index, span.Offset, span.Length, up.Channel.Id, up.MessageId, l.DocumentId, l.AccessHash, l.FileReference, l.DcId));
                _channels[up.Channel.Id] = up.Channel;
                if (resumable) _partial.Save(Record()); // har bir tayyor bo'lak darhol yoziladi: uzilsa shu yerdan davom etadi
            }
        }
        catch
        {
            // tayyor bo'laklar SAQLANADI (yozuv _partial'da; shifrlangan bo'lsa nonce prefiksi bilan) — keyingi urinish faqat yetishmaganini yuklaydi.
            // faqat bitta bo'lakli (davom ettirib bo'lmaydigan) fayl yarim yuklangan bo'lsa tozalanadi
            if (!resumable) await TryDeleteAsync(target, chunks.Where(c => !done.ContainsKey(c.Index)).Select(c => c.MessageId).ToList()).ConfigureAwait(false);
            else if (_meta.Get(node.Id) is null)
            {
                // yuklash paytida fayl o'chirilgan: tayyor bo'laklar yetim qolmasin va davom ettirish yozuvi qayta paydo bo'lmasin
                await TryDeleteAsync(target, chunks.Where(c => !done.ContainsKey(c.Index)).Select(c => c.MessageId).ToList()).ConfigureAwait(false);
                _partial.Delete(node.Id);
            }
            throw;
        }
        finally { if (fileKey is not null) CryptographicOperations.ZeroMemory(fileKey); }
        Log?.Invoke($"Yuklash tugadi: {node.Name}, {size / 1048576.0:F0} MiB (shu safar yuborildi: {(size - skippedBytes) / 1048576.0:F0} MiB), {totalSw.Elapsed.TotalSeconds:F1} s, o'rtacha {(size - skippedBytes) / 1048576.0 / Math.Max(totalSw.Elapsed.TotalSeconds, 0.001):F2} MiB/s");
        IReadOnlyList<FileVersion> evicted;
        try { evicted = _meta.ReplaceContent(node.Id, new FileVersion(version, enc ? "" : sha, enc, null, chunks, prefix, DateTimeOffset.UtcNow), size, _opt.KeepVersions); }
        catch (FileNotFoundException)
        {
            // yuklash paytida fayl o'chirilgan (shu qurilmada yoki boshqa qurilma tombstone'i bilan) — yuklangan bo'laklar yetim qolmasin
            Log?.Invoke("Yuklash tugadi, lekin fayl o'chirilgan: yuklangan bo'laklar Telegram'dan olib tashlanmoqda.");
            await TryDeleteAsync(target, chunks.Select(c => c.MessageId).ToList()).ConfigureAwait(false);
            _partial.Delete(node.Id);
            return;
        }
        _partial.Delete(node.Id);
        foreach (var v in evicted) await DeleteVersionMessagesAsync(v, ct).ConfigureAwait(false); // tarixga sig'maganlar (KeepVersions=0 bo'lsa — oldingi joriy ham)
    }

    /// <summary>Kanal ID'si bo'yicha ChannelRef: xotira → papka nomi bo'yicha Telegram'dan qayta ochish (boshqa qurilma/qayta ishga tushirish).</summary>
    private async Task<ChannelRef> ResolveChannelAsync(long channelId)
    {
        if (_channels.TryGetValue(channelId, out var known)) return known;
        var folder = _meta.FindByChannel(channelId) ?? throw new InvalidOperationException("Noma'lum kanal.");
        var ch = await _policy.ExecuteAsync(() => _tg.EnsureChannelAsync(folder.ChannelTitle!, CancellationToken.None), CancellationToken.None).ConfigureAwait(false);
        _channels[ch.Id] = ch;
        return ch;
    }

    /// <summary>Fayl qaysi kanalga yuklanishini aniqlaydi (kerak bo'lsa papka uchun kanal yaratadi).</summary>
    private async Task<ChannelRef> ChannelForUploadAsync(Node file, CancellationToken ct)
    {
        if (_meta.NearestChannelFolder(file.Id) is { } bound) return await ResolveChannelAsync(bound.ChannelId!.Value).ConfigureAwait(false);
        if (!FolderChannels) return _channel;
        var top = _meta.TopLevelAncestor(file.Id);
        if (top is null || top.Kind != NodeKind.Folder) return _channel; // ildizdagi fayl — asosiy kanal
        string title = $"{ChannelTitlePrefix} · {top.Name}";
        var ch = await _policy.ExecuteAsync(() => _tg.EnsureChannelAsync(title, ct), ct).ConfigureAwait(false);
        _channels[ch.Id] = ch;
        _meta.SetChannel(top.Id, ch.Id, title);
        return ch;
    }

    /// <summary>
    /// Shu fayl uchun avval Telegram'ga yuklangan (lekin fayl hali tugallanmagan) bo'laklarni topadi: avval mahalliy yozuv, bo'lmasa kanal tarixidagi
    /// caption'lar bo'yicha. Bo'lak hajmi shu bo'laklardan olinadi (joriy sozlama bilan mos bo'lishi shart emas). Fayl o'zgargan bo'lsa
    /// (versiya/SHA/hajm/kanal) eski bo'laklar kanaldan o'chiriladi. Qaytaradi: davom ettirish uchun bo'lak hajmi va tayyor bo'laklar.
    /// </summary>
    private async Task<(long ChunkSize, Dictionary<int, Chunk> Done, byte[]? Prefix)> ResolveResumeAsync(Node node, int version, string sha, long size,
        ChannelRef target, bool enc, long defaultChunk, byte[]? newPrefix, string? keyCheck, CancellationToken ct)
    {
        var result = new Dictionary<int, Chunk>();
        long chunkSize = defaultChunk;
        var rec = _partial.Load(node.Id);
        // shifrlangan yozuv faqat nonce prefiksi bor va kalit barmoq izi mos bo'lsa yaroqli; ochiq yozuv — prefiks yo'q bo'lsa
        bool kindOk = rec is null || (enc ? rec.NoncePrefix is { Length: SegmentCipher.PrefixSize } && rec.KeyCheck == keyCheck && rec.ChunkSize % SegmentCipher.PlainSegment == 0 : rec.NoncePrefix is null);
        if (rec is not null && !(kindOk && rec.Version == version && rec.Sha256 == sha && rec.Size == size && rec.ChannelId == target.Id && rec.ChunkSize > 0))
        {
            Log?.Invoke("Yuklash: fayl o'zgargan — oldingi yarim bo'laklar o'chirilmoqda.");
            await DiscardRecordAsync(rec).ConfigureAwait(false);
            rec = null;
        }
        List<Chunk> candidates;
        if (rec is not null) { candidates = rec.Chunks; chunkSize = rec.ChunkSize; }
        else if (enc) candidates = []; // shifrlangan: kanal caption'lari nonce haqida ma'lumot bermaydi, faqat mahalliy yozuv bilan davom ettiriladi
        else
        {
            long inferred;
            (candidates, inferred) = await DiscoverOrphansAsync(node, version, sha, size, target, ct).ConfigureAwait(false);
            if (candidates.Count > 0)
            {
                chunkSize = inferred;
                Log?.Invoke($"Yuklash: kanaldan {candidates.Count} ta oldin yuklangan bo'lak topildi (bo'lak hajmi {inferred / 1048576} MiB).");
            }
        }
        var plan = enc ? ChunkPlanner.PlanRaw(size, chunkSize) : ChunkPlanner.Plan(size, chunkSize);
        if (candidates.Count > 0)
        {
            var alive = await _policy.ExecuteAsync(() => _tg.GetExistingMessageIdsAsync(target, [.. candidates.Select(c => c.MessageId)], ct), ct).ConfigureAwait(false);
            foreach (var c in candidates)
            {
                if (c.Index < 0 || c.Index >= plan.Count) continue;
                var sp = plan[c.Index];
                if (alive.Contains(c.MessageId) && c.Offset == sp.Offset && c.Length == sp.Length) result[c.Index] = c;
            }
        }
        if (result.Count == 0) chunkSize = defaultChunk; // tayyor bo'lak yo'q: joriy sozlama bilan boshlanadi
        // bo'sh yozuv saqlanmaydi: topilmagan bo'lsa keyingi urinishda kanal yana qidiriladi
        var prefix = result.Count > 0 && enc ? rec!.NoncePrefix : newPrefix;
        if (result.Count > 0) _partial.Save(new PartialUpload(node.Id, version, sha, size, chunkSize, target.Id, [.. result.Values.OrderBy(c => c.Index)], enc ? prefix : null, enc ? keyCheck : null));
        return (chunkSize, result, prefix);
    }

    /// <summary>Mahalliy yozuv yo'q (masalan, dastur o'chirib qayta o'rnatilgan): shu fayl bo'laklarini kanal tarixidan caption bo'yicha izlaydi va bo'lak hajmini aniqlaydi.</summary>
    private async Task<(List<Chunk> Chunks, long ChunkSize)> DiscoverOrphansAsync(Node node, int version, string sha, long size, ChannelRef target,
        CancellationToken ct)
    {
        // yetim bo'laklar indeksdagi xabarlardan eski bo'lishi mumkin (keyin boshqa fayl yuklangan): tarix BOSHIDAN ko'riladi
        var all = new List<(CaptionHeader H, ChannelMessage M)>();
        var fid = node.Id.ToString("N");
        try
        {
            await foreach (var m in _tg.ReadHistoryAsync(target, 0, ct).ConfigureAwait(false))
            {
                var h = CaptionHeader.TryParse(m.Caption);
                if (h is null || m.Document is null || h.Fid != fid || h.Ver != version || h.Sha256 != sha || h.Size != size || h.Enc != 0 || h.Parts < 2) continue;
                all.Add((h, m));
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Log?.Invoke("Yuklash: kanal tarixini o'qib bo'lmadi, bo'laklar boshidan yuklanadi: " + e.Message);
            return ([], _opt.ChunkSize);
        }
        // bo'lak hajmi: 1-bo'lak uzunligi yoki Off/(Part-1); faqat shu hajm bilan tuzilgan reja caption'dagi Parts ga mos bo'lsa qabul qilinadi
        foreach (var grp in all.GroupBy(x => x.H.Part == 1 ? x.H.Len : x.H.Off / (x.H.Part - 1)).OrderByDescending(g => g.Count()))
        {
            long cs = grp.Key;
            if (cs <= 0 || cs % Block != 0) continue;
            var plan = ChunkPlanner.Plan(size, cs);
            var found = new Dictionary<int, (Chunk Chunk, int Id)>();
            var dupes = new List<int>();
            foreach (var (h, m) in grp)
            {
                int idx = h.Part - 1;
                if (h.Parts != plan.Count || idx < 0 || idx >= plan.Count || h.Off != plan[idx].Offset || h.Len != plan[idx].Length) continue;
                var l = m.Document!;
                var ch = new Chunk(idx, h.Off, h.Len, target.Id, m.Id, l.DocumentId, l.AccessHash, l.FileReference, l.DcId);
                if (found.TryGetValue(idx, out var prev)) dupes.Add(prev.Id);
                found[idx] = (ch, m.Id); // eng yangisi saqlanadi
            }
            if (found.Count == 0) continue;
            if (dupes.Count > 0) await TryDeleteAsync(target, dupes).ConfigureAwait(false);
            return ([.. found.Values.Select(v => v.Chunk).OrderBy(c => c.Index)], cs);
        }
        return ([], _opt.ChunkSize);
    }

    private async Task DiscardRecordAsync(PartialUpload rec)
    {
        _partial.Delete(rec.NodeId);
        if (rec.Chunks.Count == 0) return;
        try
        {
            var ch = await ResolveChannelAsync(rec.ChannelId).ConfigureAwait(false);
            await TryDeleteAsync(ch, [.. rec.Chunks.Select(c => c.MessageId)]).ConfigureAwait(false);
        }
        catch (Exception) { /* keyingi safar kanal tarixidan topiladi */ }
    }

    /// <summary>Yarim yuklangan fayl bo'laklarini Telegram'dan va mahalliy yozuvdan olib tashlaydi (fayl o'chirilganda yoki navbatdan olib tashlanganda).</summary>
    private void DiscardPartial(Guid id)
    {
        var rec = _partial.Load(id);
        if (rec is null) return;
        _ = Task.Run(() => DiscardRecordAsync(rec));
    }

    private async Task TryDeleteAsync(ChannelRef ch, IReadOnlyList<int> ids)
    {
        if (ids.Count == 0) return;
        try { await _tg.DeleteMessagesAsync(ch, ids, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { /* keyingi purge'da */ }
    }

    private async Task DeleteVersionMessagesAsync(FileVersion? v, CancellationToken ct)
    {
        if (v is null || v.Chunks.Count == 0) return;
        foreach (var g in v.Chunks.GroupBy(c => c.ChannelId))
        {
            var ch = await ResolveChannelAsync(g.Key).ConfigureAwait(false);
            await _policy.ExecuteAsync(() => _tg.DeleteMessagesAsync(ch, g.Select(c => c.MessageId).ToList(), ct), ct).ConfigureAwait(false);
        }
        
    }


    /// <summary>O'chirilgan fayllarning Telegram xabarlarini o'chiradi ("savat" bo'shatish).</summary>
    public async Task PurgeDeletedAsync(CancellationToken ct = default)
    {
        var now = DateTimeOffset.UtcNow;
        foreach (var n in _meta.DeletedWithContent())
        {
            // savat: RetentionDays o'tmaguncha xabarlar saqlanadi (eski yozuvlarda DeletedAt yo'q — darhol)
            if (_opt.RetentionDays > 0 && n.DeletedAt is { } at && now < at.AddDays(_opt.RetentionDays)) continue;
            await PurgeNodeAsync(n, ct).ConfigureAwait(false);
        }
    }

    private async Task PurgeNodeAsync(Node n, CancellationToken ct)
    {
        await DeleteVersionMessagesAsync(n.Current, ct).ConfigureAwait(false);
        foreach (var v in n.History ?? []) await DeleteVersionMessagesAsync(v, ct).ConfigureAwait(false);
        _meta.ClearContent(n.Id);
    }

    /// <summary>
    /// Shifrlash o'chirilayotganda: kalit yo'qolgach o'qib bo'lmaydigan shifrlangan eski versiyalar va savatdagi shifrlangan fayllar
    /// Telegram'dan o'chiriladi. Qaytaradi: tozalangan elementlar soni.
    /// </summary>
    public async Task<int> PurgeEncryptedLeftoversAsync(CancellationToken ct = default)
    {
        int c = 0;
        foreach (var n in _meta.WithEncryptedLeftovers())
        {
            if (n.Deleted && n.Current is { Encrypted: true }) { await PurgeNodeAsync(n, ct).ConfigureAwait(false); c++; continue; }
            foreach (var v in (n.History ?? []).Where(v => v.Encrypted).ToList()) { await DeleteVersionMessagesAsync(v, ct).ConfigureAwait(false); c++; }
            _meta.DropHistory(n.Id, v => v.Encrypted);
        }
        return c;
    }

    // ---------------- savat va versiyalar ----------------

    /// <summary>Savatdagi fayllar (eng yangi o'chirilgani birinchi).</summary>
    public IReadOnlyList<TrashItem> GetTrash()
    {
        return [.. _meta.Trash().Select(n => new TrashItem(n.Id, n.Name, n.Size, n.DeletedAt,
            n.DeletedAt is { } d && _opt.RetentionDays > 0 ? d.AddDays(_opt.RetentionDays) : null, n.History?.Count ?? 0))];
    }

    /// <summary>Savatdan tiklaydi; tiklangan fayl yo'lini qaytaradi.</summary>
    public string RestoreFromTrash(Guid id)
    {
        var n = _meta.Undelete(id);
        return PathOf(n);
    }

    /// <summary>Savatdagi faylni darhol va butunlay o'chiradi (Telegram xabarlari ham).</summary>
    public async Task DeleteForeverAsync(Guid id, CancellationToken ct = default)
    {
        var n = _meta.GetAny(id);
        if (n is not { Deleted: true }) return;
        await PurgeNodeAsync(n, ct).ConfigureAwait(false);
    }

    public async Task<int> EmptyTrashAsync(CancellationToken ct = default)
    {
        int c = 0;
        foreach (var n in _meta.Trash().ToList()) { await DeleteForeverAsync(n.Id, ct).ConfigureAwait(false); c++; }
        return c;
    }

    /// <summary>Faylning saqlangan oldingi versiyalari (yangisi birinchi).</summary>
    public IReadOnlyList<VersionItem> GetVersions(Guid id)
    {
        var n = _meta.Get(id);
        if (n?.History is not { Count: > 0 } h) return [];
        return [.. h.Select(v => new VersionItem(v.Version, v.Chunks.Sum(c => c.Length), v.At))];
    }

    /// <summary>Oldingi versiyani joriy qiladi (joriy versiya tarixga o'tadi). Fayl hozir yozilmoqda/yuklanmoqda bo'lsa — IOException.</summary>
    public void RestoreVersion(Guid id, int version)
    {
        if (_staging.ContainsKey(id) || _outbox.Pending.Contains(id)) throw new IOException("Fayl band (yozilmoqda yoki yuklanmoqda).");
        if (!_meta.RestoreVersion(id, version)) throw new FileNotFoundException("Bunday versiya yo'q.");
        _retained.TryRemove(id, out _); _retainedUsed.TryRemove(id, out _);
    }

    public async ValueTask DisposeAsync()
    {
        await DrainBackgroundAsync().ConfigureAwait(false);
        foreach (var id in _staging.Keys.ToList())
            if (_staging.TryRemove(id, out var st)) st.Fs.Dispose(); // fayl diskda qoladi (outbox tiklaydi)
    }
}
