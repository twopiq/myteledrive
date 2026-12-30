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
        List.SelectionChanged += (_, e) =>
        {
            if (_refreshing) return;
            foreach (var r in e.RemovedItems.OfType<UploadRow>()) _sel.Remove(r.Id);
            foreach (var r in e.AddedItems.OfType<UploadRow>()) _sel.Add(r.Id);
        };
        Refresh();
    }

    // Tanlov ID'lari alohida saqlanadi: 1 soniyalik yangilanish ro'yxatni qayta qurganda tanlov (va bosilgan tugma amali) yo'qolmasin
    private readonly HashSet<Guid> _sel = [];
    private bool _refreshing;
    private List<Guid> Selected => [.. _sel];

    /// <summary>Jadvalni yangilaydi; tanlov saqlanadi.</summary>
    private void Refresh()
    {
        var rows = _vm.Rows();
        _refreshing = true;
        try
        {
            List.ItemsSource = rows;
            foreach (var r in rows) if (_sel.Contains(r.Id)) List.SelectedItems.Add(r);
        }
        finally { _refreshing = false; }
        _sel.IntersectWith(rows.Select(r => r.Id));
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
        _timer.Stop(); // dialog ochiq paytida ro'yxat qayta qurilmasin
        try
        {
            if (MessageBox.Show(this, Strings.UqConfirmRemove(ids.Count), Strings.UqTitle, MessageBoxButton.OKCancel, MessageBoxImage.Question) != MessageBoxResult.OK) return;
            _vm.Remove(ids); _sel.Clear();
        }
        finally { _timer.Start(); Refresh(); }
    }

    private void OnTop(object s, RoutedEventArgs e) { _vm.MoveToFront(Selected); Refresh(); }
    private void OnUp(object s, RoutedEventArgs e) { _vm.Move(Selected, -1); Refresh(); }
    private void OnDown(object s, RoutedEventArgs e) { _vm.Move(Selected, +1); Refresh(); }
}
