using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Win32;

namespace TgDisk.Mount;

public sealed record WinFspInstall(string InstallDir, string DllPath, Version? Version)
{
    public bool IsSupported => Version is null || Version.Major >= 2;
}

/// <summary>WinFsp o'rnatilganini aniqlaydi (registrni faqat O'QIYDI) va o'rnatish yordamchilari.</summary>
public static class WinFspLocator
{
    public const string RegistryKey = @"SOFTWARE\WOW6432Node\WinFsp";
    public const string DllName = "winfsp-x64.dll";

    public static WinFspInstall? Detect() =>
        Detect(ReadInstallDirFromRegistry, File.Exists, ReadDllVersion);

    public static WinFspInstall? Detect(Func<string?> installDir, Func<string, bool> fileExists, Func<string, Version?> versionOf)
    {
        var dir = installDir();
        if (string.IsNullOrWhiteSpace(dir)) return null;
        var dll = Path.Combine(dir, "bin", DllName);
        return fileExists(dll) ? new WinFspInstall(dir, dll, versionOf(dll)) : null;
    }

    private static string? ReadInstallDirFromRegistry()
    {
        if (!OperatingSystem.IsWindows()) return null;
        using var key = Registry.LocalMachine.OpenSubKey(RegistryKey);
        return key?.GetValue("InstallDir") as string;
    }

    private static Version? ReadDllVersion(string dll)
    {
        try
        {
            var v = FileVersionInfo.GetVersionInfo(dll);
            return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart);
        }
        catch (Exception) { return null; }
    }

    /// <summary>MSI'ni o'rnatishdan oldin SHA-256 bilan tekshiradi (rasmiy yuklab olingan fayl o'zgartirilmaganini bilish uchun).</summary>
    public static bool VerifyMsi(string msiPath, string expectedSha256Hex)
    {
        using var fs = File.OpenRead(msiPath);
        var actual = Convert.ToHexString(SHA256.HashData(fs));
        return string.Equals(actual, expectedSha256Hex.Replace(" ", ""), StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Bir martalik UAC bilan o'rnatish uchun msiexec argumentlari (/qb: minimal UI).</summary>
    public static string BuildMsiexecArguments(string msiPath) => $"/i \"{msiPath}\" /qb";

    /// <summary>"runas" bilan msiexec ishga tushiradi (UAC so'raydi). Foydalanuvchi roziligidan keyingina chaqirilishi kerak.</summary>
    public static async Task<bool> InstallElevatedAsync(string msiPath, CancellationToken ct)
    {
        var psi = new ProcessStartInfo("msiexec.exe", BuildMsiexecArguments(msiPath)) { UseShellExecute = true, Verb = "runas" };
        try
        {
            using var p = Process.Start(psi);
            if (p is null) return false;
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            return p.ExitCode is 0 or 3010; // 3010 = qayta ishga tushirish talab qilinadi
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // UAC rad etildi
    }
}
