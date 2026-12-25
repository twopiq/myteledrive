namespace TgDisk.Engine;

/// <summary>
/// Yuklanishi kerak bo'lgan tugunlar ro'yxati (persistent): jarayon o'lsa ham qayta tiklanadi.
/// Ro'yxat tartibi = yuklash navbati tartibi. To'xtatilgan (pauza) elementlar fayl ichida "!" belgisi bilan saqlanadi.
/// </summary>
public sealed class Outbox
{
    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<Guid> _items = [];
    private readonly HashSet<Guid> _paused = [];
    private bool _queuePaused;

    public Outbox(string path)
    {
        _path = path;
        if (File.Exists(path))
            foreach (var raw in File.ReadLines(path))
            {
                var line = raw.Trim();
                if (line == "#paused") { _queuePaused = true; continue; }
                bool paused = line.StartsWith('!');
                if (Guid.TryParse(paused ? line[1..] : line, out var g) && !_items.Contains(g)) { _items.Add(g); if (paused) _paused.Add(g); }
            }
    }

    public IReadOnlyList<Guid> Pending { get { lock (_gate) return _items.ToList(); } }

    public bool IsPaused(Guid id) { lock (_gate) return _paused.Contains(id); }

    /// <summary>Butun navbat to'xtatilgan (dastur qayta ishga tushganda ham saqlanadi).</summary>
    public bool QueuePaused
    {
        get { lock (_gate) return _queuePaused; }
        set { lock (_gate) { if (_queuePaused == value) return; _queuePaused = value; Save(); } }
    }

    /// <summary>Navbatdagi birinchi to'xtatilmagan element (yuklash sikli shuni oladi).</summary>
    public Guid? FirstRunnable(Func<Guid, bool>? skip = null)
    {
        lock (_gate)
            foreach (var id in _items)
                if (!_paused.Contains(id) && skip?.Invoke(id) != true) return id;
        return null;
    }

    public void Add(Guid id) { lock (_gate) { if (!_items.Contains(id)) { _items.Add(id); Save(); } } }

    public void Remove(Guid id) { lock (_gate) { bool a = _items.Remove(id), b = _paused.Remove(id); if (a || b) Save(); } }

    /// <summary>To'xtatadi (true) yoki davom ettiradi (false). Navbatda bo'lmasa — false qaytaradi.</summary>
    public bool SetPaused(Guid id, bool paused)
    {
        lock (_gate)
        {
            if (!_items.Contains(id)) return false;
            if (paused ? _paused.Add(id) : _paused.Remove(id)) Save();
            return true;
        }
    }

    /// <summary>Elementni navbatda <paramref name="delta"/> o'ringa siljitadi (manfiy — oldinga). Chegaradan chiqmaydi.</summary>
    public bool Move(Guid id, int delta)
    {
        lock (_gate)
        {
            int i = _items.IndexOf(id);
            if (i < 0) return false;
            int j = Math.Clamp(i + delta, 0, _items.Count - 1);
            if (j == i) return true;
            _items.RemoveAt(i); _items.Insert(j, id); Save();
            return true;
        }
    }

    public bool MoveToFront(Guid id)
    {
        lock (_gate)
        {
            int i = _items.IndexOf(id);
            if (i < 0) return false;
            if (i == 0) return true;
            _items.RemoveAt(i); _items.Insert(0, id); Save();
            return true;
        }
    }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var tmp = _path + ".tmp";
        var lines = _items.Select(i => (_paused.Contains(i) ? "!" : "") + i.ToString("N"));
        File.WriteAllLines(tmp, _queuePaused ? lines.Prepend("#paused") : lines);
        File.Move(tmp, _path, overwrite: true);
    }
}
