using System.Windows;
using TgDisk.Infrastructure;
using TgDisk.Presentation;

namespace TgDisk.App;

public partial class App : Application
{
    private SingleInstance? _single;
    private EventWaitHandle? _showSignal;
    private AppController? _controller;
    private TrayIcon? _tray;
    private MainWindow? _main;
    private WizardWindow? _wizard;
    private FileLog? _log;
    private bool _quitting;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        // Yordamchi rejim: `TgDisk.exe --apply-update <pid> <manba-papka> <ilova-papka>` (vaqtinchalik nusxadan ishga tushadi)
        if (e.Args.Length == 4 && e.Args[0] == "--apply-update") { await UpdateHelper.RunAsync(e.Args[1], e.Args[2], e.Args[3]); Shutdown(0); return; }
        try { await StartAsync(); }
        catch (Exception ex)
        {
            MessageBox.Show(Strings.StartupError + LogRedactor.Redact(ex.Message), "TgDisk", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private async Task StartAsync()
    {
        var paths = ResolvePaths();
        if (paths is null) { Shutdown(0); return; }

        try { TgDisk.Updates.UpdateApplier.CleanupBackups(AppContext.BaseDirectory); } catch (Exception) { } // oldingi yangilanishdan qolgan .old fayllar
        _single = new SingleInstance(paths.Root);
        var signalName = $"Global\\TgDisk-show-{_single.Id}";
        if (!_single.IsFirst)
        {
            bool signaled = false;
            try { using var s = EventWaitHandle.OpenExisting(signalName); s.Set(); signaled = true; } catch (Exception) { }
            // boshqa Windows foydalanuvchisining nusxasi signalga ruxsat bermaydi: jim yopilmasin, sababini aytamiz
            if (!signaled) MessageBox.Show(Strings.AlreadyRunning, "TgDisk", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown(0); return;
        }
        _showSignal = new EventWaitHandle(false, EventResetMode.AutoReset, signalName);
        _ = Task.Run(() => { while (_showSignal.WaitOne()) Dispatcher.BeginInvoke(ShowMain); });

        _log = new FileLog(paths.Logs);
        var config = AppConfigStore.LoadOrCreate(paths.Config);
        Strings.Language = config.Language;
        Action<string> log = _log.Write;
        log($"TgDisk ishga tushdi. Ma'lumotlar: {paths.Root}{(paths.UsingFallback ? " (zaxira joy)" : "")}");

        var env = new RealEnvironment(paths, log, config.ParallelTransfers);
        var version = typeof(App).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
            .OfType<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion?.Split('+')[0] ?? "0.0.0";
        var updates = new TgDisk.Updates.GitHubUpdateService(TgDisk.Updates.GitHubUpdateService.CreateClient(), config.UpdateRepo);
        _controller = new AppController(paths, config, env, new WinFspHostFactory(), log, updates, version);
        _tray = new TrayIcon(() => _controller.State, () => _controller.ActiveUploads,
            () => _controller.UploadProgress is { } p ? UploadProgressText.Short(p) : null);
        _tray.ActionInvoked += OnTray;
        SessionEnding += OnSessionEnding;
        _main = new MainWindow(_controller, StartWizard, Quit);
        _controller.LanguageChanged += _ => Dispatcher.BeginInvoke(OnLanguageChanged);
        _controller.StateChanged += st => Dispatcher.BeginInvoke(() => OnState(st, env));

        var ui = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        bool wasBusy = false;
        ui.Tick += (_, _) =>
        {
            bool busy = _controller.PendingUploads > 0 || _controller.UploadProgress is not null || TgDisk.Telegram.FloodWatch.Current is not null
                || TgDisk.Telegram.TransferLimits.EffectiveNow() != (0, 0);   // cheklov qatori jadval bo'yicha paydo bo'lib/yo'qolib turadi
            // yuklash tugagan zahoti ham bir marta yangilaymiz, aks holda oyna "99%, 1 soniya qoldi" holatida qotib qoladi
            if (busy || wasBusy) { _tray?.Refresh(); if (_main is { IsVisible: true }) _main.Update(); }
            wasBusy = busy;
        };
        ui.Start();
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromHours(24) };
        timer.Tick += async (_, _) => await _controller.CheckForUpdateAsync();
        timer.Start();
        _ = _controller.CheckForUpdateAsync(); // fon: xato bo'lsa jim

        await _controller.InitializeAsync();
        OnState(_controller.State, env); // boshlang'ich holat allaqachon o'zgargan bo'lishi mumkin
    }

    private void OnLanguageChanged()
    {
        var wasVisible = _main?.IsVisible ?? false;
        _main?.CloseForReal();
        _main = new MainWindow(_controller!, StartWizard, Quit);
        if (wasVisible) ShowMain(); else _main.Update();
        if (_wizard is not null) { _wizard.Close(); _wizard = null; StartWizard(); } // wizard matnlari ham yangilansin
        _tray?.Refresh();
    }

    private PortablePaths? ResolvePaths()
    {
        var exeDir = AppContext.BaseDirectory;
        try { return PortablePaths.Resolve(exeDir); }
        catch (UnauthorizedAccessException)
        {
            var r = MessageBox.Show(
                Strings.FolderNotWritable,
                "TgDisk", MessageBoxButton.YesNo, MessageBoxImage.Warning);
            return r == MessageBoxResult.Yes ? PortablePaths.Resolve(exeDir, allowFallback: true) : null;
        }
    }

    private AppState _lastShown = (AppState)(-1);

    private void OnState(AppState st, IAppEnvironment env)
    {
        _tray?.Refresh();
        if (st == _lastShown) return;
        _lastShown = st;
        switch (st)
        {
            case AppState.NeedsLogin: StartWizard(); break;
            case AppState.NeedsUnlock: AskUnlock(); break;
            case AppState.NeedsWinFsp or AppState.Error: ShowMain(); break;
            case AppState.Mounted:
                _wizard?.Close(); _wizard = null;
                _main?.Hide();
                _tray?.Balloon("TgDisk", $"Disk {_controller!.Config.DriveLetter} ulandi");
                break;
        }
    }

    private void StartWizard()
    {
        if (_wizard is not null) { _wizard.Activate(); return; }
        var vm = new LoginWizardViewModel(new RealEnvironment(_controller!.PathsForUi, _log!.Write, _controller.Config.ParallelTransfers));
        vm.Completed += async result => { _wizard?.Close(); _wizard = null; await _controller.CompleteLoginAsync(result); };
        _wizard = new WizardWindow(vm);
        _wizard.Closed += (_, _) => { if (!_quitting && _controller!.State == AppState.NeedsLogin) { /* qolsin: tray'dan "Kirish" */ } _wizard = null; };
        _wizard.Show();
    }

    private void AskUnlock()
    {
        var w = new UnlockWindow(pw => _controller!.TryUnlockAsync(pw));
        if (w.ShowDialog() != true) Quit();
    }

    private void OnTray(TrayAction a)
    {
        switch (a)
        {
            case TrayAction.OpenWindow: ShowMain(); break;
            case TrayAction.OpenDrive: _main?.OpenDrive(); break;
            case TrayAction.SyncNow: _ = _controller!.SyncNowAsync(); break;
            case TrayAction.UploadQueue: _main?.OpenUploadQueue(); break;
            case TrayAction.Quit: Quit(); break;
        }
    }

    private void ShowMain() { if (_main is null) return; _main.Update(); _main.Show(); _main.WindowState = WindowState.Normal; _main.Activate(); }

    /// <summary>
    /// Windows o'chirilayotganda/hisobdan chiqilayotganda: yuklanmagan fayllar va indeks sinxronlanadi, kesh tozalanadi, keyin dastur yopiladi.
    /// Windows'ga "yopilish bloklanmoqda" sababi aytiladi (shunda u bir necha soniya kutadi).
    /// </summary>
    private void OnSessionEnding(object sender, SessionEndingCancelEventArgs e)
    {
        if (_quitting || _controller is null) return;
        _quitting = true;
        IntPtr hwnd = IntPtr.Zero;
        try
        {
            hwnd = new System.Windows.Interop.WindowInteropHelper(_main ?? new Window { ShowInTaskbar = false, Width = 0, Height = 0 }).EnsureHandle();
            ShutdownBlockReasonCreate(hwnd, "TgDisk: fayllar sinxronlanmoqda va kesh tozalanmoqda…");
        }
        catch { /* ixtiyoriy */ }
        try
        {
            _log?.Write("Windows yopilmoqda: yakuniy sinxronlash va kesh tozalash.");
            var stop = Task.Run(() => _controller.StopAsync());
            if (!stop.Wait(TimeSpan.FromSeconds(25))) _log?.Write("Windows yopilishi: 25 soniyada tugamadi.");
        }
        catch (Exception ex) { _log?.Write("Windows yopilishida xato: " + ex.Message); }
        finally
        {
            try { if (hwnd != IntPtr.Zero) ShutdownBlockReasonDestroy(hwnd); } catch { }
            _tray?.Dispose();
        }
    }

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool ShutdownBlockReasonCreate(IntPtr hwnd, string reason);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShutdownBlockReasonDestroy(IntPtr hwnd);

    private async void Quit()
    {
        if (_quitting) return;
        _quitting = true;
        try
        {
            if (_controller is not null)
            {
                var stop = _controller.StopAsync();
                if (await Task.WhenAny(stop, Task.Delay(TimeSpan.FromSeconds(30))) != stop) _log?.Write("Chiqish 30 soniyada tugamadi — majburiy yopilmoqda.");
            }
        }
        finally
        {
            _tray?.Dispose(); _showSignal?.Dispose(); _single?.Dispose();
            Shutdown(0);
            // Qotib qolgan oqimlar jarayonni ushlab qolmasligi uchun: oddiy chiqish 3 soniyada bo'lmasa, majburan.
            new Thread(() => { Thread.Sleep(3000); Environment.Exit(0); }) { IsBackground = true }.Start();
        }
    }
}
