using System.Text.Json;

namespace TgDisk.Engine;

/// <summary>Yuklanishi kerak bo'lgan tugunlar ro'yxati (persistent): jarayon o'lsa ham qayta tiklanadi.</summary>
public sealed class Outbox
{
    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<Guid> _items = [];

    public Outbox(string path)
    {
        _path = path;
        if (File.Exists(path))
            foreach (var line in File.ReadLines(path))
                if (Guid.TryParse(line.Trim(), out var g) && !_items.Contains(g)) _items.Add(g);
    }

    public IReadOnlyList<Guid> Pending { get { lock (_gate) return _items.ToList(); } }

    public void Add(Guid id) { lock (_gate) { if (!_items.Contains(id)) { _items.Add(id); Save(); } } }
    public void Remove(Guid id) { lock (_gate) { if (_items.Remove(id)) Save(); } }

    private void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_path))!);
        var tmp = _path + ".tmp";
        File.WriteAllLines(tmp, _items.Select(i => i.ToString("N")));
        File.Move(tmp, _path, overwrite: true);
    }
}
