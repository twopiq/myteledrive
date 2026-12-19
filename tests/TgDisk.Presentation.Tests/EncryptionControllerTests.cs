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
