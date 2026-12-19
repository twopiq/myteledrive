using TgDisk.Infrastructure;
using TgDisk.Presentation;
using TgDisk.Telegram;

namespace TgDisk.Presentation.Tests;

public class WizardTests
{
    private static string Expected(string key) => (string)typeof(Strings).GetProperty(key)!.GetValue(null)!;

    private static async Task Next(LoginWizardViewModel w) { await w.NextCommand.ExecuteAsync(null); }

    private static async Task<LoginWizardViewModel> ToApiKeys(Sandbox sb, bool portable = false)
    {
        var w = new LoginWizardViewModel(sb.Env) { Accepted = true, PortableVault = portable };
        await Next(w);                                  // Welcome → VaultMode
        if (portable) { w.VaultPassword = w.VaultPasswordRepeat = "juda-sirli-parol"; }
        await Next(w);                                  // → ApiKeys
        Assert.Equal(WizardStep.ApiKeys, w.Step);
        return w;
    }

    private static async Task ToPhone(LoginWizardViewModel w)
    {
        w.ApiId = "12345"; w.ApiHash = "0123456789ABCDEF0123456789abcdef";
        await Next(w);
        Assert.Equal(WizardStep.Phone, w.Step);
    }

    [Fact]
    public async Task FullFlow_MachineVault_CodeOnly()
    {
        using var sb = new Sandbox();
        var w = await ToApiKeys(sb);
        await ToPhone(w);
        Assert.Equal("", w.ApiHash);                    // api_hash qayta ko'rsatilmaydi

        w.Phone = "+998 90 123-45-67"; await Next(w);
        Assert.Equal(WizardStep.Code, w.Step);
        LoginResult? result = null; w.Completed += r => result = r;
        w.Code = "12345"; await Next(w);
        Assert.Equal(WizardStep.Done, w.Step);
        await Next(w);

        Assert.NotNull(result);
        Assert.Equal("12345", result!.Vault.Get("api_id"));
        Assert.Equal("+998901234567", result.Vault.Get("phone"));
        Assert.Equal(VaultMode.MachineBound, VaultDetector.Detect(sb.Paths.Vault));
    }

    [Fact]
    public async Task FullFlow_PortableVault_With2Fa()
    {
        using var sb = new Sandbox();
        sb.Env.Tg.Password2Fa = "mening-2fa";
        var w = await ToApiKeys(sb, portable: true);
        await ToPhone(w);
        w.Phone = "+998901234567"; await Next(w);
        w.Code = "12345"; await Next(w);
        Assert.Equal(WizardStep.Password, w.Step);

        w.TwoFaPassword = "xato"; await Next(w);
        Assert.Equal(WizardStep.Password, w.Step);
        Assert.Equal(Strings.BadPassword, w.Error);

        w.TwoFaPassword = "mening-2fa"; await Next(w);
        Assert.Equal(WizardStep.Done, w.Step);
        Assert.Equal(VaultMode.Portable, VaultDetector.Detect(sb.Paths.Vault));
        Assert.Equal("", w.VaultPassword);
    }

    [Fact]
    public async Task Next_IsDisabledUntilDisclaimerAccepted()
    {
        using var sb = new Sandbox();
        var w = new LoginWizardViewModel(sb.Env);
        Assert.False(w.NextCommand.CanExecute(null));
        w.Accepted = true;
        Assert.True(w.NextCommand.CanExecute(null));
        await Next(w);
        Assert.Equal(WizardStep.VaultMode, w.Step);
    }

    [Theory]
    [InlineData("short", "short", "PasswordTooShort")]
    [InlineData("kamida-8-belgi", "boshqa-parol-1", "PasswordMismatch")]
    public async Task PortableVault_PasswordValidation(string p1, string p2, string key)
    {
        using var sb = new Sandbox();
        var w = new LoginWizardViewModel(sb.Env) { Accepted = true, PortableVault = true };
        await Next(w);
        w.VaultPassword = p1; w.VaultPasswordRepeat = p2;
        await Next(w);
        Assert.Equal(WizardStep.VaultMode, w.Step);
        Assert.Equal(Expected(key), w.Error);
        Assert.False(File.Exists(sb.Paths.Vault));       // vault yaratilmadi
    }

    [Theory]
    [InlineData("0", "0123456789abcdef0123456789abcdef", "BadApiId")]
    [InlineData("abc", "0123456789abcdef0123456789abcdef", "BadApiId")]
    [InlineData("123", "tooshort", "BadApiHash")]
    [InlineData("123", "zzzzzzzzzzzzzzzzzzzzzzzzzzzzzzzz", "BadApiHash")]
    public async Task ApiKeyValidation(string id, string hash, string key)
    {
        using var sb = new Sandbox();
        var w = await ToApiKeys(sb);
        w.ApiId = id; w.ApiHash = hash; await Next(w);
        Assert.Equal(WizardStep.ApiKeys, w.Step);
        Assert.Equal(Expected(key), w.Error);
    }

    [Theory]
    [InlineData("12")] [InlineData("+abc")] [InlineData("")]
    public async Task BadPhone_StaysOnPhone(string phone)
    {
        using var sb = new Sandbox();
        var w = await ToApiKeys(sb); await ToPhone(w);
        w.Phone = phone; await Next(w);
        Assert.Equal(WizardStep.Phone, w.Step);
        Assert.Equal(Strings.BadPhone, w.Error);
    }

    [Fact]
    public async Task WrongCode_ShowsError_AndCanRetry()
    {
        using var sb = new Sandbox();
        var w = await ToApiKeys(sb); await ToPhone(w);
        w.Phone = "+998901234567"; await Next(w);
        w.Code = "00000"; await Next(w);
        Assert.Equal(WizardStep.Code, w.Step);
        Assert.Equal(Strings.BadCode, w.Error);
        w.Code = "12345"; await Next(w);
        Assert.Equal(WizardStep.Done, w.Step);
        Assert.Null(w.Error);
    }

    [Fact]
    public async Task Back_FromCode_ReturnsToPhone_AndExistingSession_SkipsCode()
    {
        using var sb = new Sandbox();
        var w = await ToApiKeys(sb); await ToPhone(w);
        w.Phone = "+998901234567"; await Next(w);
        w.BackCommand.Execute(null);
        Assert.Equal(WizardStep.Phone, w.Step);
        sb.Env.Tg.SessionExists = true;
        await Next(w);
        Assert.Equal(WizardStep.Done, w.Step);
    }

    [Fact]
    public void ErrorDescriptions_AreFriendlyAndRedacted()
    {
        Assert.Contains("42", LoginWizardViewModel.Describe(new TelegramFloodException(42)));
        var d = LoginWizardViewModel.Describe(new Exception("boom api_hash=0123456789abcdef0123456789abcdef"));
        Assert.DoesNotContain("0123456789abcdef", d);
    }
}
