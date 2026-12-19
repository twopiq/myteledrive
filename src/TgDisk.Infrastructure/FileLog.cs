using System.Text;

namespace TgDisk.Infrastructure;

/// <summary>logs\registro.log: sirlar maskalanadi (<see cref="LogRedactor"/>), aylanma fayllar (standart 10 MB × 5).</summary>
public sealed class FileLog(string dir, long maxBytes = 10L * 1024 * 1024, int keep = 5)
{
    private readonly object _gate = new();
    private string Current => Path.Combine(dir, "registro.log");
    private string Rotated(int i) => Path.Combine(dir, $"registro.{i}.log");

    public void Write(string message)
    {
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {LogRedactor.Redact(message)}{Environment.NewLine}";
        lock (_gate)
        {
            try
            {
                Directory.CreateDirectory(dir);
                if (File.Exists(Current) && new FileInfo(Current).Length + line.Length > maxBytes) Rotate();
                File.AppendAllText(Current, line, Encoding.UTF8);
            }
            catch (IOException) { /* jurnal xatosi dasturni to'xtatmasin */ }
        }
    }

    private void Rotate()
    {
        File.Delete(Rotated(keep - 1));
        for (int i = keep - 2; i >= 1; i--) if (File.Exists(Rotated(i))) File.Move(Rotated(i), Rotated(i + 1));
        File.Move(Current, Rotated(1));
    }
}
