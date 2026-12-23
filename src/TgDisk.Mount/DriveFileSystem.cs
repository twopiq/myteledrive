using System.Security.Cryptography;
using TgDisk.Core.Metadata;
using TgDisk.Core.Models;
using TgDisk.Engine;
using TgDisk.Telegram;

namespace TgDisk.Mount;

/// <summary>
/// Fayl tizimi semantikasi (Windows/WinFsp'ga bog'liq emas): yo'llar, handle'lar, NTSTATUS'ga mos holatlar.
/// WinFsp shimi faqat tur o'zgartirishni qiladi, shuning uchun bu sinf Linux'da ham to'liq testlanadi.
/// </summary>
public sealed class DriveFileSystem : IDisposable
{
    private const ulong FileTimeEpochTicks = 504911232000000000UL; // 1601-01-01 UTC, .NET ticks
    private const uint AttrDirectory = 0x10, AttrNormal = 0x80, AttrArchive = 0x20;

    private readonly DriveEngine _engine;
    private readonly FlushScheduler _flusher;
    private readonly Action<string>? _log;

    public DriveFileSystem(DriveEngine engine, TimeSpan? flushDelay = null, Action<string>? log = null)
    {
        _engine = engine; _log = log;
        _flusher = new FlushScheduler(flushDelay ?? TimeSpan.FromSeconds(5),
            id => _engine.FlushAsync(id), (id, e) => _log?.Invoke($"Yuklash xatosi ({id:N}): {e.GetType().Name}: {e.Message}"));
    }

    /// <summary>Dvigatel (WebDAV kabi boshqa hostlar to'g'ridan-to'g'ri ishlatadi).</summary>
    public DriveEngine Engine => _engine;

    public int PendingFlushes => _flusher.Pending;
    public Task FlushAllAsync() => _flusher.FlushAllAsync();

    // ---------------- ochish / yaratish ----------------

    public FsStatus Open(string path, OpenIntent intent, out FsHandle? handle, out FsInfo info)
    {
        handle = null; info = default;
        var n = _engine.Stat(path);
        if (n is null) return IsParentMissing(path) ? FsStatus.PathNotFound : FsStatus.NotFound;
        if (intent == OpenIntent.DirectoryOnly && n.Kind != NodeKind.Folder) return FsStatus.NotADirectory;
        if (intent == OpenIntent.FileOnly && n.Kind == NodeKind.Folder) return FsStatus.IsADirectory;
        handle = new FsHandle(n.Id, n.Kind == NodeKind.Folder, path);
        info = ToInfo(n);
        return FsStatus.Success;
    }

    public FsStatus Create(string path, bool directory, uint attributes, out FsHandle? handle, out FsInfo info)
    {
        handle = null; info = default;
        try
        {
            if (_engine.Stat(path) is not null) return FsStatus.Collision;
            var n = directory ? _engine.CreateFolder(path) : _engine.CreateFile(path);
            handle = new FsHandle(n.Id, directory, path) { Prepared = !directory, Modified = !directory };
            info = ToInfo(_engine.Get(n.Id) ?? n);
            return FsStatus.Success;
        }
        catch (Exception e) { return Map(e); }
    }

    private bool IsParentMissing(string path)
    {
        var parts = path.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1 && _engine.Stat(string.Join('\\', parts[..^1])) is not { Kind: NodeKind.Folder };
    }

    // ---------------- o'qish / yozish ----------------

    public async Task<(FsStatus Status, int Bytes)> ReadAsync(FsHandle h, long offset, Memory<byte> dest, CancellationToken ct = default)
    {
        if (h.IsDirectory) return (FsStatus.IsADirectory, 0);
        try
        {
            var n = _engine.Get(h.NodeId);
            if (n is null) return (FsStatus.NotFound, 0);
            if (offset >= n.Size) return (FsStatus.EndOfFile, 0);
            int got = await _engine.ReadAsync(h.NodeId, offset, dest, ct).ConfigureAwait(false);
            return got > 0 ? (FsStatus.Success, got) : (FsStatus.EndOfFile, 0);
        }
        catch (Exception e)
        {
            _log?.Invoke($"O'qish xatosi (tugun {h.NodeId:N}, offset {offset}, {dest.Length} bayt): {e.GetType().Name}: {e.Message}");
            return (Map(e), 0);
        }
    }

    public FsStatus Write(FsHandle h, long offset, ReadOnlySpan<byte> data, bool writeToEnd, bool constrained,
        out int written, out FsInfo info)
    {
        written = 0; info = default;
        if (h.IsDirectory) return FsStatus.IsADirectory;
        try
        {
            EnsurePrepared(h, truncate: false);
            long size = _engine.Get(h.NodeId)!.Size;
            if (constrained)
            {
                if (offset >= size) { info = ToInfo(_engine.Get(h.NodeId)!); return FsStatus.Success; }
                data = data[..(int)Math.Min(data.Length, size - offset)];
            }
            if (writeToEnd) offset = size;
            WriteWithRetry(h, offset, data);
            h.Modified = true;
            written = data.Length;
            info = ToInfo(_engine.Get(h.NodeId)!);
            return FsStatus.Success;
        }
        catch (Exception e) { return Map(e); }
    }

