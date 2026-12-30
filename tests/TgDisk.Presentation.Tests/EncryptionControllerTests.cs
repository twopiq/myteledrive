using TgDisk.Core.Crypto;
using TgDisk.Infrastructure;
using TgDisk.Presentation;

namespace TgDisk.Presentation.Tests;

public class EncryptionControllerTests
{
    private static async Task<(Sandbox Sb, AppController C)> MountedAsync()
    {
        var sb = new Sandbox();
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        var c = sb.Controller();
        c.KdfParams = new Argon2Params(1024, 1, 1);
        await c.InitializeAsync();
        Assert.Equal(AppState.Mounted, c.State);
        return (sb, c);
    }

    [Fact]
    public async Task Enable_ReturnsRecoveryKey_AndPersists_AcrossRestart()
    {
        var (sb, c) = await MountedAsync();
        using var _ = sb;
        Assert.False(c.EncryptionEnabled);
        var rk = c.EnableEncryption("parol-1");
        Assert.NotNull(KeyBundle.TryParseRecoveryKey(rk));
        Assert.True(c.EncryptionEnabled);
        Assert.True(c.EncryptNewFiles);
        Assert.Throws<InvalidOperationException>(() => c.EnableEncryption("boshqa"));
        await c.StopAsync();

        var c2 = sb.Controller();
        await c2.InitializeAsync(); // indeks endi shifrlangan holda ochilishi kerak
        Assert.Equal(AppState.Mounted, c2.State);
        Assert.True(c2.EncryptionEnabled);
        Assert.Equal(rk, c2.ShowRecoveryKey("parol-1"));
    }

    [Fact]
    public async Task EncryptedLocalIndex_WithoutKey_CanBeRestoredByRecoveryKey()
    {
        var (sb, c) = await MountedAsync();
        using var _ = sb;
        var rk = c.EnableEncryption("parol-1");
        var n = c.Engine!.CreateFile(@"\a.txt");
        await c.Engine.PrepareWriteAsync(n.Id, true); c.Engine.Write(n.Id, 0, new byte[100]); await c.Engine.FlushAsync(n.Id);
        await c.StopAsync();

        // boshqa Windows foydalanuvchisi / qayta kirish: vault yangi, lekin mahalliy indeks shifrlangan
        var v = sb.Env.OpenMachineVault()!;
        v.Remove("master_key"); v.Remove("key_bundle"); v.Remove("encrypt_new");

        var c2 = sb.Controller();
        c2.KdfParams = new Argon2Params(1024, 1, 1);
        await c2.InitializeAsync();
        Assert.Equal(AppState.Error, c2.State);
        Assert.True(c2.KeyRequired);

        var wrong = KeyBundle.ExportRecoveryKey(new byte[32]);
        Assert.False(await c2.RestoreFromRecoveryKeyAsync(wrong, "yangi-parol-1"));
        Assert.True(c2.KeyRequired);
        Assert.False(c2.EncryptionEnabled); // noto'g'ri kalit saqlanib qolmadi

        Assert.True(await c2.RestoreFromRecoveryKeyAsync(rk, "yangi-parol-1"));
        Assert.Equal(AppState.Mounted, c2.State);
        Assert.NotNull(c2.Engine!.Stat(@"\a.txt"));
    }

    [Fact]
    public async Task DisableEncryption_ConvertsFilesToPlain_RemovesKey_AndSurvivesRestart()
    {
        var (sb, c) = await MountedAsync();
        using var _ = sb;
        c.EnableEncryption("parol-1");
        var engine = c.Engine!;
        var data = System.Security.Cryptography.RandomNumberGenerator.GetBytes(300_000);
        var n = engine.CreateFile(@"\secret.bin");
        await engine.PrepareWriteAsync(n.Id, true); engine.Write(n.Id, 0, data); await engine.FlushAsync(n.Id);
        Assert.True(engine.Get(n.Id)!.Current!.Encrypted);

        await Assert.ThrowsAnyAsync<System.Security.Cryptography.CryptographicException>(() => c.DisableEncryptionAsync("xato"));
        Assert.True(c.EncryptionEnabled);

        Assert.Equal(1, await c.DisableEncryptionAsync("parol-1"));
        Assert.False(c.EncryptionEnabled);
        Assert.False(engine.Get(n.Id)!.Current!.Encrypted);
        var back = new byte[data.Length];
        Assert.Equal(data.Length, await engine.ReadAsync(n.Id, 0, back));
        Assert.Equal(data, back);
        await c.StopAsync();

        var c2 = sb.Controller();
        await c2.InitializeAsync();
        Assert.Equal(AppState.Mounted, c2.State);
        Assert.False(c2.EncryptionEnabled);
    }

