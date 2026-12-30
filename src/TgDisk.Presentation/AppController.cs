using CommunityToolkit.Mvvm.ComponentModel;
using TgDisk.Core.Chunking;
using TgDisk.Core.Crypto;
using TgDisk.Core.Metadata;
using TgDisk.Core.Models;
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
    /// <summary>QR bilan kirilganda vault'da "phone" o'rniga turadigan belgi (telefon noma'lum).</summary>
    public const string QrPhoneMarker = "qr";

    private readonly PortablePaths _paths;
    private readonly IAppEnvironment _env;
    private readonly IDriveHostFactory _hosts;
    private readonly Action<string> _log;

    private ISecretVault? _vault;
    private ITelegramGateway? _gateway;
    private MetadataStore? _meta;
    private DriveEngine? _engine;
    private IndexSync? _sync;
    private CancellationTokenSource? _syncLoop;
    private Task? _syncLoopTask;
    private DriveFileSystem? _fs;
    private IVirtualDriveHost? _host;

    private readonly TgDisk.Updates.IUpdateService? _updates;
    private readonly string _currentVersion;

    public AppController(PortablePaths paths, AppConfig config, IAppEnvironment env, IDriveHostFactory hosts, Action<string>? log = null,
        TgDisk.Updates.IUpdateService? updates = null, string currentVersion = "0.0.0")
    {
        _paths = paths; Config = config; _env = env; _hosts = hosts; _log = log ?? (_ => { });
        _updates = updates; _currentVersion = currentVersion;
        TgDisk.Telegram.TransferLimits.Settings = config.ToLimits();
        TgDisk.Telegram.TransferLimits.Upload.RateChanged = r => _log("Tezlik cheklovi (yuklash): " + (r <= 0 ? "yo'q" : $"{r / 1024} KiB/s"));
        TgDisk.Telegram.TransferLimits.Download.RateChanged = r => _log("Tezlik cheklovi (yuklab olish): " + (r <= 0 ? "yo'q" : $"{r / 1024} KiB/s"));
    }

    private TgDisk.Updates.ReleaseInfo? _availableUpdate;
    /// <summary>Topilgan yangi versiya (yo'q bo'lsa null).</summary>
    public TgDisk.Updates.ReleaseInfo? AvailableUpdate { get => _availableUpdate; private set => SetProperty(ref _availableUpdate, value); }
    private string? _updateStatus;
    public string? UpdateStatus { get => _updateStatus; private set => SetProperty(ref _updateStatus, value); }

    /// <summary>Yangilanishni tekshiradi (CheckUpdates o'chiq yoki servis yo'q bo'lsa hech narsa qilmaydi). Xato bo'lsa jim: faqat log.</summary>
    public async Task CheckForUpdateAsync(CancellationToken ct = default)
    {
        if (!Config.CheckUpdates || _updates is null) return;
        try { AvailableUpdate = await _updates.CheckAsync(_currentVersion, ct).ConfigureAwait(false); }
        catch (Exception e) when (e is TgDisk.Updates.UpdateException or HttpRequestException or TaskCanceledException or IOException)
        { _log("Yangilanishni tekshirib bo'lmadi: " + e.Message); }
    }

    /// <summary>Topilgan yangilanishni yuklaydi va SHA-256 ni tekshiradi (almashtirmaydi). Qaytadi: ochilgan papka yoki null.</summary>
    public async Task<string?> DownloadUpdateAsync(IProgress<double>? progress = null, CancellationToken ct = default)
    {
        if (_updates is null || AvailableUpdate is not { } rel) return null;
        try
        {
            UpdateStatus = Strings.UpdateDownloading(rel.Version.ToString());
            var dir = await _updates.DownloadAsync(rel, Path.Combine(_paths.Root, "updates"), progress, ct).ConfigureAwait(false);
            UpdateStatus = Strings.UpdateDownloaded(rel.Version.ToString(), dir);
            return dir;
        }
        catch (Exception e) when (e is TgDisk.Updates.UpdateException or HttpRequestException or TaskCanceledException or IOException)
        {
            _log("Yangilanishni yuklab bo'lmadi: " + e.Message);
            UpdateStatus = Strings.UpdateFailed(e.Message);
            return null;
        }
    }

    public AppConfig Config { get; private set; }

    /// <summary>Til ishlayotganda almashtirildi (UI oynalarni qayta yaratishi kerak).</summary>
    public event Action<string>? LanguageChanged;

    /// <summary>Tilni darhol qo'llaydi (Strings.Language), sozlamaga saqlaydi va <see cref="LanguageChanged"/> ni chaqiradi. Noma'lum til "uz" ga tushadi.</summary>
    public void SetLanguage(string lang)
    {
        lang = Strings.Normalize(lang);
        if (lang == Config.Language && Strings.Language == lang) return;
        Config = Config with { Language = lang };
        Strings.Language = lang;
        try { AppConfigStore.Save(_paths.Config, Config); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log("Sozlamani saqlab bo'lmadi: " + e.Message); }
        LanguageChanged?.Invoke(lang);
    }
    public PortablePaths PathsForUi => _paths;

    /// <summary>
    /// Sozlamalar oynasidan: qiymatlarni tekshiradi (Normalize), saqlaydi, tezlik cheklovini DARHOL qo'llaydi.
    /// Qaytaradi: dastur qayta ishga tushirilgandagina kuchga kiradigan o'zgarish bormi.
    /// </summary>
    public bool ApplySettings(AppConfig updated)
    {
        var old = Config;
        var n = updated.Normalize() with { DeviceId = old.DeviceId, SchemaVersion = old.SchemaVersion };
        Config = n;
        TgDisk.Telegram.TransferLimits.Settings = n.ToLimits();
        if (n.UploadLimitKiBps != old.UploadLimitKiBps || n.DownloadLimitKiBps != old.DownloadLimitKiBps || n.LimitFromHour != old.LimitFromHour || n.LimitToHour != old.LimitToHour)
        {
            var (up, down) = TgDisk.Telegram.TransferLimits.EffectiveNow();
            _log($"Tezlik cheklovi sozlandi: yuklash {n.UploadLimitKiBps} KiB/s, yuklab olish {n.DownloadLimitKiBps} KiB/s, soatlar {n.LimitFromHour}–{n.LimitToHour}; hozir amalda: yuklash {(up <= 0 ? "yo'q" : (up / 1024) + " KiB/s")}, yuklab olish {(down <= 0 ? "yo'q" : (down / 1024) + " KiB/s")}.");
        }
        try { AppConfigStore.Save(_paths.Config, n); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _log("Sozlamani saqlab bo'lmadi: " + e.Message); }
        if (n.Language != old.Language) { Strings.Language = n.Language; LanguageChanged?.Invoke(n.Language); }
        return n.ChunkSizeMiB != old.ChunkSizeMiB || n.ParallelTransfers != old.ParallelTransfers || n.CacheMaxGiB != old.CacheMaxGiB
            || n.RetainedCacheMaxGiB != old.RetainedCacheMaxGiB || n.TrashRetentionDays != old.TrashRetentionDays
            || n.KeepVersions != old.KeepVersions || n.SyncIntervalSeconds != old.SyncIntervalSeconds
            || n.DailySyncTime != old.DailySyncTime || n.ImportByCategory != old.ImportByCategory || n.SyncChannelFolders != old.SyncChannelFolders || n.ThumbnailPrefetch != old.ThumbnailPrefetch
            || n.ShareLan != old.ShareLan || n.SharePort != old.SharePort;
    }

    private AppState _state = AppState.Starting;
    public AppState State { get => _state; private set { if (SetProperty(ref _state, value)) StateChanged?.Invoke(value); } }
    public event Action<AppState>? StateChanged;

    private string? _message;
    /// <summary>Holat haqida foydalanuvchiga ko'rsatiladigan izoh (xato matni va h.k.).</summary>
    public string? Message { get => _message; private set => SetProperty(ref _message, value); }

    /// <summary>Indeks shifrlangan, lekin bu qurilma/foydalanuvchida kalit yo'q: foydalanuvchi kalitni tiklashi kerak (Shifrlash... oynasi ochiq bo'lishi kerak).</summary>
    public bool KeyRequired { get; private set; }

    public int PendingUploads => _engine?.PendingUploads ?? 0;
    /// <summary>Hozir yuklanayotgan yoki navbatda kutayotgan (to'xtatilmagan) fayllar soni; navbat to'xtatilgan bo'lsa 0.</summary>
    public int ActiveUploads => _engine?.ActiveUploads ?? 0;
    /// <summary>Joriy yuklash: foiz/tezlik/qolgan vaqt (yo'q bo'lsa null). UI taymer bilan so'raydi.</summary>
    public TgDisk.Engine.UploadProgressInfo? UploadProgress => _engine?.UploadProgress;
    public string DrivePath => Config.DriveLetter + "\\";

    /// <summary>Dastur ochilganda chaqiriladi.</summary>
    public async Task InitializeAsync(CancellationToken ct = default)
    {
        var mode = VaultDetector.Detect(_paths.Vault);
        switch (mode)
        {
            case VaultMode.None: _log("Kirish kerak: vault.bin topilmadi yoki tanilmadi (" + _paths.Vault + ")."); State = AppState.NeedsLogin; return;
            case VaultMode.Portable: State = AppState.NeedsUnlock; return;
            case VaultMode.MachineBound:
                _vault = _env.OpenMachineVault();
                if (_vault is null)
                {
                    _log("Kirish kerak: vault.bin ochilmadi (DPAPI/buzilgan fayl yoki boshqa foydalanuvchi).");
                    Message = Strings.VaultForeignMachine;
                    State = AppState.NeedsLogin; return;
                }
                await StartAsync(ct).ConfigureAwait(false); return;
        }
    }

    public async Task<bool> TryUnlockAsync(string password, CancellationToken ct = default)
    {
        var v = _env.OpenPortableVault(password);
        if (v is null) { Message = Strings.WrongPassword; return false; }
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
            { _log("Kirish kerak: vault'da api_id/api_hash/telefon to'liq emas."); State = AppState.NeedsLogin; return; }

            _gateway = _env.CreateGateway(new TelegramCredentials(id, hash), new SessionStream(_vault, "session"));
            AuthState auth;
            try { auth = await _gateway.BeginLoginAsync(phone, ct).ConfigureAwait(false); }
            catch (Exception) when (phone == QrPhoneMarker) { auth = AuthState.NeedPhone; } // QR bilan kirilgan, sessiya yaroqsiz — telefon yo'q
            if (auth != AuthState.LoggedIn)
            {
                await _gateway.DisposeAsync().ConfigureAwait(false); _gateway = null;
                _log($"Kirish kerak: Telegram sessiyasi yaroqsiz yoki yo'q (holat: {auth}).");
                Message = Strings.SessionExpired;
                State = AppState.NeedsLogin; return;
            }
            await MountAsync(ct).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException) { Fail(e); }
    }

    /// <summary>Ishlayotgan dvigatel (ichki fayl menejeri shu orqali ishlaydi). Mounted holatida null emas.</summary>
    public DriveEngine? Engine => _engine;
    /// <summary>Haqiqiy disk (WinFsp/WebDAV) ulanganmi; false bo'lsa faqat ichki fayl menejeri.</summary>
    public bool HasDrive => _host is { IsMounted: true };

    /// <summary>Disk drayverisiz ishlash: faqat ichki fayl menejeri (WinFsp o'rnatilmagan va WebDAV ham kerak bo'lmaganda).</summary>
    public Task StartManagerOnlyAsync(CancellationToken ct = default) =>
        _gateway is null ? Task.CompletedTask : MountAsync(ct, managerOnly: true);

    private async Task MountAsync(CancellationToken ct, bool managerOnly = false)
    {
        managerOnly |= Config.MountMode == "manager";
        try
        {
            var cloud = !managerOnly && Config.MountMode == "cloud" ? _hosts.CreateCloudHost(_log) : null;
            var winfsp = managerOnly || cloud is not null ? null : _hosts.DetectWinFsp();
            bool winfspOk = managerOnly || cloud is not null || winfsp is { IsSupported: true };
            var fallback = cloud ?? (!managerOnly && (Config.MountMode == "webdav" || (!winfspOk && Config.MountMode == "auto")) ? _hosts.CreateFallbackHost(_log) : null);
            if (!winfspOk && fallback is null)
            {
                Message = winfsp is null ? Strings.WinFspMissing : Strings.WinFspOld;
                State = AppState.NeedsWinFsp; return;
            }
            State = AppState.Connecting;
            var channel = await _gateway!.EnsureChannelAsync(Config.ControlChannelTitle, ct).ConfigureAwait(false);

            var master = LoadMasterKey();
            _meta = new MetadataStore(_paths.IndexDir(AccountId), Config.DeviceId,
                protector: master is null ? null : new AesGcmIndexProtector(KeyHierarchy.DeriveIndexKey(master)));
            var cache = new BlockCache(_paths.BlockCache, (long)Config.CacheMaxGiB << 30);
            long chunk = ChunkPlanner.NormalizeChunkSize((long)Config.ChunkSizeMiB * ChunkPlanner.MiB, _gateway.IsPremium);
            var opts = new EngineOptions(chunk, (int)(Config.ReadAheadMiB), EvictCacheAfterFullRead: Config.EvictCacheEarly, RetainMaxBytes: (long)Config.RetainedCacheMaxGiB << 30,
                RetentionDays: Config.TrashRetentionDays, KeepVersions: Config.KeepVersions);
            _engine = new DriveEngine(_meta, _gateway, channel, cache, _paths.Staging,
                Path.Combine(_paths.AccountDir(AccountId), "outbox.txt"), opts, new FloodPolicy(log: _log));
            _engine.Log = _log;
            _engine.Exclude = new ExcludeMatcher(Config.ExcludePatterns);
            _engine.FolderChannels = Config.FolderChannels;
            _engine.ImportByCategory = Config.ImportByCategory;
            _engine.SyncChannelFolders = Config.SyncChannelFolders;
            _backup = new BackupRunner(_engine, _paths.AccountDir(AccountId)) { Log = _log };
            _engine.ThumbnailPrefetch = Config.ThumbnailPrefetch;
            _engine.ChannelTitlePrefix = Config.ControlChannelTitle;
            if (master is not null) _engine.Crypto = new EngineCrypto(master, _vault!.Get(KeyEncryptNew) != "0");
            _sync = new IndexSync(_meta, _gateway, channel, Config.DeviceId, new FloodPolicy(log: _log))
            {
                Protector = master is null ? null : new AesGcmIndexProtector(KeyHierarchy.DeriveIndexKey(master)),
                Bundle = KeyBundle.FromJson(_vault!.Get(KeyBundleName)),
                Log = _log,
                SkipNode = n => n.Kind == NodeKind.File && n.Current is null && _engine!.IsExcluded(n.Name), // sinxronlanmaydigan fayllar indeksga ham kirmaydi
            };
            _fs = new DriveFileSystem(_engine, TimeSpan.FromSeconds(Config.FlushDelaySeconds), _log);

            if (managerOnly) { _host = null; Message = Strings.ManagerOnlyActive; }
            else
            {
                _host = fallback ?? _hosts.CreateHost(_log);
                await _host.MountAsync(_fs, new MountOptions(Config.DriveLetter, "TgDisk", (long)Config.TotalSizeGiB << 30,
                    RootDir: cloud is null ? null : CloudRootDir()), ct).ConfigureAwait(false);
                Message = cloud is not null ? Strings.CloudActive(_host.AccessInfo ?? CloudRootDir())
                    : fallback is null ? null : (_host.AccessInfo is { } url ? Strings.FallbackUnmapped(url) : Strings.FallbackActive);
            }
            State = AppState.Mounted;
            _engine.StartOutboxInBackground(); // oldingi sessiyadan qolgan yuklashlar: diskni ulashni kutdirmaydi
            StartSyncLoop();
            RestartBackupWatchers();
            StartShare();
        }
        catch (Exception e) when (e is not OperationCanceledException) { Fail(e); }
    }

    private string CloudRootDir() => string.IsNullOrWhiteSpace(Config.CloudRoot)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "TgDisk")
        : Config.CloudRoot!;

    // ---------------- shifrlash ----------------

    private const string KeyMaster = "master_key", KeyBundleName = "key_bundle", KeyEncryptNew = "encrypt_new";

    /// <summary>Argon2id parametrlari (testlarda tezlashtiriladi).</summary>
    public Argon2Params KdfParams { get; set; } = Argon2Params.Default;

    public bool EncryptionEnabled => _vault?.Get(KeyMaster) is not null;
    public bool EncryptNewFiles => EncryptionEnabled && _vault!.Get(KeyEncryptNew) != "0";

    private byte[]? LoadMasterKey()
    {
        var b64 = _vault?.Get(KeyMaster);
        if (b64 is null) return null;
        try { var k = Convert.FromBase64String(b64); return k.Length == KeyHierarchy.KeySize ? k : null; }
        catch (FormatException) { return null; }
    }

    private void ApplyMasterKey(byte[] master, bool encryptNew)
    {
        _vault!.Set(KeyMaster, Convert.ToBase64String(master));
        _vault.Set(KeyEncryptNew, encryptNew ? "1" : "0");
        if (_engine is not null) _engine.Crypto = new EngineCrypto(master, encryptNew);
        var prot = new AesGcmIndexProtector(KeyHierarchy.DeriveIndexKey(master));
        _meta?.SetProtector(prot);
        if (_sync is not null) { _sync.Protector = prot; _sync.Bundle = KeyBundle.FromJson(_vault.Get(KeyBundleName)); }
    }

    /// <summary>Shifrlashni yoqadi. Qaytadi: tiklash kaliti (foydalanuvchiga FAQAT bir marta ko'rsatiladi/yozib qo'yiladi).</summary>
    public string EnableEncryption(string password)
    {
        if (_vault is null) throw new InvalidOperationException("Avval tizimga kiring.");
        if (string.IsNullOrEmpty(password)) throw new ArgumentException("Parol bo'sh.", nameof(password));
        if (EncryptionEnabled) throw new InvalidOperationException("Shifrlash allaqachon yoqilgan.");
        var (bundle, master) = KeyBundle.Create(password, KdfParams);
        _vault.Set(KeyBundleName, bundle.ToJson());
        ApplyMasterKey(master, true);
        _log("Shifrlash yoqildi.");
        return KeyBundle.ExportRecoveryKey(master);
    }

    /// <summary>Yangi fayllarni shifrlashni vaqtincha o'chirish/yoqish (mavjud shifrlangan fayllar o'qilaveradi).</summary>
    public void SetEncryptNewFiles(bool on)
    {
        if (!EncryptionEnabled) throw new InvalidOperationException("Shifrlash yoqilmagan.");
        _vault!.Set(KeyEncryptNew, on ? "1" : "0");
        if (_engine?.Crypto is { } c) c.EncryptNew = on;
    }

    /// <summary>
    /// Shifrlashni butunlay o'chiradi: parol tekshiriladi, barcha shifrlangan fayllar ochiq holda qayta yuklanadi, so'ng kalit qurilmadan va indeksdan olib tashlanadi.
    /// Hamma fayl muvaffaqiyatli o'tkazilmaguncha kalit saqlanadi (xato bo'lsa istisno). Qaytadi: o'tkazilgan fayllar soni.
    /// </summary>
    public async Task<int> DisableEncryptionAsync(string password, Action<int, int>? progress = null, CancellationToken ct = default)
    {
        if (_vault is null || _engine is null || _meta is null) throw new InvalidOperationException("Avval tizimga kiring.");
        if (!EncryptionEnabled) throw new InvalidOperationException("Shifrlash yoqilmagan.");
        var bundle = KeyBundle.FromJson(_vault.Get(KeyBundleName));
        if (bundle is not null)
        {
            if (string.IsNullOrEmpty(password)) throw new System.Security.Cryptography.CryptographicException("Parol bo'sh.");
            await Task.Run(() => bundle.Unwrap(password), ct).ConfigureAwait(false); // noto'g'ri parol — CryptographicException
        }
        bool encryptNewBefore = EncryptNewFiles;
        SetEncryptNewFiles(false); // bundan keyin yuklanadigan hamma narsa ochiq holda
        int done = 0;
        try
        {
            var files = _meta.LiveFilesWithContent().Where(n => n.Current!.Encrypted && n.Size > 0).ToList();
            progress?.Invoke(0, files.Count);
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                await _engine.PrepareWriteAsync(f.Id, truncate: false, ct).ConfigureAwait(false); // shifrlangan versiyani ochib staging'ga oladi
                var first = new byte[1];
                if (await _engine.ReadAsync(f.Id, 0, first, ct).ConfigureAwait(false) < 1) throw new IOException("Faylni o'qib bo'lmadi: " + f.Name);
                _engine.Write(f.Id, 0, first); // o'zgarmagan bayt: faylni "o'zgargan" deb belgilaydi, yangi versiya ochiq holda yuklanadi
                await _engine.FlushAsync(f.Id, ct).ConfigureAwait(false);
                done++;
                progress?.Invoke(done, files.Count);
            }
            var left = _meta.LiveFilesWithContent().Count(n => n.Current!.Encrypted && n.Size > 0);
            if (left > 0) throw new IOException(Strings.EncDisableIncomplete(left));
        }
        catch
        {
            // o'chirish bajarilmadi: shifrlash yoqilgan qoladi, shuning uchun yangi fayllar yana shifrlanishi SHART (aks holda ochiq yuklanib qoladi)
            SetEncryptNewFiles(encryptNewBefore);
            throw;
        }

        await _engine.PurgeEncryptedLeftoversAsync(ct).ConfigureAwait(false); // kalitsiz o'qib bo'lmaydigan eski versiyalar/savat
        _engine.Crypto = null;
        _meta.SetProtector(null);
        if (_sync is not null) { _sync.Protector = null; _sync.Bundle = null; }
        _vault.Remove(KeyMaster); _vault.Remove(KeyBundleName); _vault.Remove(KeyEncryptNew);
        _log($"Shifrlash o'chirildi ({done} ta fayl ochiq holatga o'tkazildi).");
        try { await SyncIndexAsync(ct).ConfigureAwait(false); } catch (Exception e) when (e is not OperationCanceledException) { _log("Indeksni yangilab bo'lmadi: " + e.Message); }
        return done;
    }

    /// <summary>Parolni almashtiradi (fayllar qayta shifrlanmaydi). Eski parol noto'g'ri bo'lsa false.</summary>
    public bool ChangeEncryptionPassword(string oldPassword, string newPassword)
    {
        var bundle = KeyBundle.FromJson(_vault?.Get(KeyBundleName));
        if (bundle is null || string.IsNullOrEmpty(newPassword) || string.IsNullOrEmpty(oldPassword)) return false;
        try { var nb = bundle.Rewrap(oldPassword, newPassword); _vault!.Set(KeyBundleName, nb.ToJson()); if (_sync is not null) _sync.Bundle = nb; }
        catch (System.Security.Cryptography.CryptographicException) { return false; }
        return true;
    }

    /// <summary>Parol tasdiqlangandan keyin tiklash kalitini qaytaradi (noto'g'ri parol — null).</summary>
    public string? ShowRecoveryKey(string password)
    {
        var bundle = KeyBundle.FromJson(_vault?.Get(KeyBundleName));
        if (bundle is null) return null;
        try { return KeyBundle.ExportRecoveryKey(bundle.Unwrap(password)); }
        catch (System.Security.Cryptography.CryptographicException) { return null; }
    }

    /// <summary>Parol unutilganda/yangi qurilmada: tiklash kaliti + yangi parol. Kalit bundle'ga mos kelmasa false.</summary>
    public bool RestoreFromRecoveryKey(string recoveryKey, string newPassword)
    {
        if (_vault is null || string.IsNullOrEmpty(newPassword)) return false;
        var master = KeyBundle.TryParseRecoveryKey(recoveryKey);
        if (master is null) return false;
        var existing = KeyBundle.FromJson(_vault.Get(KeyBundleName));
        if (existing is not null && !existing.Matches(master)) return false;
        _vault.Set(KeyBundleName, KeyBundle.Wrap(newPassword, master, KdfParams).ToJson());
        ApplyMasterKey(master, _vault.Get(KeyEncryptNew) != "0");
        _log("Shifrlash kaliti tiklash kaliti orqali tiklandi.");
        return true;
    }

    /// <summary>WinFsp o'rnatilgandan keyin (yoki "qayta urinish" bosilganda).</summary>
    public async Task RetryAsync(CancellationToken ct = default)
    {
        if (_gateway is null && _vault is not null) await StartAsync(ct).ConfigureAwait(false);
        else if (_gateway is not null) await MountAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Kutayotgan yuklashlarni darhol yuboradi.</summary>
    /// <summary>Diskni tekshiradi (faqat o'qiydi): fayl bo'laklari Telegram'da bormi. Dvigatel ishlamayotgan bo'lsa null.</summary>
    public async Task<IntegrityReport?> VerifyIntegrityAsync(CancellationToken ct = default)
    {
        if (_engine is null) return null;
        try { return await _engine.VerifyIntegrityAsync(ct).ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException) { Message = LogRedactor.Redact(e.Message); _log("Yaxlitlik tekshiruvi xatosi: " + Message); return null; }
    }

    public async Task SyncNowAsync(CancellationToken ct = default)
    {
        if (_fs is null || _engine is null) return;
        try
        {
            await _fs.FlushAllAsync().ConfigureAwait(false);
            await Phase("yuklash navbati", () => _engine.RunOutboxAsync(ct)).ConfigureAwait(false);
            if (Config.RemoveDeletedFromTelegram) await Phase("Telegram'da o'chirilganlarni tekshirish", () => _engine.RemoveVanishedAsync(ct)).ConfigureAwait(false);
            if (Config.ImportChannelFiles) await Phase("kanal fayllarini import qilish", () => _engine.ImportForeignAsync(ct)).ConfigureAwait(false);
            Message = null;
            await Phase("indeks almashish", () => SyncIndexAsync(ct)).ConfigureAwait(false);
            if (Config.SyncChannelFolders) await Phase("papka kanallari", () => _engine.SyncChannelFoldersAsync(ct)).ConfigureAwait(false); // indeksdan keyin: boshqa qurilmaning bog'lashlari ko'rinadi
            if (Config.BackupJobs.Length > 0) await Phase("zaxiralash", () => RunBackupsAsync(null, ct)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException) { Message = LogRedactor.Redact(e.Message); _log("Sinxronlash xatosi: " + Message); }
    }

    /// <summary>Sinxronlash bosqichini bajaradi; xato bo'lsa qaysi bosqichda bo'lganini log'ga yozadi (xato yuqoriga uzatiladi).</summary>
    private Task Phase<T>(string name, Func<Task<T>> op) => Phase(name, (Func<Task>)(() => op()));

    private async Task Phase(string name, Func<Task> op)
    {
        try { await op().ConfigureAwait(false); }
        catch (Exception e) when (e is not OperationCanceledException) { _log($"Sinxronlash bosqichida xato [{name}]: {e.GetType().Name}: {LogRedactor.Redact(e.Message)}"); throw; }
    }

    /// <summary>Davriy fon sinxronlash (Config.SyncIntervalSeconds > 0 bo'lsa). Xatolar loopni to'xtatmaydi.</summary>
    private void StartSyncLoop()
    {
        if ((Config.SyncIntervalSeconds <= 0 && SyncSchedule.Next(DateTime.Now, Config.DailySyncTime) is null) || _syncLoopTask is { IsCompleted: false }) return;
        _syncLoop = new CancellationTokenSource();
        var ct = _syncLoop.Token; var period = TimeSpan.FromSeconds(Math.Max(Config.SyncIntervalSeconds, 15));
        string daily = Config.DailySyncTime; bool periodic = Config.SyncIntervalSeconds > 0;
        if (!periodic)
        {
            _syncLoopTask = Task.Run(async () =>
            {
                try { await DailyLoopAsync(daily, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
            });
            return;
        }
        _syncLoopTask = Task.Run(async () =>
        {
            using var timer = new PeriodicTimer(period);
            try
            {
                // yangi qurilmada fayllar 5 daqiqa kutmasdan ko'rinishi uchun: ulangandan keyin darhol bir marta sinxronlaymiz
                await SyncTickAsync(ct).ConfigureAwait(false);
                var dailyTask = SyncSchedule.Next(DateTime.Now, daily) is null ? Task.CompletedTask : DailyLoopAsync(daily, ct);
                while (await timer.WaitForNextTickAsync(ct).ConfigureAwait(false)) await SyncTickAsync(ct).ConfigureAwait(false);
                await dailyTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
        });
    }

    /// <summary>Har kuni belgilangan vaqtda sinxronlaydi (kompyuter uxlab qolsa, uyg'ongach ham o'sha kunning vaqti o'tgan bo'lsa keyingi kunga o'tadi).</summary>
    private async Task DailyLoopAsync(string time, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && SyncSchedule.Next(DateTime.Now, time) is { } at)
        {
            _log($"Kunlik sinxronlash rejalashtirildi: {at:yyyy-MM-dd HH:mm}.");
            while (DateTime.Now < at) await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, Math.Max(1, (at - DateTime.Now).TotalSeconds))), ct).ConfigureAwait(false);
            _log("Kunlik sinxronlash boshlandi.");
            await SyncTickAsync(ct).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(61), ct).ConfigureAwait(false); // bir daqiqada ikki marta ishga tushmasin
        }
    }

    // ---------------- papkani zaxiralash ----------------
    private ShareServer? _shareServer;
    private ShareStore? _shareStore;
    /// <summary>Ulashish xizmati (disk ulangach mavjud).</summary>
    public ShareService? Share { get; private set; }

    private void StartShare()
    {
        if (_engine is null) return;
        try
        {
            _shareStore ??= new ShareStore(Path.Combine(_paths.AccountDir(AccountId), "shares.json"));
            _shareServer = new ShareServer(_engine, _shareStore, _log);
            _shareServer.Start(Config.SharePort, Config.ShareLan);
        }
        catch (IOException e) { _log("Ulashish serveri ishga tushmadi: " + e.Message); _shareServer = null; }
        Share = new ShareService(_engine, _shareStore!, _shareServer);
    }

    private BackupRunner? _backup;
    private BackupWatcher? _backupWatcher;
    private readonly SemaphoreSlim _backupGate = new(1, 1);
    private string? _backupStatus;
    /// <summary>Oxirgi zaxiralash natijasi (oynada ko'rsatiladi).</summary>
    public string? BackupStatus { get => _backupStatus; private set => SetProperty(ref _backupStatus, value); }

    /// <summary>Zaxira vazifalarini bajaradi (only — faqat shu vazifa). Bir vaqtda faqat bitta ishga tushadi; xato bitta vazifani to'xtatadi, boshqalarni emas.</summary>
    public async Task RunBackupsAsync(Guid? only, CancellationToken ct = default)
    {
        if (_backup is null || State != AppState.Mounted) return;
        await _backupGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var job in Config.BackupJobs.Where(j => j.Enabled && (only is null || j.Id == only)))
            {
                try
                {
                    var r = await _backup.RunAsync(job, ct).ConfigureAwait(false);
                    BackupStatus = Strings.BackupResult(job.Target, r.Copied, r.Unchanged, r.Deleted, r.Skipped);
                }
                catch (DirectoryNotFoundException) { BackupStatus = Strings.BackupSourceMissing(job.Source); _log($"Zaxira '{job.Target}': manba papka topilmadi ({job.Source}) — hech narsa o'chirilmadi."); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { BackupStatus = Strings.BackupFailed(job.Target, LogRedactor.Redact(e.Message)); _log($"Zaxira '{job.Target}' xatosi: {LogRedactor.Redact(e.Message)}"); }
            }
        }
        finally { _backupGate.Release(); }
    }

    /// <summary>Vazifalar ro'yxatini saqlaydi va kuzatuvchilarni yangilaydi.</summary>
    public void SetBackupJobs(IEnumerable<BackupJob> jobs)
    {
        ApplySettings(Config with { BackupJobs = [.. jobs] });
        RestartBackupWatchers();
    }

    private void RestartBackupWatchers()
    {
        _backupWatcher?.Dispose(); _backupWatcher = null;
        if (Config.BackupJobs.Length == 0 || State != AppState.Mounted) return;
        _backupWatcher = new BackupWatcher(Config.BackupJobs, id => _ = RunBackupsAsync(id), TimeSpan.FromSeconds(20));
    }

    /// <summary>Bitta davriy sinxronlash qadami: kutayotgan yuklashlar + indeks almashish. Xatolar log'ga yoziladi.</summary>
    public async Task SyncTickAsync(CancellationToken ct = default)
    {
        if (State != AppState.Mounted || _engine is null) return;
        try
        {
            await Phase("yuklash navbati", () => _engine.RunOutboxAsync(ct)).ConfigureAwait(false);
            await Phase("o'chirilganlarni tozalash", () => _engine.PurgeDeletedAsync(ct)).ConfigureAwait(false); // o'chirilgan fayllarni Telegram'dan ham tozalash
            if (Config.RemoveDeletedFromTelegram) await Phase("Telegram'da o'chirilganlarni tekshirish", () => _engine.RemoveVanishedAsync(ct)).ConfigureAwait(false); // Telegram'da o'chirilganlar diskdan ham ketadi
            if (Config.ImportChannelFiles) await Phase("kanal fayllarini import qilish", () => _engine.ImportForeignAsync(ct)).ConfigureAwait(false); // kanalga forward qilingan fayllar
            await Phase("indeks almashish", () => SyncIndexAsync(ct)).ConfigureAwait(false);
            if (Config.SyncChannelFolders) await Phase("papka kanallari", () => _engine.SyncChannelFoldersAsync(ct)).ConfigureAwait(false); // indeksdan keyin: boshqa qurilmaning bog'lashlari ko'rinadi
            if (Config.BackupJobs.Length > 0) await Phase("zaxiralash", () => RunBackupsAsync(null, ct)).ConfigureAwait(false);
        }
        catch (Exception e) when (e is not OperationCanceledException) { _log("Davriy sinxronlash xatosi: " + LogRedactor.Redact(e.Message)); }
    }

    /// <summary>Indeksni boshqa qurilmalar bilan sinxronlaydi: avval ularnikini oladi, keyin o'zinikini kanalga qo'yadi.</summary>
    public async Task<PullResult> SyncIndexAsync(CancellationToken ct = default)
    {
        if (_sync is null) return new PullResult(0, 0, 0);
        var res = await _sync.PullAsync(ct).ConfigureAwait(false);
        _log($"Indeks sinxronlash: qurilma id={Config.DeviceId:N}, boshqa qurilmalardan o'qildi={res.DevicesRead}, birlashtirildi={res.Merged}, o'tkazib yuborildi={res.Skipped}.");
        await _sync.PushAsync(ct).ConfigureAwait(false);
        if (res.Skipped > 0) Message = Strings.RemoteIndexEncrypted;
        return res;
    }

    /// <summary>Yangi qurilmada: kanaldagi kalit bundle'ini parol bilan ochadi va shifrlashni shu qurilmada yoqadi. Parol noto'g'ri yoki bundle yo'q bo'lsa false.</summary>
    public async Task<bool> RestoreKeyFromChannelAsync(string password, CancellationToken ct = default)
    {
        if (_vault is null || string.IsNullOrEmpty(password)) return false;
        KeyBundle? bundle;
        if (_sync is not null) bundle = await _sync.FetchKeyBundleAsync(ct).ConfigureAwait(false);
        else if (_gateway is not null) // diskni ulash indeks kaliti yo'qligi sababli to'xtagan: vaqtinchalik indeks bilan kanaldan bundle'ni olamiz
        {
            var channel = await _gateway.EnsureChannelAsync(Config.ControlChannelTitle, ct).ConfigureAwait(false);
            var tmp = Path.Combine(Path.GetTempPath(), "tgdisk-keyfetch-" + Guid.NewGuid().ToString("N"));
            try
            {
                using var tmpMeta = new MetadataStore(tmp, Guid.NewGuid());
                bundle = await new IndexSync(tmpMeta, _gateway, channel, Guid.NewGuid(), new FloodPolicy()).FetchKeyBundleAsync(ct).ConfigureAwait(false);
            }
            finally { try { Directory.Delete(tmp, true); } catch (IOException) { } }
        }
        else return false;
        if (bundle is null) return false;
        byte[] master;
        try { master = await Task.Run(() => bundle.Unwrap(password), ct).ConfigureAwait(false); }
        catch (System.Security.Cryptography.CryptographicException) { return false; }
        _vault.Set(KeyBundleName, bundle.ToJson());
        ApplyMasterKey(master, true);
        Message = null;
        await RetryIfKeyWasRequiredAsync(ct).ConfigureAwait(false);
        return true;
    }

    /// <summary>Tiklash kaliti (64 belgi) + yangi parol bilan shifrlashni shu qurilmada tiklaydi (parol/kanal bundle'i bo'lmaganda ham ishlaydi).</summary>
    public async Task<bool> RestoreFromRecoveryKeyAsync(string recoveryKey, string newPassword, CancellationToken ct = default)
    {
        bool wasRequired = KeyRequired;
        if (!await Task.Run(() => RestoreFromRecoveryKey(recoveryKey, newPassword), ct).ConfigureAwait(false)) return false;
        await RetryIfKeyWasRequiredAsync(ct).ConfigureAwait(false);
        if (wasRequired && State != AppState.Mounted)
        {
            // kalit mahalliy indeksni ocholmadi (noto'g'ri kalit): vault'ni qayta urinish mumkin bo'lishi uchun tozalaymiz
            _vault!.Remove(KeyMaster); _vault.Remove(KeyBundleName); _vault.Remove(KeyEncryptNew);
            KeyRequired = true; Message = Strings.IndexKeyRequired;
            return false;
        }
        return true;
    }

    private async Task RetryIfKeyWasRequiredAsync(CancellationToken ct)
    {
        if (!KeyRequired || State != AppState.Error) return;
        KeyRequired = false;
        await RetryAsync(ct).ConfigureAwait(false);
    }

    /// <summary>Xavfsiz uzish: avval kutayotgan yuklashlar, keyin disk, keyin sessiya.</summary>
    /// <summary>Chiqishda kichik yuklashlarni tugatish uchun muhlat; undan keyin yuklash bekor qilinadi.</summary>
    public TimeSpan StopGracePeriod { get; set; } = TimeSpan.FromSeconds(8);
    /// <summary>Bekor qilingandan keyin uzish tugashini kutish chegarasi.</summary>
    public TimeSpan StopHardLimit { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Chiqishda yakuniy sinxronlash (o'chirilganlarni kanaldan tozalash + indeksni almashish) uchun chegara.</summary>
    public TimeSpan StopSyncLimit { get; set; } = TimeSpan.FromSeconds(6);

    public async Task StopAsync()
    {
        if (State is AppState.Stopped or AppState.Stopping) return;
        State = AppState.Stopping;
        try
        {
            _backupWatcher?.Dispose(); _backupWatcher = null;
            if (_shareServer is not null) { await _shareServer.DisposeAsync().ConfigureAwait(false); _shareServer = null; }
            Share = null;
            if (_syncLoop is not null) { _syncLoop.Cancel(); try { await (_syncLoopTask ?? Task.CompletedTask).ConfigureAwait(false); } catch (OperationCanceledException) { } }
            // Muloyim to'xtatish: kichik fayllar yuklanib ulgurishi uchun qisqa muhlat; katta yuklash tugamasa BEKOR qilinadi
            // (fayl staging/outbox'da qoladi va keyingi ishga tushirishda davom etadi) — dastur hech qachon yuklash tugashini kutib qotib qolmaydi.
            var graceful = Task.Run(async () =>
            {
                if (_host is not null) await _host.UnmountAsync(CancellationToken.None).ConfigureAwait(false); // ichida FlushAll
                if (_engine is not null)
                    try { await _engine.RunOutboxAsync().ConfigureAwait(false); }
                    catch (OperationCanceledException) { }
                    catch (Exception e) { _log("Chiqishda yuklash xatosi: " + e.Message); }
            });
            if (await Task.WhenAny(graceful, Task.Delay(StopGracePeriod)).ConfigureAwait(false) != graceful)
            {
                _log($"Chiqish: yuklash {StopGracePeriod.TotalSeconds:0} soniyada tugamadi — bekor qilinmoqda (fayl keyingi ishga tushirishda davom etadi).");
                _engine?.CancelUploads();
                if (await Task.WhenAny(graceful, Task.Delay(StopHardLimit)).ConfigureAwait(false) != graceful)
                    _log("Chiqish: uzish tugamadi, majburan davom etilmoqda.");
            }
            // Yakuniy sinxronlash: yopishdan oldin indeks (papka/nom/o'chirish o'zgarishlari) va o'chirilgan fayllar Telegram'ga yetib boradi.
            // Qisqa chegara bilan — katta yuklash kabi qotib qolmaydi.
            if (_engine is not null && _sync is not null)
            {
                using var syncCts = new CancellationTokenSource(StopSyncLimit);
                try
                {
                    await _engine.PurgeDeletedAsync(syncCts.Token).ConfigureAwait(false);
                    await SyncIndexAsync(syncCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) { _log("Chiqish: yakuniy sinxronlash vaqt chegarasida tugamadi (keyingi ishga tushirishda davom etadi)."); }
                catch (Exception e) { _log("Chiqishda sinxronlash xatosi: " + LogRedactor.Redact(e.Message)); }
            }
            if (_engine is not null)
            {
                if (_engine.PendingUploads > 0) Message = Strings.PendingUploadsLeft(_engine.PendingUploads);
                if (graceful.IsCompleted)
                {
                    try { _engine.ClearCaches(); _log("Chiqish: kesh tozalandi (yuklanmagan fayllar saqlandi)."); }
                    catch (Exception e) { _log("Keshni tozalab bo'lmadi: " + e.Message); }
                    await _engine.DisposeAsync().ConfigureAwait(false);
                }
            }
            _fs?.Dispose(); _meta?.Dispose();
            if (_gateway is not null) await _gateway.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception e) { _log("Uzishda xato: " + e.Message); }
        finally { _vault?.Lock(); State = AppState.Stopped; }
    }

    private void Fail(Exception e)
    {
        KeyRequired = e is InvalidDataException && e.Message.Contains("kalit", StringComparison.OrdinalIgnoreCase);
        if (KeyRequired) { Message = Strings.IndexKeyRequired; _log("Xato: indeks shifrlangan, kalit yo'q — Shifrlash... oynasida kalitni tiklang."); State = AppState.Error; return; }
        Message = LogRedactor.Redact(e.Message);
        _log($"Xato: {e.GetType().Name}: {Message}");
        State = AppState.Error;
    }
}
