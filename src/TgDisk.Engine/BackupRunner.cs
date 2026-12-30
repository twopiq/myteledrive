using System.Text.Json;
using TgDisk.Core.Models;

namespace TgDisk.Engine;

/// <summary>Bitta zaxira vazifasi: Windows papkasi → <c>\Backup\{Target}</c> (bir tomonlama).</summary>
public sealed record BackupJob(Guid Id, string Source, string Target, bool MirrorDeletes = false, bool Enabled = true);

public sealed record BackupReport(int Copied, int Unchanged, int Deleted, int Skipped, IReadOnlyList<string> Errors, bool DeletesSkipped);

/// <summary>
/// Papkani diskka (Telegram'ga) zaxiralaydi. O'zgarishni mahalliy holat fayli (hajm + o'zgarish vaqti) bilan topadi — Telegram'ga ortiqcha murojaat yo'q.
/// Manba hech qachon o'zgarmaydi. "O'chirishni aks ettirish" yoqilgan bo'lsa, manbada yo'q fayllar diskdan SAVATga o'tadi (30 kun tiklanadi);
/// manba o'qib bo'lmasa yoki bo'sh bo'lsa (masalan, tashqi disk uzilgan) hech narsa o'chirilmaydi.
/// </summary>
public sealed class BackupRunner(DriveEngine engine, string stateDir)
{
    public const string Root = @"\Backup";
    /// <summary>Navbatda shuncha fayl yuklanishini kutib turadi (staging fayllari to'planib ketmasin).</summary>
    public int MaxPending { get; set; } = 20;
    public Action<string>? Log { get; set; }

    private sealed record Entry(long Size, long Ticks);

    public string TargetPath(BackupJob job) => Root + @"\" + job.Target;

