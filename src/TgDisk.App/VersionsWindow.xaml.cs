using System.Windows;
using TgDisk.Presentation;

namespace TgDisk.App;

/// <summary>Tanlangan faylning saqlangan oldingi versiyalari; birini tiklash mumkin.</summary>
public partial class VersionsWindow : Window
{
    private readonly VersionsViewModel _vm;

    public VersionsWindow(VersionsViewModel vm) { InitializeComponent(); _vm = vm; Refresh(); }

    private void Refresh() { var rows = _vm.Rows(); List.ItemsSource = rows; NoneText.Text = rows.Count == 0 ? Strings.VersionsNone : ""; }

    private void OnRestore(object s, RoutedEventArgs e)
    {
        if (List.SelectedItem is not VersionRow r) return;
        try { _vm.Restore(r.Version); Refresh(); }
        catch (IOException) { MessageBox.Show(this, Strings.VersionsBusy, Strings.VersionsTitle, MessageBoxButton.OK, MessageBoxImage.Information); }
    }
}