    [Fact]
    public async Task ChangePassword_WrongOldFails_NewWorks()
    {
        var (sb, c) = await MountedAsync();
        using var _ = sb;
        var rk = c.EnableEncryption("eski");
        Assert.Null(c.ShowRecoveryKey("")); // bo'sh parol qulamasligi kerak
        Assert.False(c.ChangeEncryptionPassword("", "yangi"));
        Assert.False(c.ChangeEncryptionPassword("xato", "yangi"));
        Assert.True(c.ChangeEncryptionPassword("eski", "yangi"));
        Assert.Null(c.ShowRecoveryKey("eski"));
        Assert.Equal(rk, c.ShowRecoveryKey("yangi"));
    }

    [Fact]
    public async Task ToggleEncryptNew_Persists()
    {
        var (sb, c) = await MountedAsync();
        using var _ = sb;
        c.EnableEncryption("p");
        c.SetEncryptNewFiles(false);
        Assert.False(c.EncryptNewFiles);
        Assert.True(c.EncryptionEnabled);
        c.SetEncryptNewFiles(true);
        Assert.True(c.EncryptNewFiles);
    }

    [Fact]
    public async Task RestoreFromRecoveryKey_RejectsForeignKey_AcceptsRightOne()
    {
        var (sb, c) = await MountedAsync();
        using var _ = sb;
        var rk = c.EnableEncryption("eski");
        var foreign = KeyBundle.ExportRecoveryKey(KeyHierarchy.NewMasterKey());
        Assert.False(c.RestoreFromRecoveryKey(foreign, "x"));
        Assert.False(c.RestoreFromRecoveryKey("axmoqlik", "x"));
        Assert.True(c.RestoreFromRecoveryKey(rk, "butunlay-yangi"));
        Assert.Null(c.ShowRecoveryKey("eski"));
        Assert.Equal(rk, c.ShowRecoveryKey("butunlay-yangi"));
    }

    [Fact]
    public async Task Methods_RequireEnabledEncryption()
    {
        var (sb, c) = await MountedAsync();
        using var _ = sb;
        Assert.Throws<InvalidOperationException>(() => c.SetEncryptNewFiles(true));
        Assert.False(c.ChangeEncryptionPassword("a", "b"));
        Assert.Null(c.ShowRecoveryKey("a"));
    }
}

public class SyncControllerTests
{
    [Fact]
    public async Task SyncNow_PushesIndexToChannel()
    {
        using var sb = new Sandbox();
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.Equal(AppState.Mounted, c.State);
        await c.SyncNowAsync();
        var ch = await sb.Env.Tg.EnsureChannelAsync(sb.Config.ControlChannelTitle, default);
        Assert.NotNull(sb.Env.Tg.PinnedMessage(ch));
        Assert.Equal(0, (await c.SyncIndexAsync()).Merged);
    }

    [Fact]
    public async Task RestoreKeyFromChannel_WithoutBundle_ReturnsFalse()
    {
        using var sb = new Sandbox();
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.False(await c.RestoreKeyFromChannelAsync("x"));
    }

    [Fact]
    public async Task RestoreKeyFromChannel_AfterEnableOnAnotherDevice_Works()
    {
        using var sb = new Sandbox();
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        var c = sb.Controller();
        c.KdfParams = new TgDisk.Core.Crypto.Argon2Params(1024, 1, 1);
        await c.InitializeAsync();
        var rk = c.EnableEncryption("parol");
        await c.SyncNowAsync();
        Assert.NotNull(rk);
        Assert.False(await c.RestoreKeyFromChannelAsync("noto'g'ri"));
        Assert.True(await c.RestoreKeyFromChannelAsync("parol"));
        Assert.Equal(rk, c.ShowRecoveryKey("parol"));
    }
}

