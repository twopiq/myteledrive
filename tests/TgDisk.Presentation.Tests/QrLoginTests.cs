using TgDisk.Presentation;
using TgDisk.Telegram;

namespace TgDisk.Presentation.Tests;

public class QrLoginTests
{
    private static async Task<LoginWizardViewModel> ToPhoneAsync(Sandbox sb)
    {
        var w = new LoginWizardViewModel(sb.Env) { Accepted = true };
        await w.NextCommand.ExecuteAsync(null);
        await w.NextCommand.ExecuteAsync(null);
        w.ApiId = "12345"; w.ApiHash = "0123456789abcdef0123456789abcdef";
        await w.NextCommand.ExecuteAsync(null);
        Assert.Equal(WizardStep.Phone, w.Step);
        return w;
    }

    [Fact]
    public void QrMatrix_IsSquare_WithQuietZone_AndDeterministic()
    {
        var a = QrCode.Matrix("tg://login?token=ABC");
        var b = QrCode.Matrix("tg://login?token=ABC");
        Assert.Equal(a.GetLength(0), a.GetLength(1));
        Assert.True(a.GetLength(0) >= 29 + 8);
        for (int i = 0; i < a.GetLength(0); i++) { Assert.False(a[0, i]); Assert.False(a[i, 0]); } // quiet zone
        Assert.Equal(a.Cast<bool>(), b.Cast<bool>());
        Assert.Contains(true, a.Cast<bool>());
        Assert.NotEqual(a.Cast<bool>(), QrCode.Matrix("tg://login?token=XYZ-different-token").Cast<bool>());
    }

    [Fact]
    public async Task Qr_ShowsCode_ThenLogsIn_WithoutPhone()
    {
        using var sb = new Sandbox();
        sb.Env.Tg.QrScanAfterPolls = 2;
        var w = await ToPhoneAsync(sb);
        Assert.True(w.StartQrCommand.CanExecute(null));
        await w.StartQrCommand.ExecuteAsync(null);
        Assert.Equal(WizardStep.Qr, w.Step);
        Assert.StartsWith("tg://login?token=", w.QrUrl);
        Assert.NotNull(w.QrMatrix);
        Assert.False(w.NextCommand.CanExecute(null));

        LoginResult? result = null; w.Completed += r => result = r;
        await w.PollQrAsync();                          // hali skanerlanmagan
        Assert.Equal(WizardStep.Qr, w.Step);
        await w.PollQrAsync();                          // skanerlandi
        Assert.Equal(WizardStep.Done, w.Step);
        await w.NextCommand.ExecuteAsync(null);
        Assert.NotNull(result);
        Assert.Equal(AppController.QrPhoneMarker, result!.Vault.Get("phone"));
    }

    [Fact]
    public async Task Qr_With2Fa_AsksPassword_ThenCompletes()
    {
        using var sb = new Sandbox();
        sb.Env.Tg.QrScanAfterPolls = 0; sb.Env.Tg.Password2Fa = "mening-2fa";
        var w = await ToPhoneAsync(sb);
        await w.StartQrCommand.ExecuteAsync(null);
        Assert.Equal(WizardStep.Password, w.Step);
        w.TwoFaPassword = "xato"; await w.NextCommand.ExecuteAsync(null);
        Assert.Equal(WizardStep.Password, w.Step);
        Assert.NotNull(w.Error);
        w.TwoFaPassword = "mening-2fa"; await w.NextCommand.ExecuteAsync(null);
        Assert.Equal(WizardStep.Done, w.Step);
    }

    [Fact]
    public async Task Qr_Back_ReturnsToPhone_AndClearsCode()
    {
        using var sb = new Sandbox();
        sb.Env.Tg.QrScanAfterPolls = -1;
        var w = await ToPhoneAsync(sb);
        await w.StartQrCommand.ExecuteAsync(null);
        Assert.NotNull(w.QrMatrix);
        w.BackCommand.Execute(null);
        Assert.Equal(WizardStep.Phone, w.Step);
        Assert.Null(w.QrMatrix); Assert.Null(w.QrUrl);
        await w.PollQrAsync(); // Qr bosqichida emas — hech narsa qilmaydi
        Assert.Equal(WizardStep.Phone, w.Step);
    }

    [Fact]
    public async Task Qr_TokenRefresh_UpdatesMatrix()
    {
        using var sb = new Sandbox();
        sb.Env.Tg.QrScanAfterPolls = -1; sb.Env.Tg.QrTokenLifetimePolls = 1;
        var w = await ToPhoneAsync(sb);
        await w.StartQrCommand.ExecuteAsync(null);
        var first = w.QrUrl;
        await w.PollQrAsync();
        Assert.NotEqual(first, w.QrUrl);
    }

    [Fact]
    public async Task Qr_NetworkError_ShownAsError_NotCrash()
    {
        using var sb = new Sandbox();
        sb.Env.Tg.FloodNext = 1; sb.Env.Tg.FloodSeconds = 7;
        var w = await ToPhoneAsync(sb);
        await w.StartQrCommand.ExecuteAsync(null);
        Assert.Contains("7", w.Error);
        Assert.Equal(WizardStep.Qr, w.Step);
        await w.PollQrAsync(); // keyingi urinish muvaffaqiyatli
        Assert.Null(w.Error);
    }

    [Fact]
    public async Task Controller_QrSession_StartsWithoutPhone_AndExpiredSessionAsksLogin()
    {
        using var sb = new Sandbox();
        var v = sb.SeedMachineVault();
        v.Set("phone", AppController.QrPhoneMarker);
        sb.Env.Tg.SessionExists = true;
        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.Equal(AppState.Mounted, c.State);
        await c.StopAsync();

        sb.Env.Tg.SessionExists = false;
        var c2 = sb.Controller();
        await c2.InitializeAsync();
        Assert.Equal(AppState.NeedsLogin, c2.State);
    }
}
