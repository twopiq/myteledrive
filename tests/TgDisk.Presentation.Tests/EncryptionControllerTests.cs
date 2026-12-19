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
    public async Task ChangePassword_WrongOldFails_NewWorks()
    {
        var (sb, c) = await MountedAsync();
        using var _ = sb;
        var rk = c.EnableEncryption("eski");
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