    public FsStatus SetFileSize(FsHandle h, long newSize, bool allocationOnly, out FsInfo info)
    {
        info = default;
        if (h.IsDirectory) return FsStatus.IsADirectory;
        try
        {
            EnsurePrepared(h, truncate: false);
            long size = _engine.Get(h.NodeId)!.Size;
            if (!allocationOnly || newSize < size)
            {
                RetryNotPrepared(h, () => _engine.Truncate(h.NodeId, newSize));
                h.Modified = true;
            }
            info = ToInfo(_engine.Get(h.NodeId)!);
            return FsStatus.Success;
        }
        catch (Exception e) { return Map(e); }
    }

    /// <summary>Mavjud faylni qayta yozish (CREATE_ALWAYS / TRUNCATE_EXISTING).</summary>
    public FsStatus Overwrite(FsHandle h, uint attributes, bool replaceAttributes, out FsInfo info)
    {
        info = default;
        if (h.IsDirectory) return FsStatus.IsADirectory;
        try
        {
            EnsurePrepared(h, truncate: true);
            RetryNotPrepared(h, () => _engine.Truncate(h.NodeId, 0));
            h.Modified = true;
            info = ToInfo(_engine.Get(h.NodeId)!);
            return FsStatus.Success;
        }
        catch (Exception e) { return Map(e); }
    }

    private void EnsurePrepared(FsHandle h, bool truncate)
    {
        if (h.Prepared && !truncate) return;
        _engine.PrepareWriteAsync(h.NodeId, truncate).GetAwaiter().GetResult();
        h.Prepared = true;
    }

    /// <summary>Staging yuklanib yopilgan bo'lsa (yuklash paytida kelgan yozuv) — qayta ochib, bir marta takrorlaydi.</summary>
    private void RetryNotPrepared(FsHandle h, Action op)
    {
        try { op(); }
        catch (NotPreparedException)
        {
            _engine.PrepareWriteAsync(h.NodeId, truncate: false).GetAwaiter().GetResult();
            op();
        }
    }

    private void WriteWithRetry(FsHandle h, long offset, ReadOnlySpan<byte> data)
    {
        try { _engine.Write(h.NodeId, offset, data); }
        catch (NotPreparedException)
        {
            _engine.PrepareWriteAsync(h.NodeId, truncate: false).GetAwaiter().GetResult();
            _engine.Write(h.NodeId, offset, data);
        }
    }

    // ---------------- metadata ----------------

    public FsStatus GetInfo(FsHandle h, out FsInfo info)
    {
        info = default;
        var n = _engine.Get(h.NodeId);
        if (n is null) return FsStatus.NotFound;
        info = ToInfo(n);
        return FsStatus.Success;
    }

    public FsStatus GetAttributesByName(string path, out uint attributes)
    {
        attributes = 0;
        var n = _engine.Stat(path);
        if (n is null) return IsParentMissing(path) ? FsStatus.PathNotFound : FsStatus.NotFound;
        attributes = ToInfo(n).Attributes;
        return FsStatus.Success;
    }

    /// <summary>attributes=uint.MaxValue yoki 0 — o'zgarmaydi; writeTime=0 — o'zgarmaydi.</summary>
    public FsStatus SetBasicInfo(FsHandle h, uint attributes, ulong writeTime, out FsInfo info)
    {
        info = default;
        try
        {
            var n = _engine.Get(h.NodeId) ?? throw new FileNotFoundException();
            var attrs = (attributes == uint.MaxValue || attributes == 0)
                ? n.Attributes
                : (FileAttributes)((attributes & ~AttrDirectory) | (uint)(n.Attributes & FileAttributes.Directory));
            DateTimeOffset? modified = writeTime is 0 or ulong.MaxValue ? null : FromFileTime(writeTime);
            _engine.SetAttributes(h.Path, attrs, modified);
            info = ToInfo(_engine.Get(h.NodeId)!);
            return FsStatus.Success;
        }
        catch (Exception e) { return Map(e); }
    }

    // ---------------- o'chirish / nomlash ----------------

    public FsStatus CanDelete(FsHandle h, string path)
    {
        var n = _engine.Stat(path);
        if (n is null) return FsStatus.NotFound;
        if (n.Kind == NodeKind.Folder && _engine.List(path).Count > 0) return FsStatus.NotEmpty;
        return FsStatus.Success;
    }

