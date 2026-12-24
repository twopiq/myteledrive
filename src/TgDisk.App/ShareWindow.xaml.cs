using System.Windows;
using TgDisk.Presentation;

namespace TgDisk.App;

public sealed record ShareRow(string Token, string Name, string Url, string Until, string Used);

/// <summary>Tanlangan fayl uchun ulashish havolasi: muddat va yuklashlar sonini tanlab yaratish, nusxalash, bekor qilish.</summary>
public partial class ShareWindow : Window
{
    private readonly System.Windows.Threading.DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly ShareService _s; private readonly FileItem _file;

    public ShareWindow(ShareService s, FileItem file)
    {
        InitializeComponent();
        _s = s; _file = file; FileText.Text = file.Name; HoursBox.Text = "24"; MaxBox.Text = "0";
        Refresh();
        _timer.Tick += (_, _) => { var sel = (List.SelectedItem as ShareRow)?.Token; var keep = StatusText.Text; Refresh(); StatusText.Text = keep; if (sel is not null) List.SelectedItem = (List.ItemsSource as IEnumerable<ShareRow>)?.FirstOrDefault(x => x.Token == sel); };
        _timer.Start(); Closed += (_, _) => _timer.Stop();
        if (!_s.ServerOn) StatusText.Text = Strings.ShareServerOff;
        else if (!_s.Lan) StatusText.Text = Strings.ShareLocalOnly;
    }

    private void Refresh()
    {
        List.ItemsSource = _s.Links.Select(l => new ShareRow(l.Token, l.FileName, _s.UrlOf(l), l.ExpiresAt.ToLocalTime().ToString("g"),
            l.MaxDownloads > 0 ? $"{l.Downloads}/{l.MaxDownloads}" : l.Downloads.ToString())).ToList();
        if (List.Items.Count == 0) StatusText.Text = Strings.ShareNone;
    }

    private static int Num(string t, int d) => int.TryParse(t.Trim(), out var v) ? v : d;

    private void OnCreate(object s, RoutedEventArgs e)
    {
        if (_file.IsFolder) { StatusText.Text = Strings.ShareNotFile; return; }
        var (r, link) = _s.Create(_file.Id, Num(HoursBox.Text, 24), Num(MaxBox.Text, 0));
        StatusText.Text = r switch
        {
            ShareResult.Encrypted => Strings.ShareEncrypted, ShareResult.NotUploaded => Strings.ShareNotUploaded,
            ShareResult.ServerOff => Strings.ShareServerOff, ShareResult.NotFile => Strings.ShareNotFile, _ => "",
        };
        Refresh();
        if (link is not null) { List.SelectedItem = (List.ItemsSource as IEnumerable<ShareRow>)?.FirstOrDefault(x => x.Token == link.Token); Copy(); }
    }

    private void Copy()
    {
        if (List.SelectedItem is not ShareRow row) return;
        try { Clipboard.SetText(row.Url); StatusText.Text = Strings.ShareCopied; } catch (System.Runtime.InteropServices.ExternalException) { }
    }

    private void OnCopy(object s, RoutedEventArgs e) => Copy();

    private void OnRevoke(object s, RoutedEventArgs e)
    {
        if (List.SelectedItem is not ShareRow row) return;
        _s.Revoke(row.Token); Refresh();
    }
}
