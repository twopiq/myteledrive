using System.Text.RegularExpressions;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using TgDisk.Infrastructure;
using TgDisk.Telegram;

namespace TgDisk.Presentation;

public enum WizardStep { Welcome, VaultMode, ApiKeys, Phone, Code, Password, Done }

/// <summary>
/// Birinchi ishga tushirish: litsenziya/ogohlantirish → vault rejimi → api_id/api_hash → telefon → kod → (2FA) → tayyor.
/// api_hash saqlangandan keyin xotiradan va UI'dan tozalanadi. Dastur Telegram akkaunt parolini so'ramaydi.
/// </summary>
public sealed partial class LoginWizardViewModel : ObservableObject
{
    private static readonly Regex HashRx = new("^[0-9a-fA-F]{32}$", RegexOptions.Compiled);
    private static readonly Regex PhoneRx = new(@"^\+\d{7,15}$", RegexOptions.Compiled);

    private readonly IAppEnvironment _env;
    private ISecretVault? _vault;
    private ITelegramGateway? _gateway;

    public LoginWizardViewModel(IAppEnvironment env)
    {
        _env = env;
        NextCommand = new AsyncRelayCommand(NextAsync, () => !IsBusy && CanAdvance());
        BackCommand = new RelayCommand(Back, () => !IsBusy && CanGoBack());
    }

    public AsyncRelayCommand NextCommand { get; }
    public RelayCommand BackCommand { get; }
    public event Action<LoginResult>? Completed;

    private WizardStep _step;
    public WizardStep Step { get => _step; private set { if (SetProperty(ref _step, value)) Refresh(); } }

    private string? _error;
    public string? Error { get => _error; private set => SetProperty(ref _error, value); }

    private bool _isBusy;
    public bool IsBusy { get => _isBusy; private set { if (SetProperty(ref _isBusy, value)) Refresh(); } }

    private bool _accepted;
    public bool Accepted { get => _accepted; set { if (SetProperty(ref _accepted, value)) Refresh(); } }

    private bool _portable;
    /// <summary>true — parol bilan himoyalangan portable vault; false — shu kompyuterga bog'langan (DPAPI).</summary>
    public bool PortableVault { get => _portable; set { if (SetProperty(ref _portable, value)) Refresh(); } }

    private string _VaultPassword = "";
    public string VaultPassword { get => _VaultPassword; set => SetProperty(ref _VaultPassword, value); }
    private string _VaultPasswordRepeat = "";
    public string VaultPasswordRepeat { get => _VaultPasswordRepeat; set => SetProperty(ref _VaultPasswordRepeat, value); }
    private string _ApiId = "";
    public string ApiId { get => _ApiId; set => SetProperty(ref _ApiId, value); }
    private string _ApiHash = "";
    public string ApiHash { get => _ApiHash; set => SetProperty(ref _ApiHash, value); }
    private string _Phone = "";
    public string Phone { get => _Phone; set => SetProperty(ref _Phone, value); }
    private string _Code = "";
    public string Code { get => _Code; set => SetProperty(ref _Code, value); }
    private string _TwoFaPassword = "";
    public string TwoFaPassword { get => _TwoFaPassword; set => SetProperty(ref _TwoFaPassword, value); }

    private void Refresh() { NextCommand.NotifyCanExecuteChanged(); BackCommand.NotifyCanExecuteChanged(); OnPropertyChanged(nameof(NextText)); }

    public string NextText => Step switch
    {
        WizardStep.Welcome => Strings.Accept, WizardStep.Phone => Strings.SendCode, WizardStep.Code or WizardStep.Password => Strings.Login,
        WizardStep.Done => Strings.Finish, _ => Strings.Next,
    };

    private bool CanAdvance() => Step != WizardStep.Welcome || Accepted;
    private bool CanGoBack() => Step is WizardStep.VaultMode or WizardStep.Code or WizardStep.Password;

    private void Back()
    {
        Error = null;
        Step = Step == WizardStep.VaultMode ? WizardStep.Welcome : WizardStep.Phone;
    }

    private async Task NextAsync()
    {
        Error = null; IsBusy = true;
        try
        {
            switch (Step)
            {
                case WizardStep.Welcome: Step = WizardStep.VaultMode; break;
                case WizardStep.VaultMode: StepVault(); break;
                case WizardStep.ApiKeys: StepApiKeys(); break;
                case WizardStep.Phone: Apply(await _gateway!.BeginLoginAsync(NormalizePhone(Phone), default)); break;
                case WizardStep.Code: Apply(await _gateway!.SubmitLoginAsync(Code.Trim(), default)); break;
                case WizardStep.Password: Apply(await _gateway!.SubmitLoginAsync(TwoFaPassword, default)); break;
                case WizardStep.Done: Completed?.Invoke(new LoginResult(_vault!, _gateway!)); break;
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException) { Error = Describe(e); }
        finally { IsBusy = false; }
    }

    private void StepVault()
    {
        if (PortableVault)
        {
            if (VaultPassword.Length < 8) throw new ValidationException(Strings.PasswordTooShort);
            if (VaultPassword != VaultPasswordRepeat) throw new ValidationException(Strings.PasswordMismatch);
            _vault = _env.CreatePortableVault(VaultPassword);
        }
        else _vault = _env.CreateMachineVault();
        VaultPassword = VaultPasswordRepeat = "";
        Step = WizardStep.ApiKeys;
    }

    private void StepApiKeys()
    {
        if (!int.TryParse(ApiId.Trim(), out int id) || id <= 0) throw new ValidationException(Strings.BadApiId);
        var hash = ApiHash.Trim();
        if (!HashRx.IsMatch(hash)) throw new ValidationException(Strings.BadApiHash);
        _vault!.Set("api_id", id.ToString());
        _vault.Set("api_hash", hash);
        ApiHash = ""; // qayta ko'rsatilmaydi
        _gateway = _env.CreateGateway(new TelegramCredentials(id, hash), new SessionStream(_vault, "session"));
        Step = WizardStep.Phone;
    }

    private void Apply(AuthState state)
    {
        switch (state)
        {
            case AuthState.NeedCode: Code = ""; Step = WizardStep.Code; break;
            case AuthState.NeedPassword: TwoFaPassword = ""; Step = WizardStep.Password; break;
            case AuthState.LoggedIn:
                _vault!.Set("phone", NormalizePhone(Phone));
                TwoFaPassword = ""; Code = "";
                Step = WizardStep.Done; break;
            default: Step = WizardStep.Phone; break;
        }
    }

    internal static string NormalizePhone(string raw)
    {
        var p = new string(raw.Where(c => char.IsDigit(c) || c == '+').ToArray());
        if (!p.StartsWith('+')) p = "+" + p;
        if (!PhoneRx.IsMatch(p)) throw new ValidationException(Strings.BadPhone);
        return p;
    }

    internal static string Describe(Exception e) => e switch
    {
        ValidationException v => v.Message,
        TelegramFloodException f => string.Format(Strings.FloodWait, f.Seconds),
        _ when e.Message.Contains("PHONE_CODE_INVALID") => Strings.BadCode,
        _ when e.Message.Contains("PHONE_CODE_EXPIRED") => Strings.CodeExpired,
        _ when e.Message.Contains("PASSWORD_HASH_INVALID") => Strings.BadPassword,
        _ when e.Message.Contains("PHONE_NUMBER_INVALID") => Strings.BadPhone,
        _ when e.Message.Contains("API_ID_INVALID") => Strings.BadApiId,
        _ => LogRedactor.Redact(e.Message),
    };
}

public sealed class ValidationException(string message) : Exception(message);
