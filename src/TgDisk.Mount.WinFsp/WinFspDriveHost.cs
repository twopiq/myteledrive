using System.Runtime.InteropServices;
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
    private string? _networkDrive; // "T:" — tarmoq diski sifatida ulangan bo'lsa

    public MountCapabilities Capabilities { get; } = new(long.MaxValue, SupportsRandomWrite: true, "WinFsp");
    public bool IsMounted => _host is not null;

    public Task MountAsync(DriveFileSystem fs, MountOptions options, CancellationToken ct)
    {
        if (_host is not null) throw new InvalidOperationException("Disk allaqachon ulangan.");
        return Task.Run(() =>
        {
            var drive = options.DriveLetter.TrimEnd('\\');
            if (!drive.EndsWith(':')) drive += ':';

            // 0) Administrator sifatida ishga tushirilgan bo'lsa: Mount Manager orqali global disk (`\\.\T:`) — GetFinalPathNameByHandle to'liq ishlaydi.
            if (IsAdministrator() && !string.Equals(Environment.GetEnvironmentVariable("TGDISK_MOUNT_STYLE"), "local", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var g = new FileSystemHost(new WinFspFileSystem(fs, options, log));
                    int gs = g.MountEx(@"\\.\" + drive, 0, null, false, options.DebugLogFlags);
                    if (gs >= 0) { _host = g; _fs = fs; log?.Invoke($"Disk {drive} ulandi (global rejim, administrator)."); return; }
                    g.Dispose(); log?.Invoke($"Global rejimda mount xatosi (0x{gs:X8}) — tarmoq rejimi sinab ko'riladi.");
                }
                catch (Exception e) { log?.Invoke($"Global rejim ishlamadi ({e.GetType().Name}: {e.Message})."); }
            }

            // 1) Tarmoq diski rejimi (standart): `\\tgdisk\drive` UNC + disk harfi. Mahalliy (DefineDosDevice) harf GetFinalPathNameByHandle'da
            //    1005 "fayl tizimi tanilmadi" beradi va Explorer .exe ni ishga tushira olmaydi; tarmoq diski bunday emas.
            //    TGDISK_MOUNT_STYLE=local — eski usul. Muvaffaqiyatsiz bo'lsa avtomatik eski usulga qaytiladi.
            if (!string.Equals(Environment.GetEnvironmentVariable("TGDISK_MOUNT_STYLE"), "local", StringComparison.OrdinalIgnoreCase))
            {
                try { if (TryMountNetwork(fs, options, drive)) return; }
                catch (Exception e) { log?.Invoke($"Tarmoq diski rejimi ishlamadi ({e.GetType().Name}: {e.Message}) — mahalliy rejimga o'tilmoqda."); }
            }

            var host = new FileSystemHost(new WinFspFileSystem(fs, options, log));
            int st = host.Preflight(drive);
            if (st < 0) { host.Dispose(); throw new WinFspMountException($"'{drive}' ulab bo'lmaydi (0x{st:X8}).", st); }
            st = host.MountEx(drive, 0, null, false, options.DebugLogFlags);
            if (st < 0) { host.Dispose(); throw new WinFspMountException($"Mount xatosi (0x{st:X8}).", st); }
            _host = host; _fs = fs;
            log?.Invoke($"Disk {drive} ulandi (mahalliy rejim: .exe ni to'g'ridan-to'g'ri ochish ishlamasligi mumkin).");
        }, ct);
    }

    private static bool IsAdministrator()
    {
        try { using var id = System.Security.Principal.WindowsIdentity.GetCurrent(); return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator); }
        catch { return false; }
    }

    private bool TryMountNetwork(DriveFileSystem fs, MountOptions options, string drive)
    {
        var unc = @"\\tgdisk\" + drive.TrimEnd(':').ToLowerInvariant();

        // A) UNC tarmoq tomi + WNet orqali disk harfi (net use T: \\tgdisk\t)
        var host = new FileSystemHost(new WinFspFileSystem(fs, options, log)) { Prefix = unc[1..] }; // WinFsp: "\server\share" (bitta oldingi '\')
        int st = host.MountEx(null, 0, null, false, options.DebugLogFlags);
        if (st >= 0)
        {
            int rc = WNet.Connect(drive, unc);
            if (rc == 0)
            {
                _host = host; _fs = fs; _networkDrive = drive;
                log?.Invoke($"Disk {drive} ulandi (tarmoq rejimi: {unc}).");
                return true;
            }
            log?.Invoke($"Tarmoq diskini {drive} ga ulab bo'lmadi (Win32 xato {rc}) — to'g'ridan-to'g'ri UNC harf rejimi sinab ko'riladi.");
            host.Unmount();
        }
        else log?.Invoke($"Tarmoq rejimida mount xatosi (0x{st:X8}).");
        host.Dispose();

        // B) WinFsp o'zi disk harfini UNC tomga bog'laydi (\\??\UNC\tgdisk\t): yo'l UNC bo'lgani uchun GetFinalPathNameByHandle ishlaydi
        host = new FileSystemHost(new WinFspFileSystem(fs, options, log)) { Prefix = unc[1..] };
        st = host.MountEx(drive, 0, null, false, options.DebugLogFlags);
        if (st < 0) { host.Dispose(); log?.Invoke($"UNC harf rejimida mount xatosi (0x{st:X8})."); return false; }
        _host = host; _fs = fs;
        log?.Invoke($"Disk {drive} ulandi (UNC harf rejimi: {unc}).");
        return true;
    }

    public async Task UnmountAsync(CancellationToken ct)
    {
        var host = _host; var fs = _fs;
        if (host is null) return;
        _host = null; _fs = null;
        if (fs is not null) await fs.FlushAllAsync().ConfigureAwait(false); // xavfsiz uzish: kutayotgan yuklashlar
        var net = _networkDrive; _networkDrive = null;
        await Task.Run(() => { if (net is not null) WNet.Disconnect(net); host.Unmount(); host.Dispose(); }, ct).ConfigureAwait(false);
        log?.Invoke("Disk uzildi.");
    }

    public async ValueTask DisposeAsync() => await UnmountAsync(CancellationToken.None).ConfigureAwait(false);
}

internal static class WNet
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NetResource
    {
        public int Scope, Type, DisplayType, Usage;
        public string? LocalName, RemoteName, Comment, Provider;
    }

    [DllImport("mpr.dll", CharSet = CharSet.Unicode)] private static extern int WNetAddConnection2W(ref NetResource r, string? password, string? user, int flags);
    [DllImport("mpr.dll", CharSet = CharSet.Unicode)] private static extern int WNetCancelConnection2W(string name, int flags, bool force);

    public static int Connect(string local, string remote)
    {
        var r = new NetResource { Type = 1 /* RESOURCETYPE_DISK */, LocalName = local, RemoteName = remote };
        return WNetAddConnection2W(ref r, null, null, 0);
    }

    public static int Disconnect(string local) => WNetCancelConnection2W(local, 0, true);
}
