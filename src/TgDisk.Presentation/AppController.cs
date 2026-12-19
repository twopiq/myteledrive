using CommunityToolkit.Mvvm.ComponentModel;
using TgDisk.Core.Chunking;
using TgDisk.Core.Metadata;
using TgDisk.Engine;
using TgDisk.Infrastructure;
using TgDisk.Mount;
using TgDisk.Telegram;

namespace TgDisk.Presentation;

public enum AppState { Starting, NeedsUnlock, NeedsLogin, NeedsWinFsp, Connecting, Mounted, Stopping, Stopped, Error }

/// <summary>Dastur hayot sikli: vault → sessiya → WinFsp tekshiruvi → dvigatel → ulash. UI faqat holatni ko'rsatadi.</summary>
public sealed class AppController : ObservableObject
{
    public const string AccountId = "default";

    private readonly PortablePaths _paths;
    private readonly IAppEnvironment _env;
    private readonly IDriveHostFactory _hosts;
    private readonly Action<string> _log;

    private ISecretVault? _vault;
    private ITelegramGateway? _gateway;
    private MetadataStore? _meta;
    private DriveEngine? _engine;
    private DriveFileSystem? _fs;
    private IVirtualDriveHost? _host;

    public AppController(PortablePaths paths, AppConfig config, IAppEnvironment env, IDriveHostFactory hosts, Action<string>? log = null)
    {
        _paths = paths; Config = config; _env = env; _hosts = hosts; _log = log ?? (_ => { });
    }

    public AppConfig Config { get; }
    public PortablePaths PathsForUi => _paths;

    private AppState _state = AppState.Starting;
    public AppState State { get => _state; private set { if (SetProperty(ref _state, value)) StateChanged?.Invoke(value); } }
    public event Action<AppState>? StateChanged;

    private string? _message;
    /// <summary>Holat haqida foydalanuvchiga ko'rsatiladigan izoh (xato matni va h.k.).</summary>
    public string? Message { get => _message; private set => SetProperty(ref _message, value); }

    public int PendingUploads => _engine?.PendingUploads ?? 0;
    public string DrivePath => Config.DriveLetter + "\\";

