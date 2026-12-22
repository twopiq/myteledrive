using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using TgDisk.Core.Models;
using TgDisk.Engine;

namespace TgDisk.Presentation;

public enum ConflictPolicy { KeepBoth, Overwrite, Skip }

public sealed record FileItem(Guid Id, string Name, bool IsFolder, long Size, DateTimeOffset Modified, string Path, string? Where = null)
{
    /// <summary>Ro'yxatda ko'rinadigan nom: qidiruvda papka yo'li ham qo'shiladi.</summary>
    public string Shown => Where is null ? Name : $"{Name}   —   {Where}";
    public string SizeText => IsFolder ? "" : FileManagerViewModel.FormatSize(Size);
}

/// <summary>
/// Ichki fayl menejeri: disk drayveri (WinFsp/WebDAV) bo'lmaganda ham fayllarni ko'rish, yuklash, yuklab olish, nomini o'zgartirish va o'chirish.
/// UI'dan mustaqil — to'g'ridan-to'g'ri <see cref="DriveEngine"/> bilan ishlaydi.
/// </summary>
public sealed class FileManagerViewModel : ObservableObject
{
    private const int Buf = 1 << 20;
    private readonly DriveEngine _engine;

    public FileManagerViewModel(DriveEngine engine) { _engine = engine; Refresh(); }

    public ObservableCollection<FileItem> Items { get; } = [];

    /// <summary>Tanlangan fayl versiyalari (oldingi versiyalarni ko'rish va tiklash).</summary>
    public VersionsViewModel VersionsFor(FileItem file) => new(_engine, file.Id);

    private string _path = "";
    /// <summary>"\" bilan ajratilgan joriy papka ("" — ildiz).</summary>
    public string CurrentPath { get => _path; private set { if (SetProperty(ref _path, value)) OnPropertyChanged(nameof(DisplayPath)); } }
    public string DisplayPath => "\\" + _path;
    public bool CanGoUp => _path.Length > 0;

    private string _filter = "";
    public string Filter { get => _filter; set { if (SetProperty(ref _filter, value)) Refresh(); } }

    private string? _status;
    public string? Status { get => _status; private set => SetProperty(ref _status, value); }

    private bool _busy;
    public bool IsBusy { get => _busy; private set => SetProperty(ref _busy, value); }

    public int PendingUploads => _engine.PendingUploads;

    public void Refresh()
    {
        var f = _filter.Trim();
        if (f.Length > 0) { RefreshSearch(f); return; }   // qidiruv butun disk bo'yicha
        IReadOnlyList<Node> nodes;
        try { nodes = _engine.List(_path); }
        catch (DirectoryNotFoundException) { CurrentPath = ""; nodes = _engine.List(""); } // papka boshqa qurilmada o'chirilgan
        var items = nodes
            .OrderByDescending(n => n.Kind == NodeKind.Folder).ThenBy(n => n.Name, StringComparer.CurrentCultureIgnoreCase)
            .Select(n => new FileItem(n.Id, n.Name, n.Kind == NodeKind.Folder, n.Size, n.Modified, Join(_path, n.Name)));
        Items.Clear();
        foreach (var i in items) Items.Add(i);
        OnPropertyChanged(nameof(CanGoUp));
    }

    private void RefreshSearch(string f)
    {
        Items.Clear();
        foreach (var (n, path) in _engine.Search(f))
        {
            var rel = path.TrimStart('\\');
            int i = rel.LastIndexOf('\\');
            Items.Add(new FileItem(n.Id, n.Name, n.Kind == NodeKind.Folder, n.Size, n.Modified, rel, "\\" + (i < 0 ? "" : rel[..i])));
        }
        OnPropertyChanged(nameof(CanGoUp));
    }

    public void Open(FileItem item)
    {
        if (!item.IsFolder) return;
        Filter = ""; CurrentPath = item.Path; Refresh();
    }

    public void NavigateTo(string path) { Filter = ""; CurrentPath = path.Trim('\\', '/'); Refresh(); }

