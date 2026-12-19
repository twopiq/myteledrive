using TgDisk.Core.Crypto;
using TgDisk.Infrastructure;
using TgDisk.Mount;
using TgDisk.Presentation;
using TgDisk.Telegram;

namespace TgDisk.Presentation.Tests;

public sealed class FakeEnv(string vaultPath) : IAppEnvironment
{
    public FakeTelegramGateway Tg { get; } = new();
    private static readonly Argon2Params Fast = new(1024, 1, 1);
    public bool MachineOpenable = true;

    // "DPAPI": oddiy XOR — boshqa kalit bilan ochilmasa MachineOpenable=false
    private static byte[] Xor(byte[] d) => d.Select(b => (byte)(b ^ 0x5A)).ToArray();

    public ISecretVault CreateMachineVault() { var v = new DpapiVault(vaultPath, Xor, Xor); v.Create(); return v; }
    public ISecretVault CreatePortableVault(string password) { var v = new PasswordVault(vaultPath, Fast); v.Create(password); return v; }
    public ISecretVault? OpenMachineVault()
    {
        if (!MachineOpenable) return null;
        var v = new DpapiVault(vaultPath, Xor, Xor); return v.TryOpen() ? v : null;
    }
    public ISecretVault? OpenPortableVault(string password)
    {
        var v = new PasswordVault(vaultPath); return v.TryUnlock(password) ? v : null;
    }
    public ITelegramGateway CreateGateway(TelegramCredentials creds, Stream session) => Tg;
}

public sealed class FakeHost : IVirtualDriveHost
{
    public MountCapabilities Capabilities { get; } = new(long.MaxValue, true, "Fake");
    public bool IsMounted { get; private set; }
    public string? AccessInfo { get; set; }
    public DriveFileSystem? Fs; public MountOptions? Options; public bool FailMount;
    public Task MountAsync(DriveFileSystem fs, MountOptions options, CancellationToken ct)
    {
        if (FailMount) throw new InvalidOperationException("mount xatosi api_hash=0123456789abcdef0123456789abcdef");
        Fs = fs; Options = options; IsMounted = true; return Task.CompletedTask;
    }
    public async Task UnmountAsync(CancellationToken ct) { if (Fs is not null) await Fs.FlushAllAsync(); IsMounted = false; }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

public sealed class FakeHosts : IDriveHostFactory
{
    public WinFspInstall? Install = new(@"C:\WinFsp", @"C:\WinFsp\bin\winfsp-x64.dll", new Version(2, 0));
    public FakeHost Host = new();
    public WinFspInstall? DetectWinFsp() => Install;
    public IVirtualDriveHost CreateHost(Action<string>? log) => Host;
    public FakeHost? Fallback;
    public FakeHost? Cloud;
    public IVirtualDriveHost? CreateCloudHost(Action<string>? log) => Cloud;
    public IVirtualDriveHost? CreateFallbackHost(Action<string>? log) => Fallback;
}

public sealed class Sandbox : IDisposable
{
    public string Dir = Path.Combine(Path.GetTempPath(), "app-" + Guid.NewGuid().ToString("N"));
    public PortablePaths Paths;
    public FakeEnv Env;
    public FakeHosts Hosts = new();
    public AppConfig Config = new AppConfig().Normalize();
    public List<string> Log = [];

    public Sandbox()
    {
        Directory.CreateDirectory(Dir);
        Paths = PortablePaths.Resolve(Dir);
        Env = new FakeEnv(Paths.Vault);
    }

    public AppController Controller() => new(Paths, Config, Env, Hosts, Log.Add);

    /// <summary>Vault'ni wizard natijasidek to'ldiradi.</summary>
    public ISecretVault SeedMachineVault(bool withKeys = true)
    {
        var v = Env.CreateMachineVault();
        if (withKeys) { v.Set("api_id", "12345"); v.Set("api_hash", "0123456789abcdef0123456789abcdef"); v.Set("phone", "+998901234567"); }
        return v;
    }

    public void Dispose() { try { Directory.Delete(Dir, true); } catch { } }
}