    /// <summary>Dastur ochilganda chaqiriladi.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var mode = VaultDetector.Detect(_paths.Vault);
        switch (mode)
        {
            case VaultMode.None: State = AppState.NeedsLogin; return;
            case VaultMode.Portable: State = AppState.NeedsUnlock; return;
            case VaultMode.MachineBound:
                _vault = _env.OpenMachineVault();
                if (_vault is null)
                {
                    Message = "Vaultni bu kompyuterda ochib bo'lmadi (boshqa kompyuter yoki foydalanuvchi). Qayta kiring.";
                    State = AppState.NeedsLogin; return;
                }
                await StartAsync(ct).ConfigureAwait(false); return;
        }
    }

    public async Task<bool> TryUnlockAsync(string password, CancellationToken ct = default)
    {
        var v = _env.OpenPortableVault(password);
        if (v is null) { Message = "Parol noto'g'ri."; return false; }
        _vault = v; Message = null;
        await StartAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Wizard muvaffaqiyatli tugagach.</summary>
    public Task CompleteLoginAsync(LoginResult login, CancellationToken ct = default)
    {
        _vault = login.Vault; _gateway = login.Gateway;
        return MountAsync(ct);
    }

    private async Task StartAsync(CancellationToken ct)
    {
        try
        {
            State = AppState.Connecting;
            var idStr = _vault!.Get("api_id"); var hash = _vault.Get("api_hash"); var phone = _vault.Get("phone");
            if (!int.TryParse(idStr, out int id) || string.IsNullOrEmpty(hash) || string.IsNullOrEmpty(phone))
            { State = AppState.NeedsLogin; return; }

            _gateway = _env.CreateGateway(new TelegramCredentials(id, hash), new SessionStream(_vault, "session"));
            var auth = await _gateway.BeginLoginAsync(phone, ct).ConfigureAwait(false);
            if (auth != AuthState.LoggedIn)
            {
                await _gateway.DisposeAsync().ConfigureAwait(false); _gateway = null;
                Message = "Sessiya eskirgan, qayta kiring.";
                State = AppState.NeedsLogin; return;
            }
            await MountAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException) { Fail(e); }
    }

    private async Task MountAsync(CancellationToken ct)
    {
        try
        {
            var winfsp = _hosts.DetectWinFsp();
            if (winfsp is not { IsSupported: true })
            {
                Message = winfsp is null ? "WinFsp o'rnatilmagan." : "WinFsp versiyasi eskirgan (2.0+ kerak).";
                State = AppState.NeedsWinFsp; return;
            }
            State = AppState.Connecting;
            var channel = await _gateway!.EnsureChannelAsync(Config.ControlChannelTitle, ct).ConfigureAwait(false);

            _meta = new MetadataStore(_paths.IndexDir(AccountId), Config.DeviceId);
            var cache = new BlockCache(_paths.BlockCache, (long)Config.CacheMaxGiB << 30);
            long chunk = ChunkPlanner.NormalizeChunkSize((long)Config.ChunkSizeMiB * ChunkPlanner.MiB, _gateway.IsPremium);
            var opts = new EngineOptions(chunk, (int)(Config.ReadAheadMiB));
            _engine = new DriveEngine(_meta, _gateway, channel, cache, _paths.Staging,
                Path.Combine(_paths.AccountDir(AccountId), "outbox.txt"), opts);
            _fs = new DriveFileSystem(_engine, TimeSpan.FromSeconds(Config.FlushDelaySeconds), _log);
            await _engine.RunOutboxAsync(ct).ConfigureAwait(false); // oldingi sessiyadan qolgan yuklashlar

            _host = _hosts.CreateHost(_log);
            await _host.MountAsync(_fs, new MountOptions(Config.DriveLetter, "TgDisk", (long)Config.TotalSizeGiB << 30), ct).ConfigureAwait(false);
            Message = null;
            State = AppState.Mounted;
        }
        catch (Exception e) when (e is not OperationCanceledException) { Fail(e); }
    }

    /// <summary>WinFsp o'rnatilgandan keyin (yoki "qayta urinish" bosilganda).</summary>
    public async Task RetryAsync(CancellationToken ct = default)
    {
        if (_gateway is null && _vault is not null) await StartAsync(ct).ConfigureAwait(false);
        else if (_gateway is not null) await MountAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Kutayotgan yuklashlarni darhol yuboradi.</summary>
    public async Task SyncNowAsync(CancellationToken ct = default)
    {
        if (_fs is null || _engine is null) return;
        try { await _fs.FlushAllAsync().ConfigureAwait(false); await _engine.RunOutboxAsync(ct).ConfigureAwait(false); Message = null; }
        catch (Exception e) when (e is not OperationCanceledException) { Message = LogRedactor.Redact(e.Message); _log("Sinxronlash xatosi: " + Message); }
    }

    /// <summary>Xavfsiz uzish: avval kutayotgan yuklashlar, keyin disk, keyin sessiya.</summary>
    public async Task StopAsync()
    {
        if (State is AppState.Stopped or AppState.Stopping) return;
        State = AppState.Stopping;
        try
        {
            if (_host is not null) await _host.UnmountAsync(CancellationToken.None).ConfigureAwait(false); // ichida FlushAll
            if (_engine is not null)
            {
                try { await _engine.RunOutboxAsync().ConfigureAwait(false); } catch (Exception e) { _log("Chiqishda yuklash xatosi: " + e.Message); }
                if (_engine.PendingUploads > 0) Message = $"{_engine.PendingUploads} ta fayl yuklanmagan; keyingi ishga tushirishda davom etadi.";
                await _engine.DisposeAsync().ConfigureAwait(false);
            }
            _fs?.Dispose(); _meta?.Dispose();
            if (_gateway is not null) await _gateway.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception e) { _log("Uzishda xato: " + e.Message); }
        finally { _vault?.Lock(); State = AppState.Stopped; }
    }

    private void Fail(Exception e)
    {
        Message = LogRedactor.Redact(e.Message);
        _log($"Xato: {e.GetType().Name}: {Message}");
        State = AppState.Error;
    }
}
