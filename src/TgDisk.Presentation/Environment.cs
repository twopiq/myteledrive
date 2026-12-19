using TgDisk.Infrastructure;
using TgDisk.Mount;
using TgDisk.Telegram;

namespace TgDisk.Presentation;

/// <summary>Tashqi bog'liqliklar (vault, Telegram, disk hosti) — testlarda almashtiriladi.</summary>
public interface IAppEnvironment
{
    ISecretVault CreateMachineVault();                 // yaratadi va ochadi
    ISecretVault CreatePortableVault(string password); // yaratadi va ochadi
    ISecretVault? OpenMachineVault();                  // null: ochib bo'lmadi (boshqa kompyuter)
    ISecretVault? OpenPortableVault(string password);  // null: parol noto'g'ri
    ITelegramGateway CreateGateway(TelegramCredentials creds, Stream session);
}

public interface IDriveHostFactory
{
    WinFspInstall? DetectWinFsp();
    IVirtualDriveHost CreateHost(Action<string>? log);
    /// <summary>WinFsp'siz zaxira host (WebDAV). null — zaxira rejim yo'q.</summary>
    IVirtualDriveHost? CreateFallbackHost(Action<string>? log) => null;
    /// <summary>Windows Cloud Files API hosti (MountMode "cloud"). null — qo'llab-quvvatlanmaydi.</summary>
    IVirtualDriveHost? CreateCloudHost(Action<string>? log) => null;
}

public sealed record LoginResult(ISecretVault Vault, ITelegramGateway Gateway);
