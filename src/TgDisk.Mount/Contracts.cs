using TgDisk.Telegram;

namespace TgDisk.Mount;

public sealed record MountCapabilities(long MaxFileSize, bool SupportsRandomWrite, string Kind);

public sealed record MountOptions(string DriveLetter, string VolumeLabel = "TgDisk", long TotalSizeBytes = 1L << 40,
    uint DebugLogFlags = 0, string? RootDir = null);

/// <summary>Virtual disk hosti (WinFsp, kelajakda Cloud Files / ichki menejer).</summary>
public interface IVirtualDriveHost : IAsyncDisposable
{
    MountCapabilities Capabilities { get; }
    bool IsMounted { get; }
    /// <summary>Zaxira rejimlarda foydalanuvchiga ko'rsatiladigan manzil (masalan WebDAV URL); disk harfiga ulangan bo'lsa null.</summary>
    string? AccessInfo => null;
    Task MountAsync(DriveFileSystem fs, MountOptions options, CancellationToken ct);
    Task UnmountAsync(CancellationToken ct);
}

public enum FsStatus
{
    Success, NotFound, PathNotFound, Collision, NotEmpty, NotADirectory, IsADirectory,
    AccessDenied, EndOfFile, InvalidParameter, DataError, IoError, DiskFull, NameInvalid, Sharing,
}

public enum OpenIntent { Any, DirectoryOnly, FileOnly }

/// <summary>Vaqtlar Windows FILETIME (100 ns, 1601-yildan) formatida.</summary>
public readonly record struct FsInfo(uint Attributes, ulong Size, ulong AllocationSize,
    ulong Created, ulong Accessed, ulong Written, ulong Changed, ulong IndexNumber);

public sealed class FsHandle(Guid nodeId, bool isDirectory, string path)
{
    public Guid NodeId { get; } = nodeId;
    public bool IsDirectory { get; } = isDirectory;
    public string Path { get; set; } = path;
    public bool Modified { get; internal set; }
    internal bool Prepared;
}

public sealed record DirEntry(string Name, FsInfo Info);
