using System.Diagnostics;
using System.Windows;
using TgDisk.Presentation;
using TgDisk.Updates;

namespace TgDisk.App;

/// <summary>
/// Yangilanishni o'rnatish. Ishlayotgan TgDisk.exe o'zini almashtira olmaydi, shuning uchun u o'zining nusxasini vaqtinchalik papkaga
/// qo'yib `--apply-update` rejimida ishga tushiradi va yopiladi; nusxa asosiy jarayon tugashini kutadi, fayllarni almashtiradi
/// (xato bo'lsa orqaga qaytaradi) va yangi TgDisk.exe ni ishga tushiradi.
/// </summary>
internal static class UpdateHelper
{
    /// <summary>Asosiy ilova tomonidan chaqiriladi: yordamchini ishga tushiradi. Muvaffaqiyatli bo'lsa true — ilova darhol yopilishi kerak.</summary>
    public static bool Launch(string extractedDir)
    {
        try
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Ilova yo'li noma'lum.");
            var appDir = Path.GetDirectoryName(exe)!;
            if (!File.Exists(Path.Combine(extractedDir, "TgDisk.exe"))) throw new FileNotFoundException("Yangilanishda TgDisk.exe topilmadi.");
            var tmp = Path.Combine(Path.GetTempPath(), "TgDiskUpdate-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(tmp);
            var helper = Path.Combine(tmp, "TgDisk.exe");
            File.Copy(exe, helper);
            Process.Start(new ProcessStartInfo(helper)
            {
                UseShellExecute = false,
                ArgumentList = { "--apply-update", Environment.ProcessId.ToString(), extractedDir, appDir },
            });
            return true;
        }
        catch (Exception e)
        {
            MessageBox.Show(Strings.UpdateInstallFailed(e.Message), "TgDisk", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
    }

    public static async Task RunAsync(string pidText, string srcDir, string appDir)
    {
        try
        {
            if (int.TryParse(pidText, out var pid))
            {
                try { using var p = Process.GetProcessById(pid); await Task.Run(() => p.WaitForExit(60_000)); }
                catch (ArgumentException) { /* allaqachon tugagan */ }
            }
            // fayl qulflari bo'shashi uchun qisqa kutish
            for (int attempt = 1; ; attempt++)
            {
                try { UpdateApplier.Apply(srcDir, appDir); break; }
                catch (IOException) when (attempt < 10) { await Task.Delay(1000); }
                catch (UnauthorizedAccessException) when (attempt < 10) { await Task.Delay(1000); }
            }
            Process.Start(new ProcessStartInfo(Path.Combine(appDir, "TgDisk.exe")) { UseShellExecute = false, WorkingDirectory = appDir });
        }
        catch (Exception e)
        {
            MessageBox.Show(Strings.UpdateInstallFailed(e.Message), "TgDisk", MessageBoxButton.OK, MessageBoxImage.Error);
            // eski versiyani qayta ishga tushirishga urinamiz (Apply xatoda o'zi orqaga qaytargan)
            try { Process.Start(new ProcessStartInfo(Path.Combine(appDir, "TgDisk.exe")) { UseShellExecute = false, WorkingDirectory = appDir }); } catch (Exception) { }
        }
    }
}
