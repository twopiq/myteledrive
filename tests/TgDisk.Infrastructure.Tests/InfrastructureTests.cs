using TgDisk.Core.Crypto;
using TgDisk.Infrastructure;

namespace TgDisk.Infrastructure.Tests;

public class LogRedactorTests
{
    [Theory]
    [InlineData("login +998901234567 ok", "+998*******67")]
    [InlineData("api_hash=0123456789abcdef0123456789abcdef", "api_hash=***")]
    [InlineData("hash 0123456789abcdef0123456789abcdef end", "hash *** end")]
    [InlineData("2fa: hunter2 kiritildi", "2fa: ***")]
    [InlineData("code=12345", "code=***")]
    [InlineData("password = \"my secret\"", "password = ***")]
    public void Masks_Secrets(string input, string expectedFragment) =>
        Assert.Contains(expectedFragment, LogRedactor.Redact(input));

    [Fact]
    public void LeavesOrdinaryTextAlone() =>
        Assert.Equal("Yuklash tugadi: 5 GB", LogRedactor.Redact("Yuklash tugadi: 5 GB"));

    [Fact]
    public void NoSecretSurvives()
    {
        var o = LogRedactor.Redact("+998901234567 api_hash=0123456789abcdef0123456789abcdef password=Qwerty1");
        Assert.DoesNotContain("0123456789abcdef", o);
        Assert.DoesNotContain("Qwerty1", o);
        Assert.DoesNotContain("9012345", o);
    }
}

public class PortablePathsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "tgp-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void CreatesDataFolderBesideExe()
    {
        var p = PortablePaths.Resolve(_dir);
        Assert.False(p.UsingFallback);
        Assert.Equal(Path.Combine(_dir, "TgDisk-data"), p.Root);
        Assert.True(Directory.Exists(p.Logs) && Directory.Exists(p.Staging) && Directory.Exists(p.BlockCache));
    }

    [Fact]
    public void Unwritable_WithoutConsent_Throws()
    {
        var file = Path.Combine(_dir, "f"); Directory.CreateDirectory(_dir); File.WriteAllText(file, "x");
        Assert.Throws<UnauthorizedAccessException>(() => PortablePaths.Resolve(file)); // "papka" aslida fayl
    }

    [Fact]
    public void Unwritable_WithConsent_UsesFallback()
    {
        var file = Path.Combine(_dir, "f"); Directory.CreateDirectory(_dir); File.WriteAllText(file, "x");
        var p = PortablePaths.Resolve(file, true, Path.Combine(_dir, "fb"));
        Assert.True(p.UsingFallback);
    }
}

public class SingleInstanceTests
{
    [Fact]
    public void SecondInstanceForSameDir_IsNotFirst()
    {
        var d = Path.Combine(Path.GetTempPath(), "si-" + Guid.NewGuid().ToString("N"));
        using var a = new SingleInstance(d);
        Assert.True(a.IsFirst);
        // Mutex bir xil oqimda qayta kirish mumkin; boshqa oqimdan tekshiramiz
        bool second = true;
        var t = new Thread(() => { using var b = new SingleInstance(d); second = b.IsFirst; });
        t.Start(); t.Join();
        Assert.False(second);
    }
}

public class PasswordVaultTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "v-" + Guid.NewGuid().ToString("N"));
    private string VaultPath => Path.Combine(_dir, "vault.bin");
    private static readonly Argon2Params Fast = new(1024, 1, 1);
    public PasswordVaultTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void SecretsPersist_AndWrongPasswordIsRejected()
    {
        var v = new PasswordVault(VaultPath, Fast);
        v.Create("parol123");
        v.Set("api_hash", "deadbeef");
        v.Lock();

        var v2 = new PasswordVault(VaultPath);
        Assert.False(v2.TryUnlock("xato"));
        Assert.True(v2.TryUnlock("parol123"));
        Assert.Equal("deadbeef", v2.Get("api_hash"));
    }

    [Fact]
    public void SecretsAreNotStoredInPlaintext()
    {
        var v = new PasswordVault(VaultPath, Fast);
        v.Create("p"); v.Set("api_hash", "SUPER-SECRET-VALUE");
        Assert.DoesNotContain("SUPER-SECRET-VALUE", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(VaultPath)));
    }

    [Fact]
    public void TamperedFile_FailsToUnlock()
    {
        var v = new PasswordVault(VaultPath, Fast);
        v.Create("p"); v.Set("k", "v");
        var raw = File.ReadAllBytes(VaultPath); raw[^1] ^= 1; File.WriteAllBytes(VaultPath, raw);
        Assert.False(new PasswordVault(VaultPath).TryUnlock("p"));
    }

    [Fact]
    public void LockedVault_RefusesWrites()
    {
        var v = new PasswordVault(VaultPath, Fast);
        v.Create("p"); v.Lock();
        Assert.Throws<InvalidOperationException>(() => v.Set("a", "b"));
    }
}

public class DpapiVaultAndSessionTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "dv-" + Guid.NewGuid().ToString("N"));
    private string P => Path.Combine(_dir, "vault.bin");
    private static byte[] Xor(byte[] d) => d.Select(b => (byte)(b ^ 0x33)).ToArray();
    public DpapiVaultAndSessionTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void RoundTrip_NoPlaintext_AndDetectMode()
    {
        var v = new DpapiVault(P, Xor, Xor); v.Create(); v.Set("api_hash", "TOP-SECRET-HASH");
        Assert.DoesNotContain("TOP-SECRET-HASH", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(P)));
        Assert.Equal(VaultMode.MachineBound, VaultDetector.Detect(P));
        var v2 = new DpapiVault(P, Xor, Xor);
        Assert.True(v2.TryOpen());
        Assert.Equal("TOP-SECRET-HASH", v2.Get("api_hash"));
    }

    [Fact]
    public void LegacyUserBoundVault_IsOpened_AndMigratedToMachineScope()
    {
        var v = new DpapiVault(P, Xor, Xor); v.Create(); v.Set("k", "v");
        var raw = File.ReadAllBytes(P);
        System.Text.Encoding.ASCII.GetBytes("TGD1").CopyTo(raw, 0); // eski format (CurrentUser) deb belgilaymiz
        File.WriteAllBytes(P, raw);
        Assert.Equal(VaultMode.MachineBound, VaultDetector.Detect(P));
        var v2 = new DpapiVault(P, Xor, Xor);
        Assert.True(v2.TryOpen());
        Assert.Equal("v", v2.Get("k"));
        Assert.Equal("TGD2", System.Text.Encoding.ASCII.GetString(File.ReadAllBytes(P), 0, 4)); // yangi formatga ko'chirildi
        Assert.Equal("v", ((Func<string?>)(() => { var v3 = new DpapiVault(P, Xor, Xor); v3.TryOpen(); return v3.Get("k"); }))());
    }

    [Fact]
    public void OtherMachine_CannotOpen()
    {
        var v = new DpapiVault(P, Xor, Xor); v.Create(); v.Set("k", "v");
        static byte[] Fail(byte[] _) => throw new System.Security.Cryptography.CryptographicException();
        Assert.False(new DpapiVault(P, Xor, Fail).TryOpen());
    }

    [Fact]
    public void Detect_NoneForMissingOrForeignFile_AndPortableForPasswordVault()
    {
        Assert.Equal(VaultMode.None, VaultDetector.Detect(P));
        File.WriteAllText(P, "garbage-garbage");
        Assert.Equal(VaultMode.None, VaultDetector.Detect(P));
        var pv = new PasswordVault(P, new TgDisk.Core.Crypto.Argon2Params(1024, 1, 1)); pv.Create("x");
        Assert.Equal(VaultMode.Portable, VaultDetector.Detect(P));
    }

    [Fact]
    public void SessionStream_PersistsInVault_AndReloads()
    {
        var v = new DpapiVault(P, Xor, Xor); v.Create();
        using (var s = new SessionStream(v, "session")) { s.Write([1, 2, 3, 4], 0, 4); s.Flush(); }
        using var s2 = new SessionStream(v, "session");
        Assert.Equal(4, s2.Length);
        var buf = new byte[4]; Assert.Equal(4, s2.Read(buf, 0, 4));
        Assert.Equal([1, 2, 3, 4], buf);
        Assert.DoesNotContain("AQIDBA", System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(P))); // base64 ochiq holda emas
    }
}

public class FileLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "fl-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Writes_Redacted_Lines()
    {
        var log = new FileLog(_dir);
        log.Write("kirish +998901234567 api_hash=0123456789abcdef0123456789abcdef");
        var text = File.ReadAllText(Path.Combine(_dir, "registro.log"));
        Assert.DoesNotContain("0123456789abcdef", text);
        Assert.DoesNotContain("901234567", text);
    }

    [Fact]
    public void Rotates_AndKeepsAtMostN_Files()
    {
        var log = new FileLog(_dir, maxBytes: 200, keep: 3);
        for (int i = 0; i < 60; i++) log.Write(new string('x', 50));
        var files = Directory.GetFiles(_dir).Select(Path.GetFileName).OrderBy(x => x).ToList();
        Assert.Equal(["registro.1.log", "registro.2.log", "registro.log"], files);
        Assert.All(Directory.GetFiles(_dir), f => Assert.True(new FileInfo(f).Length <= 400));
    }
}
