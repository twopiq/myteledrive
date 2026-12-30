using System.Drawing;
using System.Windows.Forms;
using TgDisk.Presentation;

namespace TgDisk.App;

/// <summary>Tray belgisi (NotifyIcon). Menyu mazmuni <see cref="TrayMenuModel"/> dan olinadi.</summary>
internal sealed class TrayIcon : IDisposable
{
    private readonly NotifyIcon _icon;
    private readonly Func<AppState> _state;
    private readonly Func<int> _pending;
    private readonly Func<string?> _progress;
    private Icon? _current;

    public event Action<TrayAction>? ActionInvoked;

    public TrayIcon(Func<AppState> state, Func<int> pending, Func<string?>? progress = null)
    {
        _state = state; _pending = pending; _progress = progress ?? (() => null);
        _icon = new NotifyIcon { Visible = true, ContextMenuStrip = new ContextMenuStrip() };
        _icon.DoubleClick += (_, _) => ActionInvoked?.Invoke(TrayAction.OpenWindow);
        _icon.ContextMenuStrip.Opening += (_, _) => RebuildMenu();
        Refresh();
    }

    public void Refresh()
    {
        var st = _state();
        _icon.Text = TrayMenuModel.Tooltip(st, _pending(), _progress());
        var icon = Render(st);
        _icon.Icon = icon;
        _current?.Dispose(); _current = icon;
    }

    public void Balloon(string title, string text) => _icon.ShowBalloonTip(3000, title, text, ToolTipIcon.Info);

    private void RebuildMenu()
    {
        var menu = _icon.ContextMenuStrip!;
        menu.Items.Clear();
        foreach (var item in TrayMenuModel.Build(_state(), _pending()))
        {
            var a = item.Action;
            var mi = new ToolStripMenuItem(item.Text) { Enabled = item.Enabled };
            mi.Click += (_, _) => ActionInvoked?.Invoke(a);
            menu.Items.Add(mi);
            if (a == TrayAction.UploadQueue) menu.Items.Add(new ToolStripSeparator());
        }
    }

    private static Icon Render(AppState state)
    {
        var color = state switch
        {
            AppState.Mounted => Color.FromArgb(0x2E, 0xA0, 0x43),
            AppState.Error or AppState.NeedsWinFsp => Color.FromArgb(0xD2, 0x3A, 0x2F),
            AppState.Connecting or AppState.Starting or AppState.Stopping => Color.FromArgb(0xE0, 0x9B, 0x1A),
            _ => Color.FromArgb(0x7A, 0x7A, 0x7A),
        };
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using var br = new SolidBrush(color);
            g.FillEllipse(br, 1, 1, 30, 30);
            using var font = new Font("Segoe UI", 15, FontStyle.Bold, GraphicsUnit.Pixel);
            var size = g.MeasureString("T", font);
            g.DrawString("T", font, Brushes.White, (32 - size.Width) / 2, (32 - size.Height) / 2);
        }
        var h = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(h).Clone(); }
        finally { NativeMethods.DestroyIcon(h); }
    }

    public void Dispose() { _icon.Visible = false; _icon.Dispose(); _current?.Dispose(); }

    private static class NativeMethods
    {
        [System.Runtime.InteropServices.DllImport("user32.dll", SetLastError = true)]
        public static extern bool DestroyIcon(IntPtr handle);
    }
}
