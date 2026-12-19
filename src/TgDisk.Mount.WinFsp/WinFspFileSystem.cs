using Fsp;
using Fsp.Interop;
using System.Runtime.InteropServices;
using TgDisk.Mount;
using FileInfo = Fsp.Interop.FileInfo;

namespace TgDisk.Mount.WinFsp;

/// <summary>WinFsp callback'lari → <see cref="DriveFileSystem"/>. Faqat tur o'zgartirish; semantika DriveFileSystem'da.</summary>
internal sealed class WinFspFileSystem(DriveFileSystem fs, MountOptions options, Action<string>? log) : FileSystemBase
{
    public override int ExceptionHandler(Exception ex)
    {
        log?.Invoke($"WinFsp istisno: {ex.GetType().Name}: {ex.Message}");
        return STATUS_UNEXPECTED_IO_ERROR;
    }

    public override int Init(object host0)
    {
        var host = (FileSystemHost)host0;
        host.SectorSize = 4096;
        host.SectorsPerAllocationUnit = 1;
        host.MaxComponentLength = 255;
        host.FileInfoTimeout = 1000;
        host.CaseSensitiveSearch = false;
        host.CasePreservedNames = true;
        host.UnicodeOnDisk = true;
        host.PersistentAcls = false;
        host.PostCleanupWhenModifiedOnly = true;
        host.FileSystemName = "TgDisk";
        return STATUS_SUCCESS;
    }

    public override int GetVolumeInfo(out VolumeInfo volumeInfo)
    {
        var (total, free) = fs.Volume(options.TotalSizeBytes);
        volumeInfo = default;
        volumeInfo.TotalSize = total;
        volumeInfo.FreeSize = free;
        volumeInfo.SetVolumeLabel(options.VolumeLabel);
        return STATUS_SUCCESS;
    }

    public override int GetSecurityByName(string fileName, out uint fileAttributes, ref byte[] securityDescriptor) =>
        St(fs.GetAttributesByName(fileName, out fileAttributes));

    public override int Open(string fileName, uint createOptions, uint grantedAccess,
        out object fileNode, out object fileDesc, out FileInfo fileInfo, out string normalizedName)
    {
        var intent = (createOptions & FILE_DIRECTORY_FILE) != 0 ? OpenIntent.DirectoryOnly
                   : (createOptions & FILE_NON_DIRECTORY_FILE) != 0 ? OpenIntent.FileOnly : OpenIntent.Any;
        var s = fs.Open(fileName, intent, out var h, out var info);
        return Out(s, h, info, out fileNode, out fileDesc, out fileInfo, out normalizedName);
    }

    public override int Create(string fileName, uint createOptions, uint grantedAccess, uint fileAttributes,
        byte[] securityDescriptor, ulong allocationSize, out object fileNode, out object fileDesc,
        out FileInfo fileInfo, out string normalizedName)
    {
        var s = fs.Create(fileName, (createOptions & FILE_DIRECTORY_FILE) != 0, fileAttributes, out var h, out var info);
        return Out(s, h, info, out fileNode, out fileDesc, out fileInfo, out normalizedName);
    }

    private static int Out(FsStatus s, FsHandle? h, FsInfo info, out object node, out object desc, out FileInfo fi, out string name)
    {
        node = h!; desc = null!; name = null!; fi = default;
        if (s != FsStatus.Success) return St(s);
        fi = ToFileInfo(info);
        return STATUS_SUCCESS;
    }

    public override int Overwrite(object fileNode, object fileDesc, uint fileAttributes, bool replaceFileAttributes,
        ulong allocationSize, out FileInfo fileInfo)
    {
        var s = fs.Overwrite((FsHandle)fileNode, fileAttributes, replaceFileAttributes, out var info);
        fileInfo = ToFileInfo(info);
        return St(s);
    }

    public override void Cleanup(object fileNode, object fileDesc, string fileName, uint flags) =>
        fs.Cleanup((FsHandle)fileNode, fileName, (flags & CleanupDelete) != 0);

    public override void Close(object fileNode, object fileDesc) { }

    // WinFsp o'z oqimlarida chaqiradi (.NET thread pool emas), shuning uchun bloklash deadlock bermaydi.
    // TODO (Windows'da sinab): STATUS_PENDING + SendReadResponse bilan to'liq asinxron variant.
    public override int Read(object fileNode, object fileDesc, IntPtr buffer, ulong offset, uint length, out uint bytesTransferred)
    {
        bytesTransferred = 0;
        var managed = new byte[length];
        var (s, n) = fs.ReadAsync((FsHandle)fileNode, (long)offset, managed).GetAwaiter().GetResult();
        if (s != FsStatus.Success) return St(s);
        Marshal.Copy(managed, 0, buffer, n);
        bytesTransferred = (uint)n;
        return STATUS_SUCCESS;
    }

