using System.Windows;
using TgDisk.Presentation;

namespace TgDisk.App;

/// <summary>Savat: o'chirilgan fayllarni tiklash yoki butunlay o'chirish.</summary>
public partial class TrashWindow : Window
{
    private readonly TrashViewModel _vm;

    public TrashWindow(TrashViewModel vm) { InitializeComponent(); _vm = vm; Refresh(); }

    private List<Guid> Selected => List.SelectedItems.Cast<TrashRow>().Select(r => r.Id).ToList();

    private void Refresh() { List.ItemsSource = _vm.Rows(); SummaryText.Text = _vm.Summary(); }

    private void OnRestore(object s, RoutedEventArgs e) { _vm.Restore(Selected); Refresh(); }

    private async void OnDeleteForever(object s, RoutedEventArgs e)
    {
        var ids = Selected;
        if (ids.Count == 0) return;
        if (MessageBox.Show(this, Strings.TrashConfirmForever(ids.Count), Strings.TrashTitle, MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        await _vm.DeleteForeverAsync(ids); Refresh();
    }

    private async void OnEmptyAll(object s, RoutedEventArgs e)
    {
        int n = _vm.Rows().Count;
        if (n == 0) return;
        if (MessageBox.Show(this, Strings.TrashConfirmForever(n), Strings.TrashTitle, MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return;
        await _vm.EmptyAsync(); Refresh();
    }
}
