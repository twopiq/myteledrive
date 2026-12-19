using System.ComponentModel;
using System.Windows;
using TgDisk.Presentation;

namespace TgDisk.App;

public partial class WizardWindow : Window
{
    private readonly LoginWizardViewModel _vm;

    public WizardWindow(LoginWizardViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        DataContext = vm;
        Disclaimer.Text = Strings.Disclaimer;
        Pw1.PasswordChanged += (_, _) => vm.VaultPassword = Pw1.Password;
        Pw2.PasswordChanged += (_, _) => vm.VaultPasswordRepeat = Pw2.Password;
        TwoFa.PasswordChanged += (_, _) => vm.TwoFaPassword = TwoFa.Password;
        vm.PropertyChanged += OnVmChanged;
        ShowStep();
    }

    private void OnVmChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LoginWizardViewModel.Step)) ShowStep();
        if (e.PropertyName == nameof(LoginWizardViewModel.PortableVault))
            PortableFields.Visibility = _vm.PortableVault ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowStep()
    {
        var map = new (WizardStep Step, UIElement Panel)[]
        {
            (WizardStep.Welcome, PWelcome), (WizardStep.VaultMode, PVault), (WizardStep.ApiKeys, PKeys),
            (WizardStep.Phone, PPhone), (WizardStep.Code, PCode), (WizardStep.Password, PPassword), (WizardStep.Done, PDone),
        };
        foreach (var (step, panel) in map) panel.Visibility = step == _vm.Step ? Visibility.Visible : Visibility.Collapsed;
        if (_vm.Step != WizardStep.Password) TwoFa.Clear();
        if (_vm.Step == WizardStep.ApiKeys) { Pw1.Clear(); Pw2.Clear(); }
    }
}
