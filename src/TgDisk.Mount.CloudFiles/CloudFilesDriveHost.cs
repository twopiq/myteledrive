using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using Vanara.PInvoke;
using static Vanara.PInvoke.CldApi;

namespace TgDisk.Mount.CloudFiles;

/// <summary>
/// Windows Cloud Files API (cldapi.dll, OneDrive uslubidagi "Files On-Demand") hosti: sinxron ildiz papka NTFS'da
/// ro'yxatdan o'tadi, Telegram'dagi fayllar placeholder (0 bayt joy egallaydigan) sifatida ko'rinadi va ochilganda
/// <see cref="CloudSyncCore.HydrateAsync"/> orqali yuklab olinadi. Mahalliy yangi/o'zgargan/o'chirilgan/nomi o'zgargan fayllar
/// FileSystemWatcher orqali dvigatelga o'tkaziladi. DIQQAT: faqat Windows 10 1709+ / NTFS'da ishlaydi; Linux'da sinab bo'lmaydi.
/// </summary>
public sealed class CloudFilesDriveHost(Action<string>? log = null) : IVirtualDriveHost
{
    private const int StatusCloudUnsuccessful = unchecked((int)0xC000CF0E); // STATUS_CLOUD_FILE_UNSUCCESSFUL
    private const FileAttributes Recall = (FileAttributes)(0x00400000 | 0x00040000 | 0x00001000); // RECALL_ON_DATA_ACCESS | RECALL_ON_OPEN | OFFLINE
    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2);

    private CloudSyncCore? _core;
    private string? _root;
    private CF_CONNECTION_KEY _key;
    private bool _connected;
    private FileSystemWatcher? _watcher;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private IntPtr _identity;
    private CF_CALLBACK_REGISTRATION[]? _callbacks; // GC dan saqlash
    private readonly ConcurrentDictionary<string, (DateTime At, string? OldPath)> _pending = new(StringComparer.OrdinalIgnoreCase);

    public MountCapabilities Capabilities { get; } = new(long.MaxValue, true, "CloudFiles");
    public bool IsMounted => _connected;
    public string? AccessInfo => _root;

    public Task MountAsync(DriveFileSystem fs, MountOptions options, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Cloud Files faqat Windows'da.");
        _root = Path.GetFullPath(options.RootDir ?? throw new ArgumentException("RootDir kerak."));
        Directory.CreateDirectory(_root);
        _core = new CloudSyncCore(fs.Engine);

        _identity = Marshal.StringToHGlobalUni("TgDisk");
        var reg = new CF_SYNC_REGISTRATION
        {
            StructSize = (uint)Marshal.SizeOf<CF_SYNC_REGISTRATION>(),
            ProviderName = "TgDisk", ProviderVersion = "1.0",
            SyncRootIdentity = _identity, SyncRootIdentityLength = 12,
        };
        var policies = new CF_SYNC_POLICIES
        {
            StructSize = (uint)Marshal.SizeOf<CF_SYNC_POLICIES>(),
            Hydration = new CF_HYDRATION_POLICY { Primary = CF_HYDRATION_POLICY_PRIMARY.CF_HYDRATION_POLICY_FULL },
            Population = new CF_POPULATION_POLICY { Primary = CF_POPULATION_POLICY_PRIMARY.CF_POPULATION_POLICY_ALWAYS_FULL },
            InSync = CF_INSYNC_POLICY.CF_INSYNC_POLICY_TRACK_ALL,
            HardLink = CF_HARDLINK_POLICY.CF_HARDLINK_POLICY_NONE,
        };
        CfRegisterSyncRoot(_root, in reg, in policies, CF_REGISTER_FLAGS.CF_REGISTER_FLAG_UPDATE).ThrowIfFailed();

        _callbacks =
        [
            new CF_CALLBACK_REGISTRATION { Type = CF_CALLBACK_TYPE.CF_CALLBACK_TYPE_FETCH_DATA, Callback = OnFetchData },
            CF_CALLBACK_REGISTRATION.CF_CALLBACK_REGISTRATION_END,
        ];
        CfConnectSyncRoot(_root, _callbacks, IntPtr.Zero,
            CF_CONNECT_FLAGS.CF_CONNECT_FLAG_REQUIRE_FULL_FILE_PATH, out _key).ThrowIfFailed();
        _connected = true;

        Populate("");
        _cts = new CancellationTokenSource();
        _watcher = new FileSystemWatcher(_root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            InternalBufferSize = 64 * 1024,
        };
        _watcher.Created += (_, e) => Queue(e.FullPath, null);
        _watcher.Changed += (_, e) => Queue(e.FullPath, null);
        _watcher.Deleted += (_, e) => Queue(e.FullPath, null);
        _watcher.Renamed += (_, e) => Queue(e.FullPath, e.OldFullPath);
        _watcher.Error += (_, e) => log?.Invoke("Cloud Files kuzatuvchi xatosi: " + e.GetException().Message);
        _watcher.EnableRaisingEvents = true;
        _loop = Task.Run(() => LoopAsync(_cts.Token));
        log?.Invoke("Cloud Files ulandi: " + _root);
        return Task.CompletedTask;
    }

    // ---------------- Telegram -> mahalliy ----------------

    /// <summary>Dvigateldagi yangi elementlar uchun placeholder yaratadi; Telegramda yo'q, lekin to'liq yuklanmagan (dehydrated) fayllarni o'chiradi.</summary>
    public void Populate(string enginePath)
    {
        if (_core is null || _root is null) return;
        var dir = enginePath.Length == 0 ? _root : Path.Combine(_root, enginePath);
        if (!Directory.Exists(dir)) return;
        var remote = _core.Children(enginePath);
        var names = new HashSet<string>(remote.Select(r => r.Name), StringComparer.OrdinalIgnoreCase);

        var toCreate = remote.Where(r => !File.Exists(Path.Combine(dir, r.Name)) && !Directory.Exists(Path.Combine(dir, r.Name))).ToList();
        if (toCreate.Count > 0)
        {
            var infos = toCreate.Select(CreateInfo).ToArray();
            var hr = CfCreatePlaceholders(dir, infos, CF_CREATE_FLAGS.CF_CREATE_FLAG_NONE, out _);
            if (hr.Failed) log?.Invoke($"Placeholder yaratish xatosi ({dir}): 0x{(int)hr:X8}");
            foreach (var i in infos) if (i.FileIdentity != IntPtr.Zero) Marshal.FreeHGlobal(i.FileIdentity);
        }
        foreach (var f in Directory.EnumerateFiles(dir))
            if (!names.Contains(Path.GetFileName(f)) && (File.GetAttributes(f) & Recall) != 0)
                try { File.Delete(f); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        foreach (var r in remote.Where(r => r.IsDirectory)) Populate(r.Path);
    }

    private static CF_PLACEHOLDER_CREATE_INFO CreateInfo(PlaceholderSpec s)
    {
        var id = Encoding.UTF8.GetBytes(s.Path);
        var ptr = Marshal.AllocHGlobal(id.Length); Marshal.Copy(id, 0, ptr, id.Length);
        static System.Runtime.InteropServices.ComTypes.FILETIME Ft(DateTimeOffset t)
        {
            long v = t.UtcDateTime.ToFileTimeUtc();
            return new() { dwLowDateTime = unchecked((int)(v & 0xFFFFFFFF)), dwHighDateTime = (int)(v >> 32) };
        }
        return new CF_PLACEHOLDER_CREATE_INFO
        {
            RelativeFileName = s.Name,
            FileIdentity = ptr, FileIdentityLength = (uint)id.Length,
            Flags = CF_PLACEHOLDER_CREATE_FLAGS.CF_PLACEHOLDER_CREATE_FLAG_MARK_IN_SYNC
                  | (s.IsDirectory ? CF_PLACEHOLDER_CREATE_FLAGS.CF_PLACEHOLDER_CREATE_FLAG_DISABLE_ON_DEMAND_POPULATION : 0),
            FsMetadata = new CF_FS_METADATA
            {
                FileSize = s.IsDirectory ? 0 : s.Size,
                BasicInfo = new Kernel32.FILE_BASIC_INFO
                {
                    CreationTime = Ft(s.Created), LastWriteTime = Ft(s.Modified), LastAccessTime = Ft(s.Modified), ChangeTime = Ft(s.Modified),
                    FileAttributes = s.IsDirectory ? FileFlagsAndAttributes.FILE_ATTRIBUTE_DIRECTORY : FileFlagsAndAttributes.FILE_ATTRIBUTE_NORMAL,
                },
            },
        };
    }

    // ---------------- hydration (FETCH_DATA) ----------------

    private void OnFetchData(in CF_CALLBACK_INFO info, in CF_CALLBACK_PARAMETERS p)
    {
        var fetch = p.GetParam<CF_CALLBACK_PARAMETERS.FETCHDATA>();
        var conn = info.ConnectionKey; var tkey = info.TransferKey;
        string? path = EnginePathOf(info.NormalizedPath);
        long offset = fetch.RequiredFileOffset, length = fetch.RequiredLength;
        _ = Task.Run(async () =>
        {
            long aligned = (length + 4095) & ~4095L;
            try
            {
                if (path is null || _core is null) throw new FileNotFoundException();
                await _core.HydrateAsync(path, offset, aligned, (mem, off, ct) => { Transfer(conn, tkey, mem, off, 0); return Task.CompletedTask; }, _cts?.Token ?? default).ConfigureAwait(false);
            }
            catch (Exception e)
            {
                log?.Invoke($"Hydration xatosi ({path}): {e.Message}");
                Transfer(conn, tkey, ReadOnlyMemory<byte>.Empty, offset, StatusCloudUnsuccessful, aligned);
            }
        });
    }

    private static unsafe void Transfer(CF_CONNECTION_KEY conn, CF_TRANSFER_KEY tkey, ReadOnlyMemory<byte> data, long offset, int status, long failLen = 0)
    {
        using var h = data.Pin();
        var opInfo = new CF_OPERATION_INFO
        {
            StructSize = (uint)Marshal.SizeOf<CF_OPERATION_INFO>(),
            Type = CF_OPERATION_TYPE.CF_OPERATION_TYPE_TRANSFER_DATA, ConnectionKey = conn, TransferKey = tkey,
        };
        var param = CF_OPERATION_PARAMETERS.Create(new CF_OPERATION_PARAMETERS.TRANSFERDATA
        {
            Flags = CF_OPERATION_TRANSFER_DATA_FLAGS.CF_OPERATION_TRANSFER_DATA_FLAG_NONE,
            CompletionStatus = status, Buffer = (IntPtr)h.Pointer, Offset = offset, Length = status == 0 ? data.Length : failLen,
        });
        CfExecute(in opInfo, ref param);
    }

    private string? EnginePathOf(string? normalized)
    {
        if (normalized is null || _root is null) return null;
        // NormalizedPath: "\Users\x\TgDisk\a\b.txt" (disk harfisiz)
        var rootNoDrive = _root[Path.GetPathRoot(_root)!.Length..].TrimEnd('\\');
        var n = normalized.TrimStart('\\');
        var r = rootNoDrive.TrimStart('\\');
        if (n.Length == r.Length && string.Equals(n, r, StringComparison.OrdinalIgnoreCase)) return "";
        return n.StartsWith(r + "\\", StringComparison.OrdinalIgnoreCase) ? n[(r.Length + 1)..] : null;
    }

    // ---------------- mahalliy -> Telegram ----------------

    private void Queue(string full, string? old) => _pending[full] = (DateTime.UtcNow, old);

    private async Task LoopAsync(CancellationToken ct)
    {
        int tick = 0;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
                foreach (var (full, v) in _pending.ToArray())
                {
                    if (DateTime.UtcNow - v.At < Quiet) continue;
                    if (!_pending.TryRemove(full, out _)) continue;
                    try { await ApplyLocalAsync(full, v.OldPath, ct).ConfigureAwait(false); }
                    catch (IOException) { _pending[full] = (DateTime.UtcNow, v.OldPath); } // fayl band — keyinroq
                    catch (Exception e) when (e is not OperationCanceledException) { log?.Invoke($"Sinxronlash xatosi ({full}): {e.Message}"); }
                }
                if (++tick % 120 == 0) Populate(""); // ~60 s: boshqa qurilmalardagi o'zgarishlar
            }
            catch (OperationCanceledException) { return; }
        }
    }

    private async Task ApplyLocalAsync(string full, string? oldFull, CancellationToken ct)
    {
        if (_core is null || _root is null) return;
        var path = CloudSyncCore.ToEnginePath(_root, full);
        if (string.IsNullOrEmpty(path)) return;
        if (oldFull is not null && CloudSyncCore.ToEnginePath(_root, oldFull) is { Length: > 0 } oldPath) { _core.Rename(oldPath, path); return; }

        var node = _core.Find(path);
        if (Directory.Exists(full)) { if (node is null) _core.EnsureFolder(path); return; }
        if (!File.Exists(full)) { _core.Delete(path); return; }

        var fi = new FileInfo(full);
        if ((fi.Attributes & Recall) != 0) return; // hali yuklanmagan placeholder
        if (node is not null && node.Size == fi.Length && Math.Abs((node.Modified - fi.LastWriteTimeUtc).TotalSeconds) < 2) return; // o'zimizning placeholder
        await using (var s = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, true))
            await _core.ImportFileAsync(path, s, ct).ConfigureAwait(false);
        _core.SetModified(path, fi.LastWriteTimeUtc);
        log?.Invoke("Yuklandi: " + path);
    }

    // ---------------- yopish ----------------

    public async Task UnmountAsync(CancellationToken ct)
    {
        _watcher?.Dispose(); _watcher = null;
        if (_cts is not null) { await _cts.CancelAsync().ConfigureAwait(false); }
        if (_loop is not null) { try { await _loop.ConfigureAwait(false); } catch (OperationCanceledException) { } _loop = null; }
        if (_connected) { CfDisconnectSyncRoot(_key); _connected = false; }
        if (_root is not null) CfUnregisterSyncRoot(_root);
        if (_identity != IntPtr.Zero) { Marshal.FreeHGlobal(_identity); _identity = IntPtr.Zero; }
        _cts?.Dispose(); _cts = null;
    }

    public async ValueTask DisposeAsync() => await UnmountAsync(CancellationToken.None).ConfigureAwait(false);
}
