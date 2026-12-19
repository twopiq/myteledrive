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
        Status.Text = on ? "Shifrlash yoqilgan ✔" : "Shifrlash o'chiq";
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
        if (Pw1.Password.Length < 8) { Say("Parol kamida 8 belgi bo'lsin.", true); return; }
        if (Pw1.Password != Pw2.Password) { Say("Parollar mos kelmadi.", true); return; }
        try
        {
            ShowKey(_c.EnableEncryption(Pw1.Password));
            Pw1.Clear(); Pw2.Clear(); Refresh();
            Say("Yoqildi. Tiklash kalitini hoziroq yozib oling!");
        }
        catch (Exception ex) { Say(ex.Message, true); }
    }

    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        BtnRestore.IsEnabled = false;
        try
        {
            if (await _c.RestoreKeyFromChannelAsync(PwRestore.Password)) { PwRestore.Clear(); Refresh(); Say("Kalit tiklandi. Sinxronlash bosilsa, fayllar ko'rinadi."); }
            else Say("Parol noto'g'ri yoki kanalda kalit topilmadi.", true);
        }
        catch (Exception ex) { Say(ex.Message, true); }
        finally { BtnRestore.IsEnabled = true; }
    }

    private void OnToggleNew(object sender, RoutedEventArgs e) => _c.SetEncryptNewFiles(ChkNew.IsChecked == true);

    private void OnChangePassword(object sender, RoutedEventArgs e)
    {
        if (PwNew.Password.Length < 8) { Say("Yangi parol kamida 8 belgi bo'lsin.", true); return; }
        if (_c.ChangeEncryptionPassword(PwOld.Password, PwNew.Password)) { Say("Parol o'zgartirildi."); PwOld.Clear(); PwNew.Clear(); }
        else Say("Joriy parol noto'g'ri.", true);
    }

    private void OnShowKey(object sender, RoutedEventArgs e)
    {
        var key = _c.ShowRecoveryKey(PwOld.Password);
        if (key is null) Say("Joriy parol noto'g'ri.", true); else { ShowKey(key); Say(""); }
    }
}
