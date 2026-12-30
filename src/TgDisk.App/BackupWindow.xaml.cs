using System.Windows;
using System.Windows.Threading;
using TgDisk.Engine;
using TgDisk.Presentation;

namespace TgDisk.App;

public sealed record BackupRow(Guid Id, string Source, string Target, bool Mirror)
{
    public string MirrorText => Mirror ? "✔" : "—";
}

/// <summary>Papkani zaxiralash: vazifalar ro'yxati, qo'shish/olib tashlash, o'chirishni aks ettirish, hozir ishga tushirish.</summary>
public partial class BackupWindow : Window
{
    private readonly AppController _c;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public BackupWindow(AppController c)
    {
        InitializeComponent();
        _c = c;
        _timer.Tick += (_, _) => StatusText.Text = _c.BackupStatus ?? "";
        _timer.Start(); Closed += (_, _) => _timer.Stop();
        Refresh();
    }

    private bool _syncing;   // dasturiy o'zgarish (tanlov almashganda) sozlamani o'zgartirmasligi uchun
    private Guid? SelectedId => (List.SelectedItem as BackupRow)?.Id;

    private void Refresh(Guid? select = null)
    {
        var rows = _c.Config.BackupJobs.Select(j => new BackupRow(j.Id, j.Source, j.Target, j.MirrorDeletes)).ToList();
        List.ItemsSource = rows;
        if (select is { } id) List.SelectedItem = rows.FirstOrDefault(r => r.Id == id);
        StatusText.Text = rows.Count == 0 ? Strings.BackupNone : _c.BackupStatus ?? "";
    }

    private void OnSelection(object s, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        _syncing = true;
        try
        {
            ChkMirror.IsEnabled = List.SelectedItem is not null;
            ChkMirror.IsChecked = (List.SelectedItem as BackupRow)?.Mirror ?? false;
        }
        finally { _syncing = false; }
    }

    private void OnAdd(object s, RoutedEventArgs e)
    {
        var dlg = new Microsoft.Win32.OpenFolderDialog();
        if (dlg.ShowDialog(this) != true) return;
        var jobs = _c.Config.BackupJobs.ToList();
        var job = new BackupJob(Guid.NewGuid(), dlg.FolderName, ""  /* nom bo'sh: normallashtirish papka nomidan oladi */);
        jobs.Add(job);
        _c.SetBackupJobs(jobs);
        Refresh(_c.Config.BackupJobs.LastOrDefault()?.Id);
        _ = _c.RunBackupsAsync(_c.Config.BackupJobs.LastOrDefault()?.Id);
    }

    private void OnRemove(object s, RoutedEventArgs e)
    {
        if (SelectedId is not { } id) return;
        if (MessageBox.Show(this, Strings.BackupConfirmRemove, Strings.BackupTitle, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _c.SetBackupJobs(_c.Config.BackupJobs.Where(j => j.Id != id));
        Refresh();
    }

    private void OnMirror(object s, RoutedEventArgs e)
    {
        // Click emas, Checked/Unchecked: klaviatura va avtomatlashtirish (UIA Toggle) ham saqlanadi
        if (_syncing || SelectedId is not { } id) return;
        bool on = ChkMirror.IsChecked == true;
        if ((List.SelectedItem as BackupRow)?.Mirror == on) return;
        _c.SetBackupJobs(_c.Config.BackupJobs.Select(j => j.Id == id ? j with { MirrorDeletes = on } : j));
        Refresh(id);
    }

    private void OnRun(object s, RoutedEventArgs e) => _ = _c.RunBackupsAsync(SelectedId);
}
