namespace TgDisk.Updates;

/// <summary>
/// Yuklangan va tekshirilgan yangilanishni o'rnatadi: ilova papkasidagi fayllarni zaxira (<c>.old</c>) bilan almashtiradi.
/// Biror fayl almashmasa — hamma narsa avvalgi holatga qaytariladi. Foydalanuvchi ma'lumotlari papkasiga (<c>TgDisk-data</c>) tegmaydi.
/// Platformadan mustaqil (Linux'da testlanadi); ishlayotgan .exe ni almashtirish uchun yordamchi jarayon ilovadan keyin ishga tushadi.
/// </summary>
public static class UpdateApplier
{
    public const string BackupSuffix = ".old";
    public static readonly string[] ProtectedTopLevel = ["TgDisk-data"];

    /// <summary>srcDir ichidagi hamma fayl dstDir ga ko'chiriladi (mavjudlari <c>.old</c> ga olinadi). Qaytadi: almashtirilgan/qo'shilgan fayllar soni.</summary>
    public static int Apply(string srcDir, string dstDir, string? mainExe = "TgDisk.exe")
    {
        if (!Directory.Exists(srcDir)) throw new UpdateException("Yangilanish papkasi topilmadi: " + srcDir);
        if (mainExe is not null && !File.Exists(Path.Combine(srcDir, mainExe))) throw new UpdateException($"Yangilanishda {mainExe} yo'q — o'rnatilmadi.");
        Directory.CreateDirectory(dstDir);

        var done = new List<(string Dest, string? Backup)>();
        try
        {
            foreach (var file in Directory.EnumerateFiles(srcDir, "*", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(srcDir, file);
                var top = rel.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0];
                if (ProtectedTopLevel.Any(p => string.Equals(p, top, StringComparison.OrdinalIgnoreCase))) continue;
                var dest = Path.GetFullPath(Path.Combine(dstDir, rel));
                if (!dest.StartsWith(Path.GetFullPath(dstDir), StringComparison.OrdinalIgnoreCase)) throw new UpdateException("Xavfli yo'l: " + rel);
                Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

                string? backup = null;
                if (File.Exists(dest))
                {
                    backup = dest + BackupSuffix;
                    if (File.Exists(backup)) File.Delete(backup);
                    File.Move(dest, backup); // ishlayotgan .exe ni ham nomini o'zgartirish mumkin (Windows), o'chirish mumkin emas
                }
                done.Add((dest, backup));
                File.Copy(file, dest, overwrite: false);
            }
        }
        catch
        {
            Rollback(done);
            throw;
        }
        return done.Count;
    }

    private static void Rollback(List<(string Dest, string? Backup)> done)
    {
        for (int i = done.Count - 1; i >= 0; i--)
        {
            var (dest, backup) = done[i];
            try
            {
                if (File.Exists(dest)) File.Delete(dest);
                if (backup is not null && File.Exists(backup)) File.Move(backup, dest);
            }
            catch (IOException) { /* urinib ko'ramiz, qolganlarini davom ettiramiz */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    /// <summary>Oldingi yangilanishdan qolgan <c>.old</c> zaxira fayllarini o'chiradi (ilova muvaffaqiyatli ishga tushgach chaqiriladi).</summary>
    public static int CleanupBackups(string appDir)
    {
        int n = 0;
        if (!Directory.Exists(appDir)) return 0;
        foreach (var f in Directory.EnumerateFiles(appDir, "*" + BackupSuffix, SearchOption.TopDirectoryOnly))
        {
            try { File.Delete(f); n++; } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        return n;
    }
}