    public override int Write(object fileNode, object fileDesc, IntPtr buffer, ulong offset, uint length,
        bool writeToEndOfFile, bool constrainedIo, out uint bytesTransferred, out FileInfo fileInfo)
    {
        var managed = new byte[length];
        Marshal.Copy(buffer, managed, 0, (int)length);
        var s = fs.Write((FsHandle)fileNode, (long)offset, managed, writeToEndOfFile, constrainedIo, out int written, out var info);
        bytesTransferred = (uint)written;
        fileInfo = ToFileInfo(info);
        return St(s);
    }

    public override int Flush(object fileNode, object fileDesc, out FileInfo fileInfo)
    {
        fileInfo = default;
        if (fileNode is not FsHandle h) return STATUS_SUCCESS; // butun tom flush
        fs.Flush(h);
        var s = fs.GetInfo(h, out var info);
        fileInfo = ToFileInfo(info);
        return St(s);
    }

    public override int GetFileInfo(object fileNode, object fileDesc, out FileInfo fileInfo)
    {
        var s = fs.GetInfo((FsHandle)fileNode, out var info);
        fileInfo = ToFileInfo(info);
        return St(s);
    }

    public override int SetBasicInfo(object fileNode, object fileDesc, uint fileAttributes, ulong creationTime,
        ulong lastAccessTime, ulong lastWriteTime, ulong changeTime, out FileInfo fileInfo)
    {
        var s = fs.SetBasicInfo((FsHandle)fileNode, fileAttributes, lastWriteTime, out var info);
        fileInfo = ToFileInfo(info);
        return St(s);
    }

    public override int SetFileSize(object fileNode, object fileDesc, ulong newSize, bool setAllocationSize, out FileInfo fileInfo)
    {
        var s = fs.SetFileSize((FsHandle)fileNode, (long)newSize, setAllocationSize, out var info);
        fileInfo = ToFileInfo(info);
        return St(s);
    }

    public override int CanDelete(object fileNode, object fileDesc, string fileName) =>
        St(fs.CanDelete((FsHandle)fileNode, fileName));

    public override int Rename(object fileNode, object fileDesc, string fileName, string newFileName, bool replaceIfExists) =>
        St(fs.Rename((FsHandle)fileNode, fileName, newFileName, replaceIfExists));

    public override int GetSecurity(object fileNode, object fileDesc, ref byte[] securityDescriptor) => STATUS_SUCCESS;
    public override int SetSecurity(object fileNode, object fileDesc, System.Security.AccessControl.AccessControlSections sections, byte[] securityDescriptor) => STATUS_SUCCESS;

    public override void ReadDirectoryEntries(object fileNode, object fileDesc, string pattern, string marker,
        ref object context, Func<string, FileInfo, bool> addFileInfo)
    {
        // Bufer to'lsa AddFileInfo false qaytaradi; keyingi chaqiruv marker (oxirgi qo'shilgan nom) bilan keladi.
        if (fs.ReadDirectory((FsHandle)fileNode, marker, out var entries) != FsStatus.Success) return;
        foreach (var e in entries)
            if (!addFileInfo(e.Name, ToFileInfo(e.Info))) return;
    }

    // ---------- tur o'zgartirish ----------
    internal static FileInfo ToFileInfo(FsInfo i) => new()
    {
        FileAttributes = i.Attributes, ReparseTag = 0, AllocationSize = i.AllocationSize, FileSize = i.Size,
        CreationTime = i.Created, LastAccessTime = i.Accessed, LastWriteTime = i.Written, ChangeTime = i.Changed,
        IndexNumber = i.IndexNumber, HardLinks = 0,
    };

    internal static int St(FsStatus s) => s switch
    {
        FsStatus.Success => STATUS_SUCCESS,
        FsStatus.NotFound => STATUS_OBJECT_NAME_NOT_FOUND,
        FsStatus.PathNotFound => STATUS_OBJECT_PATH_NOT_FOUND,
        FsStatus.Collision => STATUS_OBJECT_NAME_COLLISION,
        FsStatus.NotEmpty => STATUS_DIRECTORY_NOT_EMPTY,
        FsStatus.NotADirectory => STATUS_NOT_A_DIRECTORY,
        FsStatus.IsADirectory => STATUS_FILE_IS_A_DIRECTORY,
        FsStatus.AccessDenied => STATUS_ACCESS_DENIED,
        FsStatus.EndOfFile => STATUS_END_OF_FILE,
        FsStatus.InvalidParameter => STATUS_INVALID_PARAMETER,
        FsStatus.DataError => STATUS_DATA_ERROR,
        FsStatus.DiskFull => STATUS_DISK_FULL,
        FsStatus.NameInvalid => STATUS_OBJECT_NAME_INVALID,
        FsStatus.Sharing => STATUS_SHARING_VIOLATION,
        _ => STATUS_UNEXPECTED_IO_ERROR,
    };
}
