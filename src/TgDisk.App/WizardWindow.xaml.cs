using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
        BtnQr.Content = Strings.QrLogin; QrTitle.Text = Strings.QrTitle; QrHint.Text = Strings.QrHint;
        Pw1.PasswordChanged += (_, _) => vm.VaultPassword = Pw1.Password;
        Pw2.PasswordChanged += (_, _) => vm.VaultPasswordRepeat = Pw2.Password;
        TwoFa.PasswordChanged += (_, _) => vm.TwoFaPassword = TwoFa.Password;
        vm.PropertyChanged += OnVmChanged;
        ShowStep();
    }

    private void OnVmChanged(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LoginWizardViewModel.Step)) ShowStep();
        if (e.PropertyName == nameof(LoginWizardViewModel.QrMatrix)) DrawQr();
        if (e.PropertyName == nameof(LoginWizardViewModel.PortableVault))
            PortableFields.Visibility = _vm.PortableVault ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ShowStep()
    {
        var map = new (WizardStep Step, UIElement Panel)[]
        {
            (WizardStep.Welcome, PWelcome), (WizardStep.VaultMode, PVault), (WizardStep.ApiKeys, PKeys),
            (WizardStep.Phone, PPhone), (WizardStep.Code, PCode), (WizardStep.Password, PPassword), (WizardStep.Done, PDone), (WizardStep.Qr, PQr),
        };
        foreach (var (step, panel) in map) panel.Visibility = step == _vm.Step ? Visibility.Visible : Visibility.Collapsed;
        if (_vm.Step != WizardStep.Password) TwoFa.Clear();
        if (_vm.Step == WizardStep.ApiKeys) { Pw1.Clear(); Pw2.Clear(); }
        _qrCts?.Cancel(); _qrCts = null;
        if (_vm.Step == WizardStep.Qr) { _qrCts = new CancellationTokenSource(); _ = _vm.RunQrPollingAsync(_qrCts.Token); }
    }

    private CancellationTokenSource? _qrCts;

    protected override void OnClosed(EventArgs e) { _qrCts?.Cancel(); base.OnClosed(e); }

    /// <summary>QR matritsasini 1 modul = 1 piksel bitmapga chizadi (NearestNeighbor bilan kattalashtiriladi).</summary>
    private void DrawQr()
    {
        Dispatcher.Invoke(() =>
        {
            var m = _vm.QrMatrix;
            if (m is null) { QrImage.Source = null; return; }
            int n = m.GetLength(0);
            var pixels = new byte[n * n];
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) pixels[y * n + x] = m[y, x] ? (byte)0 : (byte)255;
            var bmp = BitmapSource.Create(n, n, 96, 96, PixelFormats.Gray8, null, pixels, n);
            bmp.Freeze();
            QrImage.Source = bmp;
        });
    }
}