    public void Up()
    {
        if (!CanGoUp) return;
        int i = _path.LastIndexOf('\\');
        CurrentPath = i < 0 ? "" : _path[..i];
        Filter = ""; Refresh();
    }

    private static readonly char[] BadChars = ['\\', '/', ':', '*', '?', '"', '<', '>', '|'];
    private static bool ValidName(string n) => !string.IsNullOrWhiteSpace(n) && n.IndexOfAny(BadChars) < 0;

    public void NewFolder(string name)
    {
        if (!ValidName(name)) { Status = Strings.FmBadName; return; }
        Run(() => _engine.CreateFolder(Join(_path, name)));
        Refresh();
    }

    private static string ParentOf(string path) { int i = path.LastIndexOf('\\'); return i < 0 ? "" : path[..i]; }

    public void Rename(FileItem item, string newName)
    {
        if (!ValidName(newName)) { Status = Strings.FmBadName; return; }
        Run(() => _engine.Rename(item.Path, Join(ParentOf(item.Path), newName)));
        Refresh();
    }

    /// <summary>Papka bo'lsa ichidagilari bilan (rekursiv).</summary>
    public void Delete(IEnumerable<FileItem> items)
    {
        foreach (var i in items.ToList()) Run(() => DeleteTree(i.Path));
        Refresh();
    }

    private void DeleteTree(string path)
    {
        var n = _engine.Stat(path);
        if (n is null) return;
        if (n.Kind == NodeKind.Folder) foreach (var c in _engine.List(path)) DeleteTree(Join(path, c.Name));
        _engine.Delete(path);
    }

    /// <summary>Mahalliy fayl/papkalarni joriy papkaga yuklaydi. Qaytadi: yuklangan fayllar soni.</summary>
    public async Task<int> UploadAsync(IEnumerable<string> localPaths, ConflictPolicy policy = ConflictPolicy.KeepBoth, CancellationToken ct = default)
    {
        IsBusy = true; int count = 0;
        try
        {
            foreach (var p in localPaths)
            {
                if (Directory.Exists(p)) count += await UploadDirAsync(p, _path, policy, ct);
                else if (File.Exists(p) && await UploadFileAsync(p, _path, policy, ct)) count++;
            }
            Status = Strings.FmUploaded(count);
        }
        catch (Exception e) when (e is not OperationCanceledException) { Status = Describe(e); }
        finally { IsBusy = false; Refresh(); }
        return count;
    }

    private async Task<int> UploadDirAsync(string localDir, string targetParent, ConflictPolicy policy, CancellationToken ct)
    {
        string name = Path.GetFileName(localDir.TrimEnd('\\', '/'));
        string target = Join(targetParent, name);
        if (_engine.Stat(target) is not { Kind: NodeKind.Folder })
        {
            if (_engine.Stat(target) is not null) target = Join(targetParent, UniqueName(targetParent, name));
            _engine.CreateFolder(target);
        }
        int n = 0;
        foreach (var d in Directory.GetDirectories(localDir)) n += await UploadDirAsync(d, target, policy, ct);
        foreach (var f in Directory.GetFiles(localDir)) if (await UploadFileAsync(f, target, policy, ct)) n++;
        return n;
    }

