using System.Windows;
using System.Windows.Threading;
using TgDisk.Presentation;

namespace TgDisk.App;

/// <summary>Yuklash navbati: to'xtatish/davom ettirish, olib tashlash, tartibni o'zgartirish.</summary>
public partial class UploadQueueWindow : Window
{
    private readonly UploadQueueViewModel _vm;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };

    public UploadQueueWindow(UploadQueueViewModel vm)
    {
        InitializeComponent();
        _vm = vm;
        _timer.Tick += (_, _) => Refresh();
        _timer.Start();
        Closed += (_, _) => _timer.Stop();
        Refresh();
    }

    private List<Guid> Selected => List.SelectedItems.Cast<UploadRow>().Select(r => r.Id).ToList();

    /// <summary>Jadvalni yangilaydi; tanlov saqlanadi.</summary>
    private void Refresh()
    {
        var sel = Selected;
        var rows = _vm.Rows();
        List.ItemsSource = rows;
        foreach (var r in rows) if (sel.Contains(r.Id)) List.SelectedItems.Add(r);
        BtnPauseAll.Content = _vm.QueuePaused ? Strings.UqResumeAll : Strings.UqPauseAll;
        SummaryText.Text = _vm.Summary();
    }

    private void OnPauseAll(object s, RoutedEventArgs e) { if (_vm.QueuePaused) _vm.ResumeAll(); else _vm.PauseAll(); Refresh(); }
    private void OnPause(object s, RoutedEventArgs e) { _vm.Pause(Selected); Refresh(); }
    private void OnResume(object s, RoutedEventArgs e) { _vm.Resume(Selected); Refresh(); }

    private void OnRemove(object s, RoutedEventArgs e)
    {
        var ids = Selected;
        if (ids.Count == 0) return;
        if (MessageBox.Show(this, Strings.UqConfirmRemove(ids.Count), Strings.UqTitle, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
        _vm.Remove(ids); Refresh();
    }

    private void OnTop(object s, RoutedEventArgs e) { _vm.MoveToFront(Selected); Refresh(); }
    private void OnUp(object s, RoutedEventArgs e) { _vm.Move(Selected, -1); Refresh(); }
    private void OnDown(object s, RoutedEventArgs e) { _vm.Move(Selected, +1); Refresh(); }
}
