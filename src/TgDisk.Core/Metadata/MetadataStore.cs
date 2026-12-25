using System.IO.Compression;
using System.Security.Cryptography;
using TgDisk.Core.Crypto;
using System.Text.Json;
using TgDisk.Core.Models;

namespace TgDisk.Core.Metadata;

public sealed class NameCollisionException() : IOException("Bu nom band.");
public sealed class FolderNotEmptyException() : IOException("Papka bo'sh emas.");

/// <summary>
/// Xotiradagi daraxt + lokal jurnal (JSONL, append-only) + davriy snapshot (gzip).
/// Har bir o'zgarish avval jurnalga yoziladi (Flush(true)), keyin xotiraga qo'llanadi.
/// Yuklash: snapshot + jurnalni qayta o'ynash; yarim yozilgan oxirgi qator e'tiborsiz qoldiriladi.
/// </summary>
public sealed class MetadataStore : IDisposable
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    private readonly object _gate = new();
    private readonly Dictionary<Guid, Node> _nodes = new();
    private readonly string _journalPath;
    private readonly string _snapshotPath;
    private readonly int _snapshotEvery;
    private readonly Guid _deviceId;
    private FileStream _journal;
    private int _opsSinceSnapshot;
    private Hlc _clock;
    private readonly Func<DateTimeOffset> _now;

    private IIndexProtector? _protector;
    private static readonly byte[] SnapMagic = "TGI1"u8.ToArray();

    /// <param name="protector">Berilsa, jurnal va snapshot shifrlanadi (ochiq eski ma'lumotlar ham o'qiladi va keyingi snapshot'da shifrlanadi).</param>
    public MetadataStore(string indexDir, Guid deviceId, int snapshotEvery = 1000, Func<DateTimeOffset>? now = null,
        IIndexProtector? protector = null)
    {
        _protector = protector;
        Directory.CreateDirectory(indexDir);
        _deviceId = deviceId;
        _snapshotEvery = snapshotEvery;
        _now = now ?? (() => DateTimeOffset.UtcNow);
        _snapshotPath = Path.Combine(indexDir, "snapshot.json.gz");
        _journalPath = Path.Combine(indexDir, $"journal-{deviceId:N}.jsonl");
        _clock = Hlc.Zero(deviceId);
        LoadSnapshot();
        ReplayJournal();
        _journal = OpenJournal();
        EnsureRoot();
    }

    /// <summary>Shifrlashni yoqish/almashtirish: darhol snapshot yoziladi, shuning uchun diskda ochiq jurnal qolmaydi.</summary>
    public void SetProtector(IIndexProtector? protector)
    {
        lock (_gate) { _protector = protector; WriteSnapshot(); }
    }

    public int Count { get { lock (_gate) return _nodes.Count; } }

    // ---------- o'qish ----------
    public Node? Get(Guid id) { lock (_gate) return _nodes.GetValueOrDefault(id) is { Deleted: false } n ? n : null; }

    public IReadOnlyList<Node> Children(Guid parentId)
    {
        lock (_gate)
            return _nodes.Values.Where(n => n.ParentId == parentId && !n.Deleted && n.Id != Node.RootId)
                .OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>"\a\b.txt" yoki "/a/b.txt" yo'lini (katta-kichik harfga befarq) tugunga aylantiradi.</summary>
    public Node? Resolve(string path)
    {
        lock (_gate)
        {
            Node cur = _nodes[Node.RootId];
            foreach (var part in path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries))
            {
                var next = _nodes.Values.FirstOrDefault(n => n.ParentId == cur.Id && !n.Deleted &&
                    n.Id != Node.RootId && string.Equals(n.Name, part, StringComparison.OrdinalIgnoreCase));
                if (next is null) return null;
                cur = next;
            }
            return cur;
        }
    }

    // ---------- yozish ----------
    public Node Create(Guid parentId, string name, NodeKind kind, FileAttributes attrs = 0, long? channelId = null)
    {
        lock (_gate)
        {
            var parent = Require(parentId);
            if (parent.Kind != NodeKind.Folder) throw new InvalidOperationException("Ota tugun papka emas.");
            EnsureNameFree(parentId, name, exceptId: null);
            var now = _now();
            _clock = _clock.Tick(now);
            var node = new Node(Guid.NewGuid(), parentId, name, kind, 0, now, now,
                attrs | (kind == NodeKind.Folder ? FileAttributes.Directory : FileAttributes.Normal),
                channelId, null, false, _clock);
            Apply(node);
            return node;
        }
    }

    /// <summary>Tugun (o'chirilgan tombstone ham) mavjudmi.</summary>
    public bool ExistsIncludingDeleted(Guid id) { lock (_gate) return _nodes.ContainsKey(id); }

    /// <summary>Berilgan ID bilan papka yaratadi (mavjud bo'lsa o'tkazib yuboradi). ID barqaror bo'lgani uchun qurilmalar o'rtasida takrorlanmaydi.</summary>
    public Node EnsureFolderWithId(Guid id, Guid parentId, string name)
    {
        lock (_gate)
        {
            if (_nodes.TryGetValue(id, out var existing))
            {
                if (!existing.Deleted) return existing;
                // foydalanuvchi "Telegram" papkasini o'chirgan (tombstone): yangi import uchun uni qayta tiklaymiz, aks holda ichiga fayl qo'shib bo'lmaydi
                Require(parentId);
                Update(existing with { Deleted = false, DeletedAt = null, ParentId = parentId, Name = name, Modified = _now() });
                FixStructure(id);
                return _nodes[id];
            }
            Require(parentId);
            var now = _now();
            _clock = _clock.Tick(now);
            var node = new Node(id, parentId, name, NodeKind.Folder, 0, now, now, FileAttributes.Directory, null, null, false, _clock);
            Apply(node);
            FixStructure(id); // nom to'qnashsa "(conflict ...)" qo'shiladi
            return _nodes[id];
        }
    }

    /// <summary>Tashqaridan (masalan, kanalga forward qilingan) fayl tugunini kontent bilan qo'shadi. ID mavjud bo'lsa (hatto o'chirilgan bo'lsa ham) hech narsa qilmaydi.</summary>
    public Node? ImportFile(Guid id, Guid parentId, string name, long size, DateTimeOffset date, FileVersion version)
    {
        lock (_gate)
        {
            if (_nodes.ContainsKey(id)) return null;
            Require(parentId);
            _clock = _clock.Tick(_now());
            var node = new Node(id, parentId, name, NodeKind.File, size, date, date, FileAttributes.Normal, null, version, false, _clock);
            Apply(node);
            FixStructure(id);
            return _nodes[id];
        }
    }

    /// <summary>Yangi versiya o'rnatiladi (fayl yuklangandan keyin).</summary>
    /// <summary>Telegram'da nusxasi yo'q (sinxronlanmaydigan) faylning mahalliy hajmini yozadi — qayta ishga tushgandan keyin ham ko'rinishi uchun.</summary>
    public Node SetLocalSize(Guid id, long size)
    {
        lock (_gate)
        {
            var n = Require(id);
            return n.Size == size ? n : Update(n with { Size = size, Modified = _now() });
        }
    }

    public Node SetContent(Guid id, FileVersion version, long size)
    {
        lock (_gate)
        {
            var n = Require(id);
            return Update(n with { Current = version, Size = size, Modified = _now() });
        }
    }

    public Node Rename(Guid id, Guid newParentId, string newName)
    {
        lock (_gate)
        {
            var n = Require(id);
            if (n.Id == Node.RootId) throw new InvalidOperationException("Ildizni o'zgartirib bo'lmaydi.");
            var parent = Require(newParentId);
            if (parent.Kind != NodeKind.Folder) throw new InvalidOperationException("Ota tugun papka emas.");
            if (IsDescendant(newParentId, id)) throw new InvalidOperationException("Papkani o'z ichiga ko'chirib bo'lmaydi.");
            EnsureNameFree(newParentId, newName, exceptId: id);
            return Update(n with { ParentId = newParentId, Name = newName, Modified = _now() });
        }
    }

    /// <summary>Papkani o'z kanaliga bog'laydi (ichidagi yangi fayllar shu kanalga yuklanadi).</summary>
    public Node SetChannel(Guid folderId, long channelId, string title)
    {
        lock (_gate)
        {
            var n = Require(folderId);
            if (n.Kind != NodeKind.Folder || n.Id == Node.RootId) throw new InvalidOperationException("Faqat oddiy papka kanalga bog'lanadi.");
            return Update(n with { ChannelId = channelId, ChannelTitle = title });
        }
    }

    /// <summary>O'z kanaliga bog'langan (o'chirilmagan) papkalar.</summary>
    public IReadOnlyList<Node> ChannelFolders()
    {
        lock (_gate) return _nodes.Values.Where(n => !n.Deleted && n.Kind == NodeKind.Folder && n.ChannelId is not null && n.ChannelTitle is not null).ToList();
    }

    /// <summary>Berilgan kanal ID'sini ishlatadigan papka (kanalni qayta ochish uchun).</summary>
    public Node? FindByChannel(long channelId)
    {
        lock (_gate) return _nodes.Values.FirstOrDefault(n => n.ChannelId == channelId && n.ChannelTitle is not null);
    }

    /// <summary>Tugundan yuqoriga: kanalga bog'langan eng yaqin papka (o'zi yoki ota-bobosi), yo'q bo'lsa null.</summary>
    public Node? NearestChannelFolder(Guid id)
    {
        lock (_gate)
        {
            for (var cur = _nodes.GetValueOrDefault(id); cur is not null && cur.Id != Node.RootId; cur = _nodes.GetValueOrDefault(cur.ParentId))
                if (cur.ChannelId is not null && cur.ChannelTitle is not null) return cur;
            return null;
        }
    }

    /// <summary>Ildizning bevosita farzandi bo'lgan ajdod papka (o'zi ham bo'lishi mumkin).</summary>
    public Node? TopLevelAncestor(Guid id)
    {
        lock (_gate)
        {
            var cur = _nodes.GetValueOrDefault(id);
            while (cur is not null && cur.ParentId != Node.RootId) cur = _nodes.GetValueOrDefault(cur.ParentId);
            return cur is not null && cur.Id != Node.RootId ? cur : null;
        }
    }

    public Node SetAttributes(Guid id, FileAttributes attrs, DateTimeOffset? modified = null)
    {
        lock (_gate) { var n = Require(id); return Update(n with { Attributes = attrs, Modified = modified ?? n.Modified }); }
    }

    /// <summary>Tombstone qo'yadi (papka bo'sh bo'lishi shart).</summary>
    public Node Delete(Guid id)
    {
        lock (_gate)
        {
            var n = Require(id);
            if (n.Id == Node.RootId) throw new InvalidOperationException("Ildizni o'chirib bo'lmaydi.");
            if (n.Kind == NodeKind.Folder && Children(id).Count > 0) throw new FolderNotEmptyException();
            return Update(n with { Deleted = true, DeletedAt = _now(), Modified = _now() });
        }
    }

    /// <summary>O'chirilmagan, kontenti (Telegram xabarlari) bor fayllar.</summary>
    public IReadOnlyList<Node> LiveFilesWithContent()
    {
        lock (_gate) return _nodes.Values.Where(n => !n.Deleted && n.Kind == NodeKind.File && n.Current is { Chunks.Count: > 0 }).ToList();
    }

    /// <summary>Tombstone qo'yilgan, lekin Telegram'da xabarlari (joriy yoki eski versiyalari) hali o'chirilmagan tugunlar.</summary>
    public IReadOnlyList<Node> DeletedWithContent()
    {
        lock (_gate) return _nodes.Values.Where(n => n.Deleted && (n.Current is not null || n.History is { Count: > 0 })).ToList();
    }

    /// <summary>Butun disk bo'yicha nom qidiruvi (katta-kichik harf farqsiz, qism bo'yicha). Telegram'ga murojaat qilmaydi.</summary>
    public IReadOnlyList<Node> SearchByName(string text, int limit = 500)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        var q = text.Trim();
        lock (_gate)
            return _nodes.Values.Where(n => !n.Deleted && n.Id != Node.RootId && n.Name.Contains(q, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(n => n.Kind == NodeKind.Folder).ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase).Take(limit).ToList();
    }

    /// <summary>Shifrlangan eski versiyalari (tarix) bor yoki savatdagi shifrlangan fayllar: shifrlash o'chirilganda ularni o'qib bo'lmay qoladi.</summary>
    public IReadOnlyList<Node> WithEncryptedLeftovers()
    {
        lock (_gate) return _nodes.Values.Where(n => (n.Deleted && n.Current is { Encrypted: true }) || (n.History?.Any(v => v.Encrypted) == true)).ToList();
    }

    /// <summary>Tarixdan berilgan versiyalarni olib tashlaydi.</summary>
    public void DropHistory(Guid id, Func<FileVersion, bool> predicate)
    {
        lock (_gate)
        {
            var n = _nodes.GetValueOrDefault(id); if (n?.History is null) return;
            var left = n.History.Where(v => !predicate(v)).ToList();
            Update(n with { History = left.Count == 0 ? null : left });
        }
    }

    /// <summary>O'chirilgan (tombstone ham) tugunni qaytaradi.</summary>
    public Node? GetAny(Guid id) { lock (_gate) return _nodes.GetValueOrDefault(id); }

    /// <summary>
    /// Savatdagi fayl: o'chirilgan, lekin Telegram'da xabarlari bor. Faqat fayllar (papka tombstone'lari ko'rsatilmaydi).
    /// </summary>
    public IReadOnlyList<Node> Trash()
    {
        lock (_gate) return _nodes.Values.Where(n => n.Deleted && n.Kind == NodeKind.File && n.Current is { Chunks.Count: > 0 }).OrderByDescending(n => n.DeletedAt).ToList();
    }

    /// <summary>Savatdan tiklaydi. Ota papka yo'q/o'chirilgan bo'lsa — ildizga; nom band bo'lsa — " (tiklandi)" qo'shiladi.</summary>
    public Node Undelete(Guid id)
    {
        lock (_gate)
        {
            var n = _nodes.GetValueOrDefault(id) ?? throw new FileNotFoundException("Tugun topilmadi.");
            if (!n.Deleted) return n;
            var parent = _nodes.GetValueOrDefault(n.ParentId) is { Deleted: false, Kind: NodeKind.Folder } ? n.ParentId : Node.RootId;
            string name = n.Name;
            for (int i = 1; IsNameTaken(parent, name, n.Id); i++)
            {
                var ext = Path.GetExtension(n.Name);
                name = Path.GetFileNameWithoutExtension(n.Name) + (i == 1 ? " (tiklandi)" : $" (tiklandi {i})") + ext;
            }
            return Update(n with { Deleted = false, DeletedAt = null, ParentId = parent, Name = name, Modified = _now() });
        }
    }

    private bool IsNameTaken(Guid parentId, string name, Guid exceptId) =>
        _nodes.Values.Any(c => !c.Deleted && c.ParentId == parentId && c.Id != exceptId && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Yangi versiya o'rnatadi; joriy versiya tarixga o'tadi (eng ko'pi bilan <paramref name="keepVersions"/> ta saqlanadi).
    /// Qaytaradi: tarixdan chiqib ketgan (Telegram'dan o'chirilishi kerak) versiyalar.
    /// </summary>
    public IReadOnlyList<FileVersion> ReplaceContent(Guid id, FileVersion version, long size, int keepVersions)
    {
        lock (_gate)
        {
            var n = Require(id);
            var hist = new List<FileVersion>();
            if (n.Current is { Chunks.Count: > 0 } cur && !SameChunks(cur, version)) hist.Add(cur);
            hist.AddRange(n.History ?? []);
            var keep = Math.Max(0, keepVersions);
            var evicted = hist.Skip(keep).ToList();
            Update(n with { Current = version, Size = size, Modified = _now(), History = hist.Count == 0 || keep == 0 ? null : hist.Take(keep).ToList() });
            return evicted;
        }
    }

    private static bool SameChunks(FileVersion a, FileVersion b) =>
        a.Chunks.Count > 0 && b.Chunks.Count > 0 && a.Chunks.Select(c => (c.ChannelId, c.MessageId)).SequenceEqual(b.Chunks.Select(c => (c.ChannelId, c.MessageId)));

    /// <summary>Tarixdagi versiyani joriy qiladi (joriysi tarixga o'tadi). Versiya topilmasa — false.</summary>
    public bool RestoreVersion(Guid id, int versionNumber)
    {
        lock (_gate)
        {
            var n = Require(id);
            var target = n.History?.FirstOrDefault(v => v.Version == versionNumber);
            if (target is null) return false;
            var hist = (n.History ?? []).Where(v => v.Version != versionNumber).ToList();
            if (n.Current is { } cur) hist.Insert(0, cur);
            Update(n with { Current = target, Size = target.Chunks.Sum(c => c.Length), Modified = _now(), History = hist });
            return true;
        }
    }

    /// <summary>Xabarlar o'chirilgandan keyin tombstone'dan kontent havolalarini olib tashlaydi.</summary>
    public void ClearContent(Guid id)
    {
        lock (_gate)
        {
            var n = _nodes.GetValueOrDefault(id) ?? throw new FileNotFoundException("Tugun topilmadi.");
            Update(n with { Current = null, History = null });
        }
    }

    // ---------- ichki ----------
    private Node Require(Guid id) =>
        _nodes.GetValueOrDefault(id) is { Deleted: false } n ? n : throw new FileNotFoundException("Tugun topilmadi.");

    private bool IsDescendant(Guid candidate, Guid ancestor)
    {
        for (var cur = candidate; cur != Node.RootId;)
        {
            if (cur == ancestor) return true;
            cur = _nodes[cur].ParentId;
        }
        return ancestor == Node.RootId;
    }

    private void EnsureNameFree(Guid parentId, string name, Guid? exceptId)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['\\', '/', ':', '*', '?', '"', '<', '>', '|']) >= 0)
            throw new ArgumentException("Noto'g'ri nom.", nameof(name));
        if (_nodes.Values.Any(x => x.ParentId == parentId && !x.Deleted && x.Id != Node.RootId && x.Id != exceptId &&
                                   string.Equals(x.Name, name, StringComparison.OrdinalIgnoreCase)))
            throw new NameCollisionException();
    }

    private Node Update(Node n)
    {
        _clock = _clock.Tick(_now());
        n = n with { Clock = _clock };
        Apply(n);
        return n;
    }

    private void Apply(Node n)
    {
        AppendJournal(n);
        _nodes[n.Id] = n;
        if (++_opsSinceSnapshot >= _snapshotEvery) WriteSnapshot();
    }

    private void EnsureRoot()
    {
        if (_nodes.ContainsKey(Node.RootId)) return;
        var now = _now();
        Apply(new Node(Node.RootId, Node.RootId, "", NodeKind.Folder, 0, now, now,
            FileAttributes.Directory, null, null, false, _clock));
    }

    private FileStream OpenJournal() =>
        new(_journalPath, FileMode.Append, FileAccess.Write, FileShare.Read);

    private void AppendJournal(Node n)
    {
        var line = JsonSerializer.SerializeToUtf8Bytes(n, Json);
        if (_protector is not null) line = System.Text.Encoding.ASCII.GetBytes(Convert.ToBase64String(_protector.Protect(line)));
        _journal.Write(line);
        _journal.WriteByte((byte)'\n');
        _journal.Flush(true);
    }

    /// <summary>Barcha tugunlar (o'chirilganlar — tombstone sifatida) gzip'langan JSON ko'rinishida; qurilmalar o'rtasida almashish uchun.</summary>
    public byte[] ExportSnapshot(Func<Node, bool>? skip = null)
    {
        lock (_gate)
        {
            using var ms = new MemoryStream();
            using (var gz = new GZipStream(ms, CompressionLevel.Fastest, leaveOpen: true))
                JsonSerializer.Serialize(gz, (skip is null ? _nodes.Values : _nodes.Values.Where(n => !skip(n))).OrderBy(n => n.Id).ToList(), Json);
            return ms.ToArray();
        }
    }

    public static IReadOnlyList<Node> ParseSnapshot(byte[] gzJson)
    {
        using var gz = new GZipStream(new MemoryStream(gzJson), CompressionMode.Decompress);
        return JsonSerializer.Deserialize<List<Node>>(gz, Json) ?? [];
    }

    /// <summary>
    /// Boshqa qurilma indeksini birlashtiradi: har bir tugun bo'yicha HLC katta bo'lgan yutadi (last-writer-wins).
    /// Keyin tuzilma tuzatiladi: yo'qolgan/o'chirilgan ota → ildiz, sikl → ildiz, nom to'qnashuvi → "(conflict xxxx)".
    /// Qaytadi: qo'llangan tugunlar soni.
    /// </summary>
    public int Merge(IEnumerable<Node> remote)
    {
        lock (_gate)
        {
            var changed = new List<Guid>();
            foreach (var r in remote.Where(n => n.Id != Node.RootId).OrderBy(n => n.Clock))
            {
                _clock = _clock.Receive(r.Clock, _now());
                if (_nodes.TryGetValue(r.Id, out var local) && r.Clock.CompareTo(local.Clock) <= 0) continue;
                Apply(r); changed.Add(r.Id);
            }
            var set = changed.ToHashSet();
            var orphans = _nodes.Values.Where(x => !x.Deleted && x.Id != Node.RootId && set.Contains(x.ParentId)).Select(x => x.Id);
            foreach (var id in changed.Concat(orphans).Distinct().ToList()) FixStructure(id);
            return changed.Count;
        }
    }

    private void FixStructure(Guid id)
    {
        var n = _nodes[id];
        if (n.Deleted) return;
        bool badParent = !_nodes.TryGetValue(n.ParentId, out var p) || p.Deleted || p.Kind != NodeKind.Folder || HasCycle(n);
        if (badParent) n = Update(n with { ParentId = Node.RootId });
        if (_nodes.Values.Any(x => x.Id != n.Id && x.ParentId == n.ParentId && !x.Deleted && x.Id != Node.RootId &&
                                   string.Equals(x.Name, n.Name, StringComparison.OrdinalIgnoreCase)))
        {
            string ext = Path.GetExtension(n.Name), stem = n.Name[..^ext.Length];
            string name = $"{stem} (conflict {n.Id.ToString("N")[..4]}){ext}";
            Update(n with { Name = name });
        }
    }

    private bool HasCycle(Node n)
    {
        var seen = new HashSet<Guid> { n.Id };
        var cur = n.ParentId;
        while (cur != Node.RootId)
        {
            if (!seen.Add(cur) || !_nodes.TryGetValue(cur, out var c)) return !_nodes.ContainsKey(cur) ? false : true;
            cur = c.ParentId;
        }
        return false;
    }

    /// <summary>Snapshot'ni atomik yozadi va jurnalni qisqartiradi.</summary>
    public void WriteSnapshot()
    {
        lock (_gate)
        {
            var tmp = _snapshotPath + ".tmp";
            byte[] gzBytes = ExportSnapshot();
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                if (_protector is not null) { fs.Write(SnapMagic); fs.Write(_protector.Protect(gzBytes)); }
                else fs.Write(gzBytes);
                fs.Flush(true);
            }
            if (File.Exists(_snapshotPath)) File.Replace(tmp, _snapshotPath, null);
            else File.Move(tmp, _snapshotPath);
            _journal.Dispose();
            File.WriteAllBytes(_journalPath, []);
            _journal = OpenJournal();
            _opsSinceSnapshot = 0;
        }
    }

    private void LoadSnapshot()
    {
        if (!File.Exists(_snapshotPath)) return;
        var raw = File.ReadAllBytes(_snapshotPath);
        if (raw.Length >= 4 && raw.AsSpan(0, 4).SequenceEqual(SnapMagic))
        {
            if (_protector is null) throw new InvalidDataException("Indeks shifrlangan: kalit kerak.");
            raw = _protector.Unprotect(raw[4..]);
        }
        using var gz = new GZipStream(new MemoryStream(raw), CompressionMode.Decompress);
        var list = JsonSerializer.Deserialize<List<Node>>(gz, Json) ?? [];
        foreach (var n in list) { _nodes[n.Id] = n; Bump(n); }
    }

    private void ReplayJournal()
    {
        if (!File.Exists(_journalPath)) return;
        foreach (var line in File.ReadLines(_journalPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            try
            {
                var text = line;
                if (!text.StartsWith('{'))
                {
                    if (_protector is null) throw new InvalidDataException("Indeks shifrlangan: kalit kerak.");
                    text = System.Text.Encoding.UTF8.GetString(_protector.Unprotect(Convert.FromBase64String(text.Trim())));
                }
                var n = JsonSerializer.Deserialize<Node>(text, Json);
                if (n is null) continue;
                _nodes[n.Id] = n; Bump(n); _opsSinceSnapshot++;
            }
            catch (Exception e) when (e is JsonException or FormatException) { break; } // yarim yozilgan oxirgi qator
        }
    }

    private void Bump(Node n) { if (n.Clock.CompareTo(_clock) > 0) _clock = n.Clock with { DeviceId = _deviceId }; }

    public void Dispose() { lock (_gate) _journal.Dispose(); }
}
