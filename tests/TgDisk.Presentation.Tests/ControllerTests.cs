using TgDisk.Infrastructure;
using TgDisk.Mount;
using TgDisk.Presentation;

namespace TgDisk.Presentation.Tests;

public class ControllerTests
{
    [Fact]
    public async Task NoVault_NeedsLogin()
    {
        using var sb = new Sandbox();
        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.Equal(AppState.NeedsLogin, c.State);
    }

    [Fact]
    public async Task MachineVault_WithKeys_MountsDriveAutomatically()
    {
        using var sb = new Sandbox();
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.Equal(AppState.Mounted, c.State);
        Assert.True(sb.Hosts.Host.IsMounted);
        Assert.Equal("T:", sb.Hosts.Host.Options!.DriveLetter);
        Assert.Equal(1L << 40, sb.Hosts.Host.Options.TotalSizeBytes);
    }

    [Fact]
    public async Task PortableVault_NeedsUnlock_WrongPasswordRejected_RightMounts()
    {
        using var sb = new Sandbox();
        var v = sb.Env.CreatePortableVault("parol-12345");
        v.Set("api_id", "1"); v.Set("api_hash", "0123456789abcdef0123456789abcdef"); v.Set("phone", "+998901234567"); v.Lock();
        sb.Env.Tg.SessionExists = true;

        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.Equal(AppState.NeedsUnlock, c.State);
        Assert.False(await c.TryUnlockAsync("xato"));
        Assert.Equal(AppState.NeedsUnlock, c.State);
        Assert.NotNull(c.Message);
        Assert.True(await c.TryUnlockAsync("parol-12345"));
        Assert.Equal(AppState.Mounted, c.State);
        Assert.Null(c.Message);
    }

    [Fact]
    public async Task VaultFromAnotherMachine_NeedsLoginWithExplanation()
    {
        using var sb = new Sandbox();
        sb.SeedMachineVault(); sb.Env.MachineOpenable = false;
        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.Equal(AppState.NeedsLogin, c.State);
        Assert.Contains("boshqa kompyuter", c.Message);
    }

    [Fact]
    public async Task ExpiredSession_NeedsLogin()
    {
        using var sb = new Sandbox();
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = false;
        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.Equal(AppState.NeedsLogin, c.State);
        Assert.False(sb.Hosts.Host.IsMounted);
    }

    [Fact]
    public async Task MissingKeys_NeedsLogin()
    {
        using var sb = new Sandbox();
        sb.SeedMachineVault(withKeys: false);
        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.Equal(AppState.NeedsLogin, c.State);
    }

    [Fact]
    public async Task WinFspMissing_ThenInstalled_RetryMounts()
    {
        using var sb = new Sandbox();
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        sb.Hosts.Install = null;
        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.Equal(AppState.NeedsWinFsp, c.State);
        Assert.False(sb.Hosts.Host.IsMounted);

        sb.Hosts.Install = new WinFspInstall("x", "x", new Version(2, 1));
        await c.RetryAsync();
        Assert.Equal(AppState.Mounted, c.State);
    }

    [Fact]
    public async Task OldWinFsp_IsRejected()
    {
        using var sb = new Sandbox();
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        sb.Hosts.Install = new WinFspInstall("x", "x", new Version(1, 12));
        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.Equal(AppState.NeedsWinFsp, c.State);
        Assert.Contains("eskirgan", c.Message);
    }

    [Fact]
    public async Task WizardResult_CompletesLoginAndMounts()
    {
        using var sb = new Sandbox();
        var w = new LoginWizardViewModel(sb.Env) { Accepted = true };
        var c = sb.Controller();
        await c.InitializeAsync();
        LoginResult? r = null; w.Completed += x => r = x;
        await w.NextCommand.ExecuteAsync(null); await w.NextCommand.ExecuteAsync(null);
        w.ApiId = "7"; w.ApiHash = "0123456789abcdef0123456789abcdef"; await w.NextCommand.ExecuteAsync(null);
        w.Phone = "+998901234567"; await w.NextCommand.ExecuteAsync(null);
        w.Code = "12345"; await w.NextCommand.ExecuteAsync(null); await w.NextCommand.ExecuteAsync(null);
        await c.CompleteLoginAsync(r!);
        Assert.Equal(AppState.Mounted, c.State);
    }

    [Fact]
    public async Task MountFailure_BecomesError_WithRedactedMessage()
    {
        using var sb = new Sandbox();
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true; sb.Hosts.Host.FailMount = true;
        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.Equal(AppState.Error, c.State);
        Assert.DoesNotContain("0123456789abcdef", c.Message);
        Assert.DoesNotContain(sb.Log, l => l.Contains("0123456789abcdef"));
    }