    private async Task<bool> UploadFileAsync(string local, string parent, ConflictPolicy policy, CancellationToken ct)
    {
        string name = Path.GetFileName(local), target = Join(parent, name);
        var existing = _engine.Stat(target);
        Node node;
        if (existing is null) node = _engine.CreateFile(target);
        else if (existing.Kind == NodeKind.Folder) { target = Join(parent, UniqueName(parent, name)); node = _engine.CreateFile(target); }
        else switch (policy)
        {
            case ConflictPolicy.Skip: return false;
            case ConflictPolicy.Overwrite: node = existing; break;
            default: target = Join(parent, UniqueName(parent, name)); node = _engine.CreateFile(target); break;
        }
        try
        {
            await _engine.PrepareWriteAsync(node.Id, truncate: true, ct);
            await using var fs = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, Buf, useAsync: true);
            var buf = new byte[Buf]; long off = 0; int r;
            while ((r = await fs.ReadAsync(buf, ct)) > 0) { _engine.Write(node.Id, off, buf.AsSpan(0, r)); off += r; }
            await _engine.FlushAsync(node.Id, ct);
            return true;
        }
        catch when (existing is null) { try { _engine.Delete(target); } catch (Exception) { } throw; }
    }

    /// <summary>Tanlanganlarni mahalliy papkaga yuklab oladi (papkalar rekursiv). Qaytadi: fayllar soni.</summary>
    public async Task<int> DownloadAsync(IEnumerable<FileItem> items, string destDir, CancellationToken ct = default)
    {
        IsBusy = true; int count = 0;
        try
        {
            foreach (var i in items) count += await DownloadNodeAsync(i.Path, i.Name, destDir, ct);
            Status = Strings.FmDownloaded(count);
        }
        catch (Exception e) when (e is not OperationCanceledException) { Status = Describe(e); }
        finally { IsBusy = false; }
        return count;
    }

    private async Task<int> DownloadNodeAsync(string path, string name, string destDir, CancellationToken ct)
    {
        var n = _engine.Stat(path) ?? throw new FileNotFoundException(path);
        string safe = Sanitize(name);
        if (n.Kind == NodeKind.Folder)
        {
            string dir = Path.Combine(destDir, safe); Directory.CreateDirectory(dir);
            int c = 0;
            foreach (var ch in _engine.List(path)) c += await DownloadNodeAsync(Join(path, ch.Name), ch.Name, dir, ct);
            return c;
        }
        string target = Path.Combine(destDir, safe);
        for (int k = 1; File.Exists(target); k++) target = Path.Combine(destDir, AddSuffix(safe, k)); // mavjudni ustiga yozmaymiz
        string tmp = target + ".part";
        try
        {
            await using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, Buf, useAsync: true))
            {
                var buf = new byte[Buf]; long off = 0;
                while (off < n.Size)
                {
                    int got = await _engine.ReadAsync(n.Id, off, buf.AsMemory(0, (int)Math.Min(Buf, n.Size - off)), ct);
                    if (got <= 0) throw new IOException("Fayl kutilganidan qisqa.");
                    await fs.WriteAsync(buf.AsMemory(0, got), ct); off += got;
                }
            }
            File.Move(tmp, target);
            File.SetLastWriteTimeUtc(target, n.Modified.UtcDateTime);
        }
        catch { try { File.Delete(tmp); } catch (IOException) { } throw; }
        return 1;
    }

    // ---------- yordamchilar ----------
    private void Run(Action a)
    {
        try { a(); Status = null; }
        catch (Exception e) when (e is not OutOfMemoryException) { Status = Describe(e); }
    }

    private string UniqueName(string parent, string name)
    {
        for (int k = 1; ; k++) { var c = AddSuffix(name, k); if (_engine.Stat(Join(parent, c)) is null) return c; }
    }

    internal static string AddSuffix(string name, int k)
    {
        string ext = Path.GetExtension(name);
        return $"{name[..^ext.Length]} ({k}){ext}";
    }

    private static string Sanitize(string name)
    {
        var bad = Path.GetInvalidFileNameChars();
        var s = new string(name.Select(c => bad.Contains(c) ? '_' : c).ToArray());
        return s.Length == 0 ? "_" : s;
    }

    internal static string Join(string a, string b) => a.Length == 0 ? b : a + "\\" + b;

    public static string FormatSize(long bytes)
    {
        string[] u = ["B", "KB", "MB", "GB", "TB"]; double v = bytes; int i = 0;
        while (v >= 1024 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{bytes} B" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{v:0.#} {u[i]}");
    }

    private static string Describe(Exception e) => e switch
    {
        TgDisk.Core.Metadata.NameCollisionException => Strings.FmNameTaken,
        TgDisk.Core.Metadata.FolderNotEmptyException => Strings.FmFolderNotEmpty,
        ArgumentException => Strings.FmBadName,
        _ => TgDisk.Infrastructure.LogRedactor.Redact(e.Message),
    };
}
