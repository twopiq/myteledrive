using System.Diagnostics;

namespace TgDisk.Mount.WebDav;

/// <summary>Disk harfiga xaritalash (Windows: net use). Testlarda almashtiriladi.</summary>
public interface IDriveMapper
{
    Task<bool> MapAsync(string driveLetter, Uri url, CancellationToken ct);
    Task UnmapAsync(string driveLetter, CancellationToken ct);
}

/// <summary>Windows'da `net use T: http://127.0.0.1:port/token/ /persistent:no` — administrator huquqi shart emas (WebClient xizmati kerak).</summary>
public sealed class NetUseMapper : IDriveMapper
{
    public Task<bool> MapAsync(string driveLetter, Uri url, CancellationToken ct) =>
        OperatingSystem.IsWindows() ? RunAsync($"use {driveLetter} \"{url}\" /persistent:no", ct) : Task.FromResult(false);

    public async Task UnmapAsync(string driveLetter, CancellationToken ct)
    {
        if (OperatingSystem.IsWindows()) await RunAsync($"use {driveLetter} /delete /y", ct).ConfigureAwait(false);
    }

    private static async Task<bool> RunAsync(string args, CancellationToken ct)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("net", args) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true })!;
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            return p.ExitCode == 0;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
    }
}

/// <summary>
/// Zaxira disk hosti: WinFsp bo'lmaganda ichki WebDAV serveri. Xaritalash muvaffaqiyatsiz bo'lsa ham server ishlaydi
/// (foydalanuvchi URL'ni Explorer'da "Tarmoq joyi" sifatida qo'shishi mumkin) — <see cref="Url"/> orqali olinadi.
/// </summary>
public sealed class WebDavDriveHost(Action<string>? log = null, IDriveMapper? mapper = null) : IVirtualDriveHost
{
    private readonly IDriveMapper _mapper = mapper ?? new NetUseMapper();
    private WebDavServer? _server;
    private string? _letter;

    // Windows WebDAV mijozi standart bo'yicha 50 MB dan katta fayllarni qabul qilmaydi (FileSizeLimitInBytes) — server cheklamaydi.
    public MountCapabilities Capabilities { get; } = new(long.MaxValue, false, "WebDAV");
    public bool IsMounted => _server is not null;
    public Uri? Url => _server?.BaseUri;
    public bool Mapped { get; private set; }
    public string? AccessInfo => Mapped ? null : Url?.ToString();

    public async Task MountAsync(DriveFileSystem fs, MountOptions options, CancellationToken ct)
    {
        _server = new WebDavServer(fs.Engine, options.TotalSizeBytes, log);
        _server.Start();
        _letter = options.DriveLetter;
        Mapped = await _mapper.MapAsync(options.DriveLetter, _server.BaseUri, ct).ConfigureAwait(false);
        log?.Invoke(Mapped ? $"WebDAV {options.DriveLetter} ga ulandi." : $"WebDAV ishlayapti, disk harfiga ulanmadi: {_server.BaseUri}");
    }

    public async Task UnmapAsyncInternal(CancellationToken ct)
    {
        if (Mapped && _letter is not null) await _mapper.UnmapAsync(_letter, ct).ConfigureAwait(false);
        Mapped = false;
    }

    public async Task UnmountAsync(CancellationToken ct)
    {
        await UnmapAsyncInternal(ct).ConfigureAwait(false);
        if (_server is not null) { await _server.DisposeAsync().ConfigureAwait(false); _server = null; }
    }

    public async ValueTask DisposeAsync() => await UnmountAsync(CancellationToken.None).ConfigureAwait(false);
}
