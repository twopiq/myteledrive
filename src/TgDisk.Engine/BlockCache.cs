namespace TgDisk.Engine;

/// <summary>Diskdagi LRU kesh: cache\blocks\&lt;docId&gt;\&lt;blockNo&gt;.blk. Limit hech qachon oshmaydi.</summary>
public sealed class BlockCache
{
    private readonly string _dir;
    private readonly object _gate = new();
    private readonly Dictionary<(long Doc, long Block), LinkedListNode<Entry>> _map = new();
    private readonly LinkedList<Entry> _lru = new(); // old = boshi (eng ko'p ishlatilgan), oxiri = eng eskisi
    private long _bytes;

    private sealed record Entry((long Doc, long Block) Key, long Size);

    public long MaxBytes { get; }
    public long CurrentBytes { get { lock (_gate) return _bytes; } }
    public int Hits { get; private set; }
    public int Misses { get; private set; }

    public BlockCache(string dir, long maxBytes)
    {
        _dir = dir; MaxBytes = maxBytes;
        Directory.CreateDirectory(dir);
        // mavjud fayllarni oxirgi o'zgarish vaqti bo'yicha tiklaymiz
        var files = new DirectoryInfo(dir).EnumerateDirectories()
            .SelectMany(d => d.EnumerateFiles("*.blk")).OrderBy(f => f.LastWriteTimeUtc).ToList();
        foreach (var f in files)
        {
            if (!long.TryParse(f.Directory!.Name, out var doc) || !long.TryParse(Path.GetFileNameWithoutExtension(f.Name), out var blk))
            { try { f.Delete(); } catch (IOException) { } continue; }
            var key = (doc, blk);
            _map[key] = _lru.AddFirst(new Entry(key, f.Length));
            _bytes += f.Length;
        }
        lock (_gate) Evict(0);
    }

    private string PathFor((long Doc, long Block) k) => Path.Combine(_dir, k.Doc.ToString(), k.Block + ".blk");

    public byte[]? TryGet(long docId, long blockNo)
    {
        var key = (docId, blockNo);
        lock (_gate)
        {
            if (!_map.TryGetValue(key, out var node)) { Misses++; return null; }
            try
            {
                var data = File.ReadAllBytes(PathFor(key));
                _lru.Remove(node); _lru.AddFirst(node); Hits++;
                return data;
            }
            catch (IOException) { Remove(node); Misses++; return null; }
        }
    }

    public void Put(long docId, long blockNo, ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxBytes) return; // sig'maydi
        var key = (docId, blockNo);
        lock (_gate)
        {
            if (_map.TryGetValue(key, out var old)) Remove(old);
            Evict(data.Length);
            var path = PathFor(key);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, data.ToArray());
            _map[key] = _lru.AddFirst(new Entry(key, data.Length));
            _bytes += data.Length;
        }
    }

    /// <summary>Butun keshni tozalaydi (dastur yopilganda): barcha bloklar diskdan o'chadi.</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _map.Clear(); _lru.Clear(); _bytes = 0;
            try
            {
                foreach (var d in Directory.EnumerateDirectories(_dir)) { try { Directory.Delete(d, true); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            }
            catch (IOException) { }
        }
    }

    /// <summary>Bitta hujjatning barcha keshlangan bloklarini o'chiradi (fayl to'liq o'qilgach joy bo'shatish uchun).</summary>
    public void RemoveDocument(long docId)
    {
        lock (_gate)
        {
            foreach (var n in _map.Where(kv => kv.Key.Doc == docId).Select(kv => kv.Value).ToList()) Remove(n);
            try { var d = Path.Combine(_dir, docId.ToString()); if (Directory.Exists(d) && !Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); } catch (IOException) { }
        }
    }

    private void Evict(long incoming)
    {
        while (_bytes + incoming > MaxBytes && _lru.Last is { } last) Remove(last);
    }

    private void Remove(LinkedListNode<Entry> node)
    {
        _lru.Remove(node); _map.Remove(node.Value.Key); _bytes -= node.Value.Size;
        try { File.Delete(PathFor(node.Value.Key)); } catch (IOException) { }
    }
}