public class PeriodicSyncTests
{
    [Fact]
    public void Config_SyncInterval_Normalizes()
    {
        Assert.Equal(300, new AppConfig().Normalize().SyncIntervalSeconds);
        Assert.Equal(0, (new AppConfig { SyncIntervalSeconds = -5 }).Normalize().SyncIntervalSeconds);
        Assert.Equal(15, (new AppConfig { SyncIntervalSeconds = 2 }).Normalize().SyncIntervalSeconds);
    }

    [Fact]
    public async Task Tick_PushesIndex_AndSwallowsErrors_AndStopCancelsLoop()
    {
        using var sb = new Sandbox();
        sb.Config = sb.Config with { SyncIntervalSeconds = 15 };
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.Equal(AppState.Mounted, c.State);
        await c.SyncTickAsync();
        var ch = await sb.Env.Tg.EnsureChannelAsync(sb.Config.ControlChannelTitle, default);
        Assert.NotNull(sb.Env.Tg.PinnedMessage(ch));

        sb.Env.Tg.TransientNext = 100; // tarmoq xatosi — tick tashqariga chiqarmasligi kerak
        await c.SyncTickAsync();
        Assert.Contains(sb.Log, l => l.Contains("Davriy sinxronlash xatosi"));
        sb.Env.Tg.TransientNext = 0;

        await c.StopAsync().WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(AppState.Stopped, c.State);
    }
}

public class FallbackModeTests
{
    private static async Task<(Sandbox Sb, AppController C)> StartAsync(Action<Sandbox> cfg)
    {
        var sb = new Sandbox();
        cfg(sb);
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        var c = sb.Controller();
        await c.InitializeAsync();
        return (sb, c);
    }

    [Fact]
    public async Task Auto_NoWinFsp_UsesFallback_AndExplains()
    {
        var (sb, c) = await StartAsync(s => { s.Hosts.Install = null; s.Hosts.Fallback = new FakeHost { AccessInfo = "http://127.0.0.1:1/x/" }; });
        using var _ = sb;
        Assert.Equal(AppState.Mounted, c.State);
        Assert.True(sb.Hosts.Fallback!.IsMounted);
        Assert.False(sb.Hosts.Host.IsMounted);
        Assert.Contains("http://127.0.0.1:1/x/", c.Message);
    }

    [Fact]
    public async Task Auto_NoWinFsp_MappedFallback_ShowsInfoMessage()
    {
        var (sb, c) = await StartAsync(s => { s.Hosts.Install = null; s.Hosts.Fallback = new FakeHost(); });
        using var _ = sb;
        Assert.Equal(AppState.Mounted, c.State);
        Assert.Contains("WebDAV", c.Message);
    }

    [Fact]
    public async Task Auto_WithWinFsp_PrefersWinFsp()
    {
        var (sb, c) = await StartAsync(s => s.Hosts.Fallback = new FakeHost());
        using var _ = sb;
        Assert.True(sb.Hosts.Host.IsMounted);
        Assert.False(sb.Hosts.Fallback!.IsMounted);
        Assert.Null(c.Message);
    }

    [Fact]
    public async Task ForcedWebDav_UsesFallbackEvenWithWinFsp()
    {
        var (sb, c) = await StartAsync(s => { s.Config = s.Config with { MountMode = "webdav" }; s.Hosts.Fallback = new FakeHost(); });
        using var _ = sb;
        Assert.True(sb.Hosts.Fallback!.IsMounted);
        Assert.False(sb.Hosts.Host.IsMounted);
    }

    [Fact]
    public async Task WinFspOnlyMode_DoesNotFallBack()
    {
        var (sb, c) = await StartAsync(s => { s.Config = s.Config with { MountMode = "winfsp" }; s.Hosts.Install = null; s.Hosts.Fallback = new FakeHost(); });
        using var _ = sb;
        Assert.Equal(AppState.NeedsWinFsp, c.State);
        Assert.False(sb.Hosts.Fallback!.IsMounted);
    }

