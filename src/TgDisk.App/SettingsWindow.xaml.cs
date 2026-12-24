using System.Windows;
using TgDisk.Presentation;

namespace TgDisk.App;

/// <summary>Sozlamalar: tezlik cheklovi va jadval, saqlash (savat, versiyalar), bo'lak hajmi, kesh, sinxronlash. Noto'g'ri qiymatlar Normalize bilan chegaraga keltiriladi.</summary>
public partial class SettingsWindow : Window
{
    private readonly AppController _c;

    public SettingsWindow(AppController c)
    {
        InitializeComponent();
        _c = c;
        var cfg = c.Config;
        UpBox.Text = cfg.UploadLimitKiBps.ToString(); DownBox.Text = cfg.DownloadLimitKiBps.ToString();
        FromBox.Text = cfg.LimitFromHour.ToString(); ToBox.Text = cfg.LimitToHour.ToString();
        TrashBox.Text = cfg.TrashRetentionDays.ToString(); VerBox.Text = cfg.KeepVersions.ToString();
        ChunkBox.Text = cfg.ChunkSizeMiB.ToString(); ParBox.Text = cfg.ParallelTransfers.ToString();
        CacheBox.Text = cfg.CacheMaxGiB.ToString(); RetBox.Text = cfg.RetainedCacheMaxGiB.ToString();
        SyncBox.Text = cfg.SyncIntervalSeconds.ToString(); DailyBox.Text = cfg.DailySyncTime;
        ChkCat.IsChecked = cfg.ImportByCategory; ChkPre.IsChecked = cfg.ThumbnailPrefetch; ChkChan.IsChecked = cfg.SyncChannelFolders; ChkShareLan.IsChecked = cfg.ShareLan;
    }

    private static int Num(System.Windows.Controls.TextBox b, int fallback) => int.TryParse(b.Text.Trim(), out var v) ? v : fallback;

    private void OnSave(object s, RoutedEventArgs e)
    {
        var cur = _c.Config;
        var next = cur with
        {
            UploadLimitKiBps = Num(UpBox, cur.UploadLimitKiBps), DownloadLimitKiBps = Num(DownBox, cur.DownloadLimitKiBps),
            LimitFromHour = Num(FromBox, cur.LimitFromHour), LimitToHour = Num(ToBox, cur.LimitToHour),
            TrashRetentionDays = Num(TrashBox, cur.TrashRetentionDays), KeepVersions = Num(VerBox, cur.KeepVersions),
            ChunkSizeMiB = Num(ChunkBox, cur.ChunkSizeMiB), ParallelTransfers = Num(ParBox, cur.ParallelTransfers),
            CacheMaxGiB = Num(CacheBox, cur.CacheMaxGiB), RetainedCacheMaxGiB = Num(RetBox, cur.RetainedCacheMaxGiB),
            SyncIntervalSeconds = Num(SyncBox, cur.SyncIntervalSeconds), DailySyncTime = DailyBox.Text,
            ImportByCategory = ChkCat.IsChecked == true, ThumbnailPrefetch = ChkPre.IsChecked == true, SyncChannelFolders = ChkChan.IsChecked == true, ShareLan = ChkShareLan.IsChecked == true,
        };
        bool restart = _c.ApplySettings(next);
        (Owner as MainWindow)?.Update();   // cheklov qatori darhol ko'rinsin/yo'qolsin
        if (restart) MessageBox.Show(this, Strings.SetRestartNote, Strings.SetTitle, MessageBoxButton.OK, MessageBoxImage.Information);
        Close();
    }

    private void OnCancel(object s, RoutedEventArgs e) => Close();
}