    [Fact]
    public async Task EndToEnd_WriteThroughMountedFs_StopUploadsPendingFiles()
    {
        using var sb = new Sandbox();
        sb.Config = sb.Config with { FlushDelaySeconds = 3600 }; // debounce: faqat chiqishda yuboriladi
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        var c = sb.Controller();
        await c.InitializeAsync();
        var fs = sb.Hosts.Host.Fs!;

        Assert.Equal(FsStatus.Success, fs.Create(@"\salom.txt", false, 0, out var h, out _));
        fs.Write(h!, 0, "salom dunyo"u8, false, false, out _, out _);
        fs.Cleanup(h!, @"\salom.txt", false);
        Assert.Equal(1, fs.PendingFlushes);

        await c.StopAsync();
        Assert.Equal(AppState.Stopped, c.State);
        Assert.False(sb.Hosts.Host.IsMounted);
        var msgs = new List<TgDisk.Telegram.ChannelMessage>();
        var ch = await sb.Env.Tg.EnsureChannelAsync("TgDisk", default);
        await foreach (var m in sb.Env.Tg.ReadHistoryAsync(ch, 0, default)) if (m.FileName != "tgdisk-index.bin") msgs.Add(m); // indeks xabarini (fon sinxronlash qo'yadi) hisobga olmaymiz
        Assert.Single(msgs);
        Assert.Equal("salom.txt", msgs[0].FileName);
    }

    [Fact]
    public async Task Stop_PushesIndexAndPurgesDeletedBeforeClosing()
    {
        using var sb = new Sandbox();
        sb.Config = sb.Config with { SyncIntervalSeconds = 0 }; // davriy sinxronlash yo'q: faqat chiqishdagi yakuniy sinxronlash
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        var c = sb.Controller();
        await c.InitializeAsync();
        var fs = sb.Hosts.Host.Fs!;
        Assert.Equal(FsStatus.Success, fs.Create(@"\Papka", true, 0, out _, out _));
        await c.StopAsync();
        var ch = await sb.Env.Tg.EnsureChannelAsync("TgDisk", default);
        Assert.NotNull(sb.Env.Tg.PinnedMessage(ch)); // indeks yopishdan oldin kanalga yuborilgan
    }

    [Fact]
    public async Task SyncNow_FlushesPending()
    {
        using var sb = new Sandbox();
        sb.Config = sb.Config with { FlushDelaySeconds = 3600 };
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        var c = sb.Controller(); await c.InitializeAsync();
        var fs = sb.Hosts.Host.Fs!;
        fs.Create(@"\a", false, 0, out var h, out _);
        fs.Write(h!, 0, [1], false, false, out _, out _); fs.Cleanup(h!, @"\a", false);
        await c.SyncNowAsync();
        Assert.Equal(0, fs.PendingFlushes);
        Assert.Equal(0, c.PendingUploads);
        await c.StopAsync();
    }
}

public class ConfigAndTrayTests
{
    [Fact]
    public void Config_CreatedOnce_DeviceIdIsStable_AndNormalized()
    {
        var p = Path.Combine(Path.GetTempPath(), "cfg-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var a = AppConfigStore.LoadOrCreate(p);
            var b = AppConfigStore.LoadOrCreate(p);
            Assert.Equal(a.DeviceId, b.DeviceId);

            File.WriteAllText(p, "{\"DriveLetter\":\"zzz\",\"ChunkSizeMiB\":99999,\"CacheMaxGiB\":-5,\"Language\":\"de\"}");
            var c = AppConfigStore.LoadOrCreate(p);
            Assert.Equal("T:", c.DriveLetter); Assert.Equal(3900, c.ChunkSizeMiB);
            Assert.Equal(128, new AppConfig().ChunkSizeMiB);
            Assert.Equal(128, (new AppConfig { ChunkSizeMiB = 512 }).Normalize().ChunkSizeMiB); // eski standart 512 -> 128
            Assert.Equal(256, (new AppConfig { ChunkSizeMiB = 256 }).Normalize().ChunkSizeMiB);
            Assert.Equal(0, c.CacheMaxGiB); Assert.Equal("uz", c.Language);
        }
        finally { File.Delete(p); }
    }

    [Fact]
    public void Config_CorruptFile_FallsBackToDefaults()
    {
        var p = Path.GetTempFileName();
        try { File.WriteAllText(p, "{{{ buzilgan"); Assert.Equal("T:", AppConfigStore.LoadOrCreate(p).DriveLetter); }
        finally { File.Delete(p); }
    }

    [Fact]
    public void TrayMenu_EnablesDriveActionsOnlyWhenMounted()
    {
        var off = TrayMenuModel.Build(AppState.NeedsLogin, 0);
        Assert.False(off.Single(i => i.Action == TrayAction.OpenDrive).Enabled);
        Assert.False(off.Single(i => i.Action == TrayAction.SyncNow).Enabled);
        Assert.True(off.Single(i => i.Action == TrayAction.Quit).Enabled);
        var on = TrayMenuModel.Build(AppState.Mounted, 3);
        Assert.True(on.Single(i => i.Action == TrayAction.SyncNow).Enabled);
        Assert.Contains("(3)", on.Single(i => i.Action == TrayAction.SyncNow).Text);
    }

    [Fact]
    public void TrayTooltip_FitsNotifyIconLimit() =>
        Assert.True(TrayMenuModel.Tooltip(AppState.NeedsWinFsp, 123456).Length <= 63);
}
