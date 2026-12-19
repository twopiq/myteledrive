using System.Windows;
using System.Windows.Media;
using TgDisk.Presentation;

namespace TgDisk.App;

public partial class EncryptionWindow : Window
{
    private readonly AppController _c;

    public EncryptionWindow(AppController controller)
    {
        InitializeComponent();
        _c = controller; Refresh();
    }

    private void Refresh()
    {
        bool on = _c.EncryptionEnabled;
        Status.Text = on ? Strings.EncOn : Strings.EncOff;
        EnablePanel.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        ManagePanel.Visibility = on ? Visibility.Visible : Visibility.Collapsed;
        if (on) ChkNew.IsChecked = _c.EncryptNewFiles;
    }

    private void Say(string text, bool error = false)
    {
        Msg.Text = text;
        Msg.Foreground = new SolidColorBrush(error ? Color.FromRgb(0xC0, 0x39, 0x2B) : Color.FromRgb(0x2E, 0x7D, 0x32));
    }

    private void ShowKey(string key)
    {
        KeyBox.Text = key; KeyTitle.Visibility = KeyBox.Visibility = Visibility.Visible;
    }

    private void OnEnable(object sender, RoutedEventArgs e)
    {
        if (Pw1.Password.Length < 8) { Say(Strings.EncPasswordShort, true); return; }
        if (Pw1.Password != Pw2.Password) { Say(Strings.PasswordMismatch, true); return; }
        try
        {
            ShowKey(_c.EnableEncryption(Pw1.Password));
            Pw1.Clear(); Pw2.Clear(); Refresh();
            Say(Strings.EncEnabledNote);
        }
        catch (Exception ex) { Say(ex.Message, true); }
    }

    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        BtnRestore.IsEnabled = false;
        try
        {
            if (await _c.RestoreKeyFromChannelAsync(PwRestore.Password)) { PwRestore.Clear(); Refresh(); Say(Strings.EncKeyRestored); }
            else Say(Strings.EncRestoreFailed, true);
        }
        catch (Exception ex) { Say(ex.Message, true); }
        finally { BtnRestore.IsEnabled = true; }
    }

    private void OnToggleNew(object sender, RoutedEventArgs e) => _c.SetEncryptNewFiles(ChkNew.IsChecked == true);

    private async void OnChangePassword(object sender, RoutedEventArgs e)
    {
        if (PwNew.Password.Length < 8) { Say(Strings.EncPasswordShort, true); return; }
        string oldPw = PwOld.Password, newPw = PwNew.Password;
        IsEnabled = false;
        try
        {
            if (await Task.Run(() => _c.ChangeEncryptionPassword(oldPw, newPw))) { Say(Strings.EncChanged); PwOld.Clear(); PwNew.Clear(); }
            else Say(Strings.EncWrongCurrent, true);
        }
        catch (Exception ex) { Say(ex.Message, true); }
        finally { IsEnabled = true; }
    }

    private async void OnShowKey(object sender, RoutedEventArgs e)
    {
        string pw = PwOld.Password;
        IsEnabled = false;
        try
        {
            var key = await Task.Run(() => _c.ShowRecoveryKey(pw)); // Argon2id og'ir — UI qotmasligi uchun fon oqimida
            if (key is null) Say(Strings.EncWrongCurrent, true); else { ShowKey(key); Say(""); }
        }
        catch (Exception ex) { Say(ex.Message, true); }
        finally { IsEnabled = true; }
    }
}
