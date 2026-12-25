using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using TgDisk.Presentation;

namespace TgDisk.App;

public partial class FileManagerWindow : Window
{
    private readonly FileManagerViewModel _vm;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };

    public FileManagerWindow(FileManagerViewModel vm)
    {
        InitializeComponent();
        _vm = vm; DataContext = vm;
        _timer.Tick += (_, _) => UpdatePending();
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
        Drop += async (_, e) =>
        {
            if (e.Data.GetData(DataFormats.FileDrop) is string[] paths) await _vm.UploadAsync(paths);
        };
        UpdatePending();
    }

    private void UpdatePending() => PendingText.Text = _vm.PendingUploads > 0 ? Strings.FmPending(_vm.PendingUploads) : "";

    private IEnumerable<FileItem> Selected => List.SelectedItems.Cast<FileItem>().ToList();

    private void OnUp(object s, RoutedEventArgs e) => _vm.Up();
    private void OnRefresh(object s, RoutedEventArgs e) => _vm.Refresh();

    private void OnDoubleClick(object s, MouseButtonEventArgs e)
    {
        if (List.SelectedItem is FileItem i) _vm.Open(i);
    }

    private void OnNewFolder(object s, RoutedEventArgs e)
    {
        if (Ask(Strings.FmNewFolder, "") is { } name) _vm.NewFolder(name);
    }

    /// <summary>Ulashish xizmati (disk ulangach MainWindow beradi).</summary>
    public ShareService? Share { get; set; }

    private void OnShare(object s, RoutedEventArgs e)
    {
        if (Share is null || List.SelectedItem is not FileItem i) return;
        new ShareWindow(Share, i) { Owner = this }.ShowDialog();
    }

    private void OnVersions(object s, RoutedEventArgs e)
    {
        if (List.SelectedItem is not FileItem { IsFolder: false } i) return;
        new VersionsWindow(_vm.VersionsFor(i)) { Owner = this }.ShowDialog();
    }

    private void OnRename(object s, RoutedEventArgs e)
    {
        if (List.SelectedItem is FileItem i && Ask(Strings.FmRename, i.Name) is { } name) _vm.Rename(i, name);
    }

    private async void OnUploadFiles(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Multiselect = true };
        if (dlg.ShowDialog(this) == true) await _vm.UploadAsync(dlg.FileNames);
    }

    private async void OnUploadFolder(object s, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = Strings.FmUploadFolder };
        if (dlg.ShowDialog(this) == true) await _vm.UploadAsync([dlg.FolderName]);
    }

    private async void OnDownload(object s, RoutedEventArgs e)
    {
        var sel = Selected.ToList();
        if (sel.Count == 0) return;
        var dlg = new OpenFolderDialog { Title = Strings.FmPickFolder };
        if (dlg.ShowDialog(this) == true) await _vm.DownloadAsync(sel, dlg.FolderName);
    }

    private void OnDelete(object s, RoutedEventArgs e)
    {
        var sel = Selected.ToList();
        if (sel.Count == 0) return;
        if (MessageBox.Show(this, Strings.FmConfirmDelete(sel.Count), Strings.FmDelete, MessageBoxButton.OKCancel, MessageBoxImage.Warning) == MessageBoxResult.OK)
            _vm.Delete(sel);
    }

    /// <summary>Kichik kiritish oynasi (kod bilan yaratiladi). Bekor qilinsa null.</summary>
    private string? Ask(string title, string initial)
    {
        var box = new TextBox { Text = initial, Margin = new Thickness(0, 6, 0, 10), Padding = new Thickness(4) };
        var ok = new Button { Content = Strings.FmOk, IsDefault = true, Width = 80, Padding = new Thickness(4), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = Strings.FmCancel, IsCancel = true, Width = 90, Padding = new Thickness(4) };
        var w = new Window
        {
            Title = title, Width = 340, SizeToContent = SizeToContent.Height, Owner = this, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(14),
                Children =
                {
                    new TextBlock { Text = Strings.FmNamePrompt }, box,
                    new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { ok, cancel } },
                },
            },
        };
        ok.Click += (_, _) => w.DialogResult = true;
        w.Loaded += (_, _) => { box.Focus(); box.SelectAll(); };
        return w.ShowDialog() == true ? box.Text.Trim() : null;
    }
}