    [Fact]
    public async Task CloudMode_UsesCloudHost_WithoutWinFsp_AndPassesRootDir()
    {
        var (sb, c) = await StartAsync(s => { s.Config = s.Config with { MountMode = "cloud", CloudRoot = @"D:\Sync" }; s.Hosts.Install = null; s.Hosts.Cloud = new FakeHost(); });
        using var _ = sb;
        Assert.Equal(AppState.Mounted, c.State);
        Assert.True(sb.Hosts.Cloud!.IsMounted);
        Assert.Equal(@"D:\Sync", sb.Hosts.Cloud.Options!.RootDir);
        Assert.Contains(@"D:\Sync", c.Message);
        Assert.False(sb.Hosts.Host.IsMounted);
    }

    [Fact]
    public async Task CloudMode_WithoutCloudHost_FallsBackToWinFsp()
    {
        var (sb, c) = await StartAsync(s => s.Config = s.Config with { MountMode = "cloud" });
        using var _ = sb;
        Assert.Equal(AppState.Mounted, c.State);
        Assert.True(sb.Hosts.Host.IsMounted);
    }

    [Fact]
    public void MountMode_Normalizes()
    {
        Assert.Equal("auto", new AppConfig { MountMode = "zzz" }.Normalize().MountMode);
        Assert.Equal("webdav", new AppConfig { MountMode = "webdav" }.Normalize().MountMode);
    }
}

/// <summary>Global Strings.Language ni o'zgartiradi — boshqa testlar bilan parallel ishlamasligi kerak.</summary>
[CollectionDefinition("global-language", DisableParallelization = true)]
public class GlobalLanguageCollection;

[Collection("global-language")]
public class LanguageSwitchTests
{
    [Fact]
    public void SetLanguage_AppliesPersistsAndNotifies()
    {
        using var sb = new Sandbox();
        var c = sb.Controller();
        var seen = new List<string>();
        c.LanguageChanged += seen.Add;
        var before = Strings.Language;
        try
        {
            c.SetLanguage("ru");
            Assert.Equal("ru", Strings.Language);
            Assert.Equal("ru", c.Config.Language);
            Assert.Equal("ru", AppConfigStore.LoadOrCreate(sb.Paths.Config).Language);
            c.SetLanguage("ru"); // o'zgarmadi — hodisa yo'q
            c.SetLanguage("xx"); // noma'lum -> uz
            Assert.Equal(["ru", "uz"], seen);
            Assert.Equal("uz", Strings.Language);
        }
        finally { Strings.Language = before; }
    }
}

public class UpdateControllerTests
{
    private sealed class FakeUpdates : TgDisk.Updates.IUpdateService
    {
        public TgDisk.Updates.ReleaseInfo? Release; public Exception? Fail; public string? SeenVersion;
        public Task<TgDisk.Updates.ReleaseInfo?> CheckAsync(string v, CancellationToken ct = default)
        { SeenVersion = v; if (Fail is not null) throw Fail; return Task.FromResult(Release); }
        public Task<string> DownloadAsync(TgDisk.Updates.ReleaseInfo r, string dest, IProgress<double>? p = null, CancellationToken ct = default)
        { if (Fail is not null) throw Fail; return Task.FromResult(Path.Combine(dest, r.Version.ToString(), "TgDisk")); }
    }

    private static TgDisk.Updates.ReleaseInfo Rel() => new(new TgDisk.Updates.SemVer(2, 0, 0, ""), "v2.0.0", "https://github.com/o/r/releases/tag/v2.0.0", "z.zip", "https://github.com/z", "https://github.com/s");

    [Fact]
    public async Task Check_sets_available_and_passes_current_version()
    {
        using var sb = new Sandbox(); var u = new FakeUpdates { Release = Rel() };
        var c = new AppController(sb.Paths, sb.Config, sb.Env, sb.Hosts, sb.Log.Add, u, "1.0.0");
        await c.CheckForUpdateAsync();
        Assert.Equal("1.0.0", u.SeenVersion); Assert.Equal("2.0.0", c.AvailableUpdate!.Version.ToString());
    }

