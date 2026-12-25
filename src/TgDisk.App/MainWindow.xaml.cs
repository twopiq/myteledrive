using System.Diagnostics;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using TgDisk.Mount;
using TgDisk.Presentation;

namespace TgDisk.App;

public partial class MainWindow : Window
{
    private readonly AppController _c;
    private readonly Action _login, _quit;

    public MainWindow(AppController controller, Action login, Action quit)
    {
        InitializeComponent();
        _c = controller; _login = login; _quit = quit;
        controller.StateChanged += _ => Dispatcher.BeginInvoke(Update);
        controller.PropertyChanged += (_, _) => Dispatcher.BeginInvoke(Update);
        // Oyna yopilganda disk uzilmaydi — tray'ga yashiriladi
        Closing += (_, e) => { if (_reallyClose) return; e.Cancel = true; Hide(); };
        foreach (var (code, name) in Languages) LangBox.Items.Add(new System.Windows.Controls.ComboBoxItem { Content = name, Tag = code });
        LangBox.SelectedIndex = Math.Max(0, Array.FindIndex(Languages, l => l.Code == Strings.Language));
        Update();
    }

    public void Update()
    {
        var s = _c.State;
        StateText.Text = TrayMenuModel.Tooltip(s, 0).Replace("TgDisk — ", "");
        Dot.Fill = new SolidColorBrush(s switch
        {
            AppState.Mounted => Color.FromRgb(0x2E, 0xA0, 0x43),
            AppState.Error or AppState.NeedsWinFsp => Color.FromRgb(0xD2, 0x3A, 0x2F),
            AppState.Connecting or AppState.Starting or AppState.Stopping => Color.FromRgb(0xE0, 0x9B, 0x1A),
            _ => Colors.Gray,
        });
        var pending = _c.ActiveUploads;
        Info.Text = (s == AppState.Mounted ? $"Disk: {_c.DrivePath}" + (pending > 0 ? $"   •   {Strings.Uploading(pending)}" : "")
                    + (_c.UploadProgress is { } up0 ? "\n" + UploadProgressText.Full(up0) : "")
                    + (TgDisk.Telegram.TransferLimits.EffectiveNow() is (var lu, var ld) && (lu > 0 || ld > 0) ? "\n" + Strings.LimitActive(lu / 1024, ld / 1024) : "")
                    + (TgDisk.Telegram.FloodWatch.Current is { } fw ? "\n" + Strings.FloodWaiting(fw.Op, fw.SecondsLeft) : "") : "")
                    + (_c.Message is { } m ? (s == AppState.Mounted ? "\n" : "") + m : "");
        Notice.Visibility = s == AppState.Mounted ? Visibility.Visible : Visibility.Collapsed;
        bool winfsp = s == AppState.NeedsWinFsp;
        BtnWinFspPage.Visibility = BtnWinFspMsi.Visibility = winfsp ? Visibility.Visible : Visibility.Collapsed;
        BtnRetry.Visibility = s is AppState.NeedsWinFsp or AppState.Error ? Visibility.Visible : Visibility.Collapsed;
        BtnLogin.Visibility = s == AppState.NeedsLogin ? Visibility.Visible : Visibility.Collapsed;
        BtnDrive.IsEnabled = BtnSync.IsEnabled = BtnEnc.IsEnabled = s == AppState.Mounted;
        if (s == AppState.Error && _c.KeyRequired) BtnEnc.IsEnabled = true; // kalitni tiklash uchun
        BtnDrive.IsEnabled &= _c.HasDrive;
        BtnFm.Visibility = BtnQueue.Visibility = BtnVerify.Visibility = BtnTrash.Visibility = BtnBackup.Visibility = BtnSettings.Visibility = s == AppState.Mounted ? Visibility.Visible : Visibility.Collapsed;
        BtnManagerOnly.Visibility = s == AppState.NeedsWinFsp ? Visibility.Visible : Visibility.Collapsed;
        if (_c.AvailableUpdate is { } up)
        {
            BtnUpdate.Visibility = Visibility.Visible; BtnUpdate.Content = Strings.UpdateButton(up.Version.ToString());
            Info.Text += (Info.Text.Length > 0 ? "\n" : "") + (_c.UpdateStatus ?? Strings.UpdateAvailable(up.Version.ToString()));
        }
        else BtnUpdate.Visibility = Visibility.Collapsed;
    }

    private void OnWinFspPage(object s, RoutedEventArgs e) =>
        Process.Start(new ProcessStartInfo("https://winfsp.dev/rel/") { UseShellExecute = true });

