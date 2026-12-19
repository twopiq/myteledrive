using Fsp;
using TgDisk.Mount;

namespace TgDisk.Mount.WinFsp;

public sealed class WinFspMountException(string message, int status) : Exception(message)
{
    public int Status { get; } = status;
}

/// <summary>Diskni WinFsp orqali ulaydi (disk harfi, masalan "T:"). Administrator huquqi talab qilinmaydi (drayver o'rnatilgan bo'lsa).</summary>
public sealed class WinFspDriveHost(Action<string>? log = null) : IVirtualDriveHost
{
    private FileSystemHost? _host;
    private DriveFileSystem? _fs;

    public MountCapabilities Capabilities { get; } = new(long.MaxValue, SupportsRandomWrite: true, "WinFsp");
    public bool IsMounted => _host is not null;

    public Task MountAsync(DriveFileSystem fs, MountOptions options, CancellationToken ct)
    {
        if (_host is not null) throw new InvalidOperationException("Disk allaqachon ulangan.");
        return Task.Run(() =>
        {
            var host = new FileSystemHost(new WinFspFileSystem(fs, options, log));
            var drive = options.DriveLetter.TrimEnd('\\');
            if (!drive.EndsWith(':')) drive += ':';
            int st = host.Preflight(drive);
            if (st < 0) { host.Dispose(); throw new WinFspMountException($"'{drive}' ulab bo'lmaydi (0x{st:X8}).", st); }
            st = host.MountEx(drive, 0, null, false, options.DebugLogFlags);
            if (st < 0) { host.Dispose(); throw new WinFspMountException($"Mount xatosi (0x{st:X8}).", st); }
            _host = host; _fs = fs;
            log?.Invoke($"Disk {drive} ulandi.");
        }, ct);
    }

    public async Task UnmountAsync(CancellationToken ct)
    {
        var host = _host; var fs = _fs;
        if (host is null) return;
        _host = null; _fs = null;
        if (fs is not null) await fs.FlushAllAsync().ConfigureAwait(false); // xavfsiz uzish: kutayotgan yuklashlar
        await Task.Run(() => { host.Unmount(); host.Dispose(); }, ct).ConfigureAwait(false);
        log?.Invoke("Disk uzildi.");
    }

    public async ValueTask DisposeAsync() => await UnmountAsync(CancellationToken.None).ConfigureAwait(false);
}