    public FsStatus Rename(FsHandle h, string from, string to, bool replaceIfExists)
    {
        try
        {
            var target = _engine.Stat(to);
            if (target is not null && !string.Equals(from, to, StringComparison.OrdinalIgnoreCase))
            {
                if (!replaceIfExists) return FsStatus.Collision;
                if (target.Kind == NodeKind.Folder) return FsStatus.AccessDenied;
                _engine.Delete(to); // Office "atomic save": temp -> asl fayl ustiga rename
            }
            _engine.Rename(from, to);
            h.Path = to;
            return FsStatus.Success;
        }
        catch (Exception e) { return Map(e); }
    }

    /// <summary>Handle yopilganda (oxirgi CloseHandle): o'chirish yoki kechiktirilgan yuklash.</summary>
    public void Cleanup(FsHandle h, string path, bool delete)
    {
        try
        {
            if (delete)
            {
                _engine.Delete(path);
                return;
            }
            if (h.Modified && !h.IsDirectory)
            {
                h.Modified = false;
                _flusher.Schedule(h.NodeId);
            }
        }
        catch (Exception e) { _log?.Invoke($"Cleanup xatosi: {e.Message}"); }
    }

    public void Flush(FsHandle h)
    {
        if (h.Modified && !h.IsDirectory) { h.Modified = false; _flusher.Schedule(h.NodeId); }
    }

    // ---------------- papka ro'yxati ----------------

    /// <summary>marker — oxirgi qaytarilgan nom (shundan keyingilar). "." va ".." ildizdan tashqarida birinchi.</summary>
    public FsStatus ReadDirectory(FsHandle h, string? marker, out List<DirEntry> entries)
    {
        entries = [];
        if (!h.IsDirectory) return FsStatus.NotADirectory;
        try
        {
            var self = _engine.Get(h.NodeId);
            if (self is null) return FsStatus.NotFound;
            var all = new List<DirEntry>();
            bool isRoot = self.Id == Node.RootId;
            if (!isRoot)
            {
                all.Add(new DirEntry(".", ToInfo(self)));
                var parent = _engine.Get(self.ParentId) ?? self;
                all.Add(new DirEntry("..", ToInfo(parent)));
            }
            all.AddRange(_engine.List(h.Path).Select(c => new DirEntry(c.Name, ToInfo(c))));
            if (string.IsNullOrEmpty(marker)) _engine.PrefetchFolderHeads(h.Path); // ro'yxat birinchi marta ochilganda (keyingi sahifalarda emas)
            int start = 0;
            if (!string.IsNullOrEmpty(marker))
            {
                int i = all.FindIndex(e => string.Equals(e.Name, marker, StringComparison.OrdinalIgnoreCase));
                start = i >= 0 ? i + 1 : all.Count(e => string.Compare(e.Name, marker, StringComparison.OrdinalIgnoreCase) <= 0);
            }
            entries = all.Skip(start).ToList();
            return FsStatus.Success;
        }
        catch (Exception e) { return Map(e); }
    }

    public (ulong Total, ulong Free) Volume(long totalBytes) => ((ulong)totalBytes, (ulong)totalBytes);

    // ---------------- yordamchilar ----------------

    internal static FsInfo ToInfo(Node n)
    {
        bool dir = n.Kind == NodeKind.Folder;
        uint attrs = (uint)n.Attributes;
        if (dir) attrs |= AttrDirectory; else attrs &= ~AttrDirectory;
        if ((attrs & ~(AttrNormal)) != 0) attrs &= ~AttrNormal;
        if (attrs == 0) attrs = AttrNormal;
        ulong size = dir ? 0 : (ulong)n.Size;
        ulong alloc = (size + 4095) / 4096 * 4096;
        ulong created = ToFileTime(n.Created), written = ToFileTime(n.Modified);
        return new FsInfo(attrs, size, alloc, created, written, written, written, (ulong)(n.Id.GetHashCode() & 0x7FFFFFFF) + 1);
    }

    public static ulong ToFileTime(DateTimeOffset t) => (ulong)t.UtcTicks - FileTimeEpochTicks;
    public static DateTimeOffset FromFileTime(ulong ft) => new((long)(ft + FileTimeEpochTicks), TimeSpan.Zero);

    internal static FsStatus Map(Exception e) => e switch
    {
        FileNotFoundException => FsStatus.NotFound,
        DirectoryNotFoundException => FsStatus.PathNotFound,
        ArgumentException => FsStatus.NameInvalid,
        CryptographicException => FsStatus.DataError,
        UnauthorizedAccessException => FsStatus.AccessDenied,
        NotPreparedException => FsStatus.IoError,
        InvalidOperationException => FsStatus.AccessDenied,
        NameCollisionException => FsStatus.Collision,
        FolderNotEmptyException => FsStatus.NotEmpty,
        IOException io when io.HResult == unchecked((int)0x80070070) => FsStatus.DiskFull,
        TelegramFloodException or TelegramTransientException => FsStatus.IoError,
        _ => FsStatus.IoError,
    };

    public void Dispose() => _flusher.Dispose();
}