    public async Task<BackupReport> RunAsync(BackupJob job, CancellationToken ct = default)
    {
        if (!Directory.Exists(job.Source)) throw new DirectoryNotFoundException(job.Source);
        var target = TargetPath(job);
        EnsureFolder(target);
        var statePath = Path.Combine(stateDir, $"backup-{job.Id:N}.json");
        var state = LoadState(statePath);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<string>();
        bool incomplete = false;
        int copied = 0, unchanged = 0, skipped = 0;

        foreach (var file in EnumerateFiles(job.Source, () => incomplete = true))
        {
            ct.ThrowIfCancellationRequested();
            var rel = Path.GetRelativePath(job.Source, file).Replace('/', '\\');
            if (engine.IsExcluded(Path.GetFileName(file))) { skipped++; continue; }
            seen.Add(rel);
            try
            {
                var fi = new FileInfo(file);
                var entry = new Entry(fi.Length, fi.LastWriteTimeUtc.Ticks);
                var path = target + @"\" + rel;
                if (state.TryGetValue(rel, out var old) && old == entry && engine.Stat(path) is { Kind: NodeKind.File }) { unchanged++; continue; }
                await CopyAsync(file, path, ct).ConfigureAwait(false);
                state[rel] = entry; copied++;
                while (engine.PendingUploads > MaxPending) await Task.Delay(200, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                skipped++; errors.Add($"{rel}: {e.Message}");
                seen.Add(rel); // vaqtincha o'qib bo'lmagan fayl "yo'q" deb hisoblanmasin (o'chirishga tushmasin)
            }
        }

        int deleted = 0; bool deletesSkipped = false;
        if (job.MirrorDeletes)
        {
            var existing = ListFiles(target);
            if (incomplete || (seen.Count == 0 && existing.Count > 0)) { deletesSkipped = existing.Count > 0; if (deletesSkipped) Log?.Invoke($"Zaxira '{job.Target}': manba to'liq o'qilmadi yoki bo'sh — o'chirish o'tkazib yuborildi."); }
            else
            {
                foreach (var rel in existing)
                {
                    ct.ThrowIfCancellationRequested();
                    if (seen.Contains(rel) || engine.IsExcluded(Path.GetFileName(rel))) continue;
                    try { engine.Delete(target + @"\" + rel); deleted++; state.Remove(rel); }
                    catch (Exception e) when (e is IOException or FileNotFoundException) { errors.Add($"{rel}: {e.Message}"); }
                }
                RemoveEmptyFolders(target);
            }
        }
        foreach (var k in state.Keys.Where(k => !seen.Contains(k)).ToList()) state.Remove(k);
        SaveState(statePath, state);
        if (copied + deleted > 0 || errors.Count > 0)
            Log?.Invoke($"Zaxira '{job.Target}': nusxalandi {copied}, o'zgarmagan {unchanged}, savatga {deleted}, o'tkazildi {skipped}{(errors.Count > 0 ? ", xato: " + errors[0] : "")}.");
        return new BackupReport(copied, unchanged, deleted, skipped, errors, deletesSkipped);
    }

    private async Task CopyAsync(string source, string path, CancellationToken ct)
    {
        var parent = path[..path.LastIndexOf('\\')];
        EnsureFolder(parent);
        var node = engine.Stat(path);
        if (node is { Kind: NodeKind.Folder }) throw new IOException("Maqsadda shu nomli papka bor.");
        node ??= engine.CreateFile(path);
        await using var fs = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, FileOptions.SequentialScan);
        await engine.PrepareWriteAsync(node.Id, truncate: true, ct).ConfigureAwait(false);
        var buf = new byte[1 << 20]; long off = 0; int n;
        while ((n = await fs.ReadAsync(buf, ct).ConfigureAwait(false)) > 0) { engine.Write(node.Id, off, buf.AsSpan(0, n)); off += n; }
        engine.QueueUpload(node.Id);
    }

    private void EnsureFolder(string path)
    {
        if (engine.Stat(path) is { Kind: NodeKind.Folder }) return;
        var i = path.LastIndexOf('\\');
        if (i > 0) EnsureFolder(path[..i]);
        engine.CreateFolder(path);
    }

    private List<string> ListFiles(string folder, string prefix = "")
    {
        var res = new List<string>();
        try
        {
            foreach (var n in engine.List(folder))
            {
                var rel = prefix + n.Name;
                if (n.Kind == NodeKind.Folder) res.AddRange(ListFiles(folder + @"\" + n.Name, rel + @"\"));
                else res.Add(rel);
            }
        }
        catch (DirectoryNotFoundException) { }
        return res;
    }

    private void RemoveEmptyFolders(string folder)
    {
        foreach (var n in engine.List(folder).Where(n => n.Kind == NodeKind.Folder).ToList())
        {
            var p = folder + @"\" + n.Name;
            RemoveEmptyFolders(p);
            if (engine.List(p).Count == 0) { try { engine.Delete(p); } catch (IOException) { } }
        }
    }

    private static IEnumerable<string> EnumerateFiles(string root, Action onError)
    {
        var stack = new Stack<string>(); stack.Push(root);
        while (stack.Count > 0)
        {
            var dir = stack.Pop();
            string[] files, dirs;
            try { files = Directory.GetFiles(dir); dirs = Directory.GetDirectories(dir); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { onError(); continue; }
            foreach (var f in files) { if ((File.GetAttributes(f) & FileAttributes.ReparsePoint) == 0) yield return f; }
            foreach (var d in dirs) { if ((File.GetAttributes(d) & FileAttributes.ReparsePoint) == 0) stack.Push(d); }
        }
    }

    private static Dictionary<string, Entry> LoadState(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                var raw = JsonSerializer.Deserialize<Dictionary<string, long[]>>(File.ReadAllText(path));
                if (raw is not null) return new(raw.Where(kv => kv.Value.Length == 2).ToDictionary(kv => kv.Key, kv => new Entry(kv.Value[0], kv.Value[1])), StringComparer.OrdinalIgnoreCase);
            }
        }
        catch (Exception e) when (e is IOException or JsonException) { }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    private static void SaveState(string path, Dictionary<string, Entry> state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(state.ToDictionary(kv => kv.Key, kv => new[] { kv.Value.Size, kv.Value.Ticks })));
        File.Move(tmp, path, overwrite: true);
    }
}
