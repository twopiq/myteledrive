using System.Windows;
using TgDisk.Presentation;

namespace TgDisk.App;

public partial class UnlockWindow : Window
{
    private readonly Func<string, Task<bool>> _tryUnlock;
    public UnlockWindow(Func<string, Task<bool>> tryUnlock) { InitializeComponent(); _tryUnlock = tryUnlock; Loaded += (_, _) => Pw.Focus(); }

    private async void OnOk(object sender, RoutedEventArgs e)
    {
        Ok.IsEnabled = false; Err.Text = "";
        try
        {
            if (await _tryUnlock(Pw.Password)) { DialogResult = true; return; }
            Err.Text = Strings.WrongPassword; Pw.Clear(); Pw.Focus();
        }
        finally { Ok.IsEnabled = true; }
    }

    private void OnQuit(object sender, RoutedEventArgs e) => DialogResult = false;
}