    [Fact]
    public async Task Check_disabled_or_failing_is_silent()
    {
        using var sb = new Sandbox(); var u = new FakeUpdates { Release = Rel() };
        var off = new AppController(sb.Paths, sb.Config with { CheckUpdates = false }, sb.Env, sb.Hosts, sb.Log.Add, u, "1.0.0");
        await off.CheckForUpdateAsync(); Assert.Null(u.SeenVersion); Assert.Null(off.AvailableUpdate);
        u.Fail = new TgDisk.Updates.UpdateException("tarmoq");
        var on = new AppController(sb.Paths, sb.Config, sb.Env, sb.Hosts, sb.Log.Add, u, "1.0.0");
        await on.CheckForUpdateAsync(); Assert.Null(on.AvailableUpdate); Assert.Contains(sb.Log, l => l.Contains("tarmoq"));
    }

    [Fact]
    public async Task Download_reports_status_and_failure()
    {
        using var sb = new Sandbox(); var u = new FakeUpdates { Release = Rel() };
        var c = new AppController(sb.Paths, sb.Config, sb.Env, sb.Hosts, sb.Log.Add, u, "1.0.0");
        Assert.Null(await c.DownloadUpdateAsync()); // hali topilmagan
        await c.CheckForUpdateAsync();
        var dir = await c.DownloadUpdateAsync();
        Assert.EndsWith("TgDisk", dir); Assert.Contains("2.0.0", c.UpdateStatus);
        u.Fail = new TgDisk.Updates.UpdateException("SHA-256 mos kelmadi");
        Assert.Null(await c.DownloadUpdateAsync()); Assert.Contains("SHA-256", c.UpdateStatus);
    }

    [Fact]
    public void Defaults_are_safe() { var c = new AppConfig(); Assert.True(c.CheckUpdates); Assert.Equal("twopiq/myteledrive", c.UpdateRepo); }
}

public class UploadProgressTextTests
{
    private static TgDisk.Engine.UploadProgressInfo Up(double frac, TimeSpan? eta, int q = 0) =>
        new("film.mkv", TgDisk.Engine.UploadPhase.Uploading, (long)(frac * 2_000_000_000), 2_000_000_000, 5_000_000, eta, q, 0);

    [Theory]
    [InlineData(5, "5 soniya")] [InlineData(90, "2 daq")] [InlineData(3000, "50 daq")] [InlineData(4500, "1 soat 15 daq")]
    public void Duration_uz(int secs, string expected)
    {
        using var _ = Strings.Override("uz");
        Assert.Equal(expected, UploadProgressText.Duration(TimeSpan.FromSeconds(secs)));
    }

    [Fact]
    public void Full_text_localized_and_contains_numbers()
    {
        using (Strings.Override("uz")) { var t = UploadProgressText.Full(Up(0.5, TimeSpan.FromMinutes(7), 2)); Assert.Contains("50%", t); Assert.Contains("film.mkv", t); Assert.Contains("taxminan 7 daq qoldi", t); Assert.Contains("yana 2 ta", t); Assert.Contains("/s", t); }
        using (Strings.Override("en")) Assert.Contains("about 7 min left", UploadProgressText.Full(Up(0.5, TimeSpan.FromMinutes(7))));
        using (Strings.Override("ru")) Assert.Contains("осталось около 7 мин", UploadProgressText.Full(Up(0.5, TimeSpan.FromMinutes(7))));
    }

    [Fact]
    public void Unknown_eta_and_hashing_and_short()
    {
        using var _ = Strings.Override("uz");
        Assert.Contains("hisoblanmoqda", UploadProgressText.Full(Up(0.1, null)));
        var h = new TgDisk.Engine.UploadProgressInfo("a", TgDisk.Engine.UploadPhase.Hashing, 50, 100, 0, null, 0, 0);
        Assert.Contains("SHA-256", UploadProgressText.Full(h)); Assert.Equal("50%", UploadProgressText.Short(h));
        Assert.Equal("50% · ~7 daq", UploadProgressText.Short(Up(0.5, TimeSpan.FromMinutes(7))));
        Assert.True(TrayMenuModel.Tooltip(AppState.Mounted, 3, "50% · ~7 daq").Length <= 63);
    }
}