    private async void OnWinFspMsi(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "WinFsp MSI|*.msi", Title = Strings.PickMsiTitle };
        if (dlg.ShowDialog(this) != true) return;
        string sha;
        await using (var fs = System.IO.File.OpenRead(dlg.FileName)) sha = Convert.ToHexString(await SHA256.HashDataAsync(fs));
        var ok = MessageBox.Show(this,
            Strings.WinFspInstallConfirm(dlg.FileName, sha),
            Strings.WinFspInstallTitle, MessageBoxButton.OKCancel, MessageBoxImage.Warning);
        if (ok != MessageBoxResult.OK) return;
        if (await WinFspLocator.InstallElevatedAsync(dlg.FileName, default)) await _c.RetryAsync();
        else MessageBox.Show(this, Strings.InstallFailed, "WinFsp", MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private async void OnRetry(object s, RoutedEventArgs e) => await _c.RetryAsync();
    private void OnLogin(object s, RoutedEventArgs e) => _login();
    private async void OnVerify(object s, RoutedEventArgs e)
    {
        BtnVerify.IsEnabled = false;
        try
        {
            var r = await _c.VerifyIntegrityAsync();
            string text = r is null ? Strings.VerifyFailed
                : r.IsHealthy ? Strings.VerifyOk(r.FilesChecked, r.ChunksChecked)
                : Strings.VerifyProblems(r.Problems.Count, string.Join("\n", r.Problems.Take(15).Select(p => $"{p.Path} — {p.Detail}")) + (r.Problems.Count > 15 ? "\n…" : ""));
            MessageBox.Show(this, text, "TgDisk", MessageBoxButton.OK, r is { IsHealthy: true } ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally { BtnVerify.IsEnabled = true; }
    }
    private async void OnSync(object s, RoutedEventArgs e) => await _c.SyncNowAsync();
    public void OpenDrive() => Process.Start(new ProcessStartInfo("explorer.exe", _c.DrivePath) { UseShellExecute = true });
    private void OnOpenDrive(object s, RoutedEventArgs e) => OpenDrive();
    private void OnQuit(object s, RoutedEventArgs e) => _quit();

    private async void OnUpdate(object s, RoutedEventArgs e)
    {
        if (_c.AvailableUpdate is not { } up) return;
        if (MessageBox.Show(this, Strings.UpdateConfirm(up.Version.ToString(), up.PageUrl), "TgDisk", MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        BtnUpdate.IsEnabled = false;
        try
        {
            if (await _c.DownloadUpdateAsync() is { } dir)
            {
                if (MessageBox.Show(this, Strings.UpdateInstallNow(up.Version.ToString()), "TgDisk", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes
                    && UpdateHelper.Launch(dir)) { _quit(); return; } // dastur yopiladi, yordamchi almashtirib qayta ishga tushiradi
                Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
            }
        }
        finally { BtnUpdate.IsEnabled = true; Update(); }
    }

    private static readonly (string Code, string Name)[] Languages = [("uz", "O'zbekcha"), ("en", "English"), ("ru", "Русский")];
    private bool _reallyClose;

    private void OnLanguage(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (LangBox.SelectedItem is System.Windows.Controls.ComboBoxItem { Tag: string code } && code != Strings.Language) _c.SetLanguage(code);
    }

    /// <summary>Til almashganda oyna qayta yaratiladi: eskisi (va unga tegishli fayl menejeri) haqiqatan yopiladi.</summary>
    public void CloseForReal() { _reallyClose = true; _fm?.Close(); _queue?.Close(); Close(); }

    private FileManagerWindow? _fm;

    public void OpenFileManager()
    {
        if (_c.Engine is not { } engine) return;
        if (_fm is { IsLoaded: true }) { _fm.Activate(); return; }
        _fm = new FileManagerWindow(new FileManagerViewModel(engine)) { Share = _c.Share };
        _fm.Closed += (_, _) => _fm = null;
        _fm.Show();
    }

    private UploadQueueWindow? _queue;

    public void OpenUploadQueue()
    {
        if (_c.Engine is not { } engine) return;
        if (_queue is { IsLoaded: true }) { _queue.Activate(); return; }
        _queue = new UploadQueueWindow(new UploadQueueViewModel(engine));
        _queue.Closed += (_, _) => _queue = null;
        _queue.Show();
    }

    private void OnQueue(object sender, RoutedEventArgs e) => OpenUploadQueue();
    private void OnEncryption(object sender, RoutedEventArgs e) => new EncryptionWindow(_c) { Owner = this }.ShowDialog();
    private void OnSettings(object sender, RoutedEventArgs e) => new SettingsWindow(_c) { Owner = this }.ShowDialog();
    private void OnBackup(object sender, RoutedEventArgs e) => new BackupWindow(_c) { Owner = this }.Show();
    private void OnTrash(object sender, RoutedEventArgs e)
    {
        if (_c.Engine is not { } engine) return;
        new TrashWindow(new TrashViewModel(engine)) { Owner = this }.Show();
    }
    private void OnFileManager(object sender, RoutedEventArgs e) => OpenFileManager();
    private async void OnManagerOnly(object sender, RoutedEventArgs e) { await _c.StartManagerOnlyAsync(); }

}
