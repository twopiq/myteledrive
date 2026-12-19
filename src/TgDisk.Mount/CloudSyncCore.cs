using TgDisk.Core.Models;
using TgDisk.Engine;

namespace TgDisk.Mount;

/// <summary>Cloud Files placeholder tavsifi (platformadan mustaqil).</summary>
public sealed record PlaceholderSpec(string Name, string Path, bool IsDirectory, long Size,
    DateTimeOffset Created, DateTimeOffset Modified, FileAttributes Attributes);

/// <summary>
/// Cloud Files (cldapi) hostining Windows'ga bog'liq bo'lmagan mantiqi: placeholder ro'yxati, so'ralgan oraliqni
/// dvigateldan o'qish (hydration) va mahalliy o'zgarishlarni dvigatelga o'tkazish. Linux'da to'liq testlanadi.
/// </summary>
public sealed class CloudSyncCore(DriveEngine engine)
{
    public const int HydrateChunk = 1 << 20;

    /// <summary>Sinxron ildizdagi to'liq mahalliy yo'ldan dvigatel yo'liga ("" = ildiz). Ildizdan tashqari bo'lsa null.</summary>
    public static string? ToEnginePath(string root, string fullPath)
    {
        var r = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var f = Path.GetFullPath(fullPath);
        if (string.Equals(f, r, StringComparison.OrdinalIgnoreCase)) return "";
        if (!f.StartsWith(r + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return null;
        return f[(r.Length + 1)..].Replace('/', '\\');
    }

    public IReadOnlyList<PlaceholderSpec> Children(string path) =>
        engine.List(path).Select(n => new PlaceholderSpec(n.Name, Join(path, n.Name), n.Kind == NodeKind.Folder,
            n.Kind == NodeKind.Folder ? 0 : n.Size, n.Created, n.Modified,
            n.Kind == NodeKind.Folder ? FileAttributes.Directory : (n.Attributes & ~FileAttributes.Directory) | FileAttributes.Normal)).ToList();

    public static string Join(string parent, string name) => parent.Length == 0 ? name : parent + "\\" + name;

    /// <summary>[offset, offset+length) oraliqni (fayl oxirigacha qisqartirib) bo'laklab sink'ga beradi. Qaytadi: berilgan bayt soni.</summary>
    public async Task<long> HydrateAsync(string path, long offset, long length,
        Func<ReadOnlyMemory<byte>, long, CancellationToken, Task> sink, CancellationToken ct = default)
    {
        var node = engine.Stat(path);
        if (node is null || node.Kind == NodeKind.Folder) throw new FileNotFoundException(path);
        long end = Math.Min(offset + length, node.Size), pos = offset;
        var buf = new byte[HydrateChunk];
        while (pos < end)
        {
            int want = (int)Math.Min(buf.Length, end - pos);
            int got = await engine.ReadAsync(node.Id, pos, buf.AsMemory(0, want), ct).ConfigureAwait(false);
            if (got <= 0) throw new IOException("Telegramdan o'qib bo'lmadi.");
            await sink(buf.AsMemory(0, got), pos, ct).ConfigureAwait(false);
            pos += got;
        }
        return pos - offset;
    }

    /// <summary>Mahalliy to'liq faylni dvigatelga yuklaydi (yo'q bo'lsa yaratadi, bo'lsa ustidan yozadi).</summary>
    public async Task ImportFileAsync(string path, Stream content, CancellationToken ct = default)
    {
        var existing = engine.Stat(path);
        if (existing?.Kind == NodeKind.Folder) throw new IOException("Papka o'rnida fayl.");
        bool created = existing is null;
        var node = existing ?? engine.CreateFile(path);
        try
        {
            await engine.PrepareWriteAsync(node.Id, truncate: true, ct).ConfigureAwait(false);
            var buf = new byte[HydrateChunk]; long off = 0; int r;
            while ((r = await content.ReadAsync(buf, ct).ConfigureAwait(false)) > 0) { engine.Write(node.Id, off, buf.AsSpan(0, r)); off += r; }
            await engine.FlushAsync(node.Id, ct).ConfigureAwait(false);
        }
        catch when (created) { try { engine.Delete(path); } catch (Exception) { } throw; }
    }

    public Node? Find(string path) => engine.Stat(path);

    public void SetModified(string path, DateTime utc)
    {
        if (engine.Stat(path) is { } n) engine.SetAttributes(path, n.Attributes, new DateTimeOffset(utc, TimeSpan.Zero));
    }

    public void EnsureFolder(string path)
    {
        if (path.Length == 0) return;
        var n = engine.Stat(path);
        if (n is null) engine.CreateFolder(path);
        else if (n.Kind != NodeKind.Folder) throw new IOException("Fayl o'rnida papka.");
    }

    public void Delete(string path) { if (engine.Stat(path) is not null) engine.Delete(path); }

    public void Rename(string from, string to)
    {
        if (engine.Stat(from) is null) return;
        if (engine.Stat(to) is { Kind: NodeKind.File } && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase)) engine.Delete(to);
        engine.Rename(from, to);
    }
}