public class StopTests
{
    /// <summary>Regressiya (Windows'da topilgan): katta yuklash ketayotganda chiqish qotib qolardi.</summary>
    [Fact]
    public async Task Stop_DoesNotWaitForLongUpload_AndKeepsFileQueued()
    {
        using var sb = new Sandbox();
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        sb.Env.Tg.UploadGate = ct => Task.Delay(Timeout.Infinite, ct); // yuklash hech qachon tugamaydi
        var c = sb.Controller();
        c.StopGracePeriod = TimeSpan.FromMilliseconds(300); c.StopHardLimit = TimeSpan.FromSeconds(5); c.StopSyncLimit = TimeSpan.FromMilliseconds(300);
        await c.InitializeAsync();
        Assert.Equal(AppState.Mounted, c.State);

        var engine = c.Engine!;
        var n = engine.CreateFile("big.bin");
        await engine.PrepareWriteAsync(n.Id, true); engine.Write(n.Id, 0, new byte[1 << 20]);
        var upload = Task.Run(() => engine.FlushAsync(n.Id)); // abadiy bloklanadi
        await Task.Delay(300);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var stop = c.StopAsync();
        Assert.Same(stop, await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(15))));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"chiqish juda sekin: {sw.Elapsed}");
        Assert.Equal(AppState.Stopped, c.State);
        Assert.Equal(1, engine.PendingUploads); // fayl yo'qolmadi — keyingi ishga tushirishda davom etadi
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => upload);
    }

    [Fact]
    public async Task Stop_WithShortUploads_FinishesThemFirst()
    {
        using var sb = new Sandbox();
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        var c = sb.Controller();
        await c.InitializeAsync();
        var engine = c.Engine!;
        var n = engine.CreateFile("small.bin");
        await engine.PrepareWriteAsync(n.Id, true); engine.Write(n.Id, 0, new byte[1000]);
        await c.StopAsync();
        Assert.Equal(AppState.Stopped, c.State);
    }
}

public class EncryptionDisableFailureTests
{
    [Fact]
    public async Task FailedDisable_KeepsEncryptNewFilesOn()
    {
        var sb = new Sandbox(); using var _ = sb;
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        var c = sb.Controller(); c.KdfParams = new Argon2Params(1024, 1, 1);
        await c.InitializeAsync();
        c.EnableEncryption("parol-12345");
        Assert.True(c.EncryptNewFiles);
        await Assert.ThrowsAnyAsync<Exception>(() => c.DisableEncryptionAsync("noto'g'ri-parol"));   // parol xato: hech narsa o'zgarmasin
        Assert.True(c.EncryptNewFiles);
        // haqiqiy muvaffaqiyatsizlik: shifrlangan fayl bor, navbat to'xtatilgan -> qayta yuklanmaydi -> "hali shifrlangan"
        var n = c.Engine!.CreateFile(@"\a.bin");
        await c.Engine.PrepareWriteAsync(n.Id, true); c.Engine.Write(n.Id, 0, new byte[1000]); await c.Engine.FlushAsync(n.Id);
        for (int i = 0; i < 500 && c.Engine.PendingUploads > 0; i++) await Task.Delay(20);
        Assert.True(c.Engine.PendingUploads == 0);
        c.Engine.PauseQueue();
        await Assert.ThrowsAsync<IOException>(() => c.DisableEncryptionAsync("parol-12345"));
        Assert.True(c.EncryptionEnabled);
        Assert.True(c.EncryptNewFiles);                                                               // muvaffaqiyatsiz o'chirishdan keyin ham yangi fayllar shifrlanadi
        c.SetEncryptNewFiles(false);                                                                  // foydalanuvchi o'zi o'chirgan bo'lsa — o'chiq qoladi
        await Assert.ThrowsAnyAsync<Exception>(() => c.DisableEncryptionAsync("parol-12345"));
        Assert.False(c.EncryptNewFiles);
    }
}
