using TgDisk.Core.Crypto;
using TgDisk.Infrastructure;
using TgDisk.Mount;
using TgDisk.Mount.WinFsp;
using TgDisk.Presentation;
using TgDisk.Telegram;

namespace TgDisk.App;

/// <summary>Haqiqiy vault/Telegram yaratuvchi. Mavjud vault qayta kirishdan oldin vault.bin.bak-<vaqt> ga ko'chiriladi (yo'qolmasligi uchun).</summary>
internal sealed class RealEnvironment(PortablePaths paths, Action<string> log, int parallelTransfers = 8) : IAppEnvironment
{
    private void Backup()
    {
        if (!File.Exists(paths.Vault)) return;
        File.Copy(paths.Vault, paths.Vault + ".bak-" + DateTime.Now.ToString("yyyyMMdd-HHmmss"), overwrite: false); // har safar yangi nom: oldingi zaxira ustiga yozilmaydi
        File.Delete(paths.Vault);
    }

    public ISecretVault CreateMachineVault() { Backup(); var v = new DpapiVault(paths.Vault); v.Create(); return v; }
    public ISecretVault CreatePortableVault(string password) { Backup(); var v = new PasswordVault(paths.Vault, Argon2Params.Default); v.Create(password); return v; }
    public ISecretVault? OpenMachineVault() { var v = new DpapiVault(paths.Vault); return v.TryOpen() ? v : null; }
    public ISecretVault? OpenPortableVault(string password) { var v = new PasswordVault(paths.Vault); return v.TryUnlock(password) ? v : null; }

    public ITelegramGateway CreateGateway(TelegramCredentials creds, Stream session) =>
        new WTelegramGateway(creds, session, new FloodPolicy(log: log), parallelTransfers: parallelTransfers);
}

internal sealed class WinFspHostFactory : IDriveHostFactory
{
    public WinFspInstall? DetectWinFsp() => WinFspLocator.Detect();
    public IVirtualDriveHost CreateHost(Action<string>? log) => new WinFspDriveHost(log);
    public IVirtualDriveHost? CreateCloudHost(Action<string>? log) => new TgDisk.Mount.CloudFiles.CloudFilesDriveHost(log);
    public IVirtualDriveHost? CreateFallbackHost(Action<string>? log) => new TgDisk.Mount.WebDav.WebDavDriveHost(log);
}
