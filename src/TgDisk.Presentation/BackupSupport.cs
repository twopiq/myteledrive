using System.Text.RegularExpressions;
using TgDisk.Engine;

namespace TgDisk.Presentation;

public static class BackupJobsNormalizer
{
    private static readonly Regex Bad = new(@"[\\/:*?""<>|]", RegexOptions.Compiled);

    /// <summary>Bo'sh/noto'g'ri vazifalar tashlanadi, nomlar yaroqli va takrorlanmas qilinadi, Id bo'sh bo'lsa yangisi beriladi.</summary>
    public static BackupJob[] Normalize(BackupJob[]? jobs)
    {
        var res = new List<BackupJob>(); var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var j in jobs ?? [])
        {
            if (string.IsNullOrWhiteSpace(j.Source)) continue;
            var name = Bad.Replace((j.Target ?? "").Trim(), "_").Trim(' ', '.');
            if (name.Length == 0) name = Bad.Replace(j.Source.TrimEnd('\\', '/').Split('\\', '/')[^1], "_").Trim(' ', '.');
            if (name.Length == 0) name = "Zaxira";
            var unique = name; int i = 2;
            while (!names.Add(unique)) unique = $"{name} ({i++})";
            res.Add(j with { Id = j.Id == Guid.Empty ? Guid.NewGuid() : j.Id, Source = j.Source.Trim(), Target = unique });
        }
        return [.. res];
    }
}

/// <summary>Zaxira manbalaridagi o'zgarishlarni kuzatadi; o'zgarishlar tinchigach (debounce) vazifani ishga tushiradi.</summary>
public sealed class BackupWatcher : IDisposable
{
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Dictionary<Guid, Timer> _timers = [];
    private readonly Action<Guid> _run;
    private readonly TimeSpan _delay;
    private readonly object _gate = new();
    private bool _disposed;

    public BackupWatcher(IEnumerable<BackupJob> jobs, Action<Guid> run, TimeSpan delay)
    {
        _run = run; _delay = delay;
        foreach (var j in jobs.Where(j => j.Enabled && Directory.Exists(j.Source)))
        {
            try
            {
                var w = new FileSystemWatcher(j.Source) { IncludeSubdirectories = true, EnableRaisingEvents = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size };
                var id = j.Id;
                FileSystemEventHandler h = (_, _) => Poke(id);
                w.Created += h; w.Changed += h; w.Deleted += h; w.Renamed += (_, _) => Poke(id);
                _watchers.Add(w);
            }
            catch (Exception e) when (e is ArgumentException or IOException or PlatformNotSupportedException) { }
        }
    }

    /// <summary>Test va tashqi chaqiriq uchun: o'zgarish bo'ldi deb belgilaydi (taymer qayta boshlanadi).</summary>
    public void Poke(Guid id)
    {
        lock (_gate)
        {
            if (_disposed) return;
            if (_timers.TryGetValue(id, out var t)) t.Change(_delay, Timeout.InfiniteTimeSpan);
            else _timers[id] = new Timer(_ => { try { _run(id); } catch (Exception) { } }, null, _delay, Timeout.InfiniteTimeSpan);
        }
    }

    public void Dispose()
    {
        lock (_gate) { _disposed = true; foreach (var t in _timers.Values) t.Dispose(); _timers.Clear(); }
        foreach (var w in _watchers) w.Dispose();
    }
}
