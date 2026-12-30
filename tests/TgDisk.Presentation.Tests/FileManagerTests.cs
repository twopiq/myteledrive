using System.Security.Cryptography;
using TgDisk.Presentation;

namespace TgDisk.Presentation.Tests;

public sealed class FmFixture : IAsyncDisposable
{
    public Sandbox Sb = new();
    public AppController C = null!;
    public FileManagerViewModel Fm = null!;
    public string Local = Path.Combine(Path.GetTempPath(), "fm-" + Guid.NewGuid().ToString("N"));

    public static async Task<FmFixture> CreateAsync(Action<Sandbox>? cfg = null)
    {
        var f = new FmFixture();
        cfg?.Invoke(f.Sb);
        f.Sb.SeedMachineVault(); f.Sb.Env.Tg.SessionExists = true;
        f.C = f.Sb.Controller();
        await f.C.InitializeAsync();
        Assert.Equal(AppState.Mounted, f.C.State);
        f.Fm = new FileManagerViewModel(f.C.Engine!);
        Directory.CreateDirectory(f.Local);
        return f;
    }

    public string MakeFile(string rel, byte[] data)
    {
        var p = Path.Combine(Local, rel); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, data); return p;
    }

    public async ValueTask DisposeAsync()
    {
        await C.StopAsync(); Sb.Dispose();
        try { Directory.Delete(Local, true); } catch { }
    }
}

public class FileManagerTests
{
    [Fact]
    public async Task Upload_Browse_Download_RoundTrip_WithFolders()
    {
        await using var f = await FmFixture.CreateAsync();
        var big = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 7);
        f.MakeFile("Proyekt/a.bin", big);
        f.MakeFile("Proyekt/Ichki/b.txt", [1, 2, 3]);
        var up = await f.Fm.UploadAsync([Path.Combine(f.Local, "Proyekt")]); Assert.True(up == 2, f.Fm.Status);

        Assert.Single(f.Fm.Items);
        var folder = f.Fm.Items[0];
        Assert.True(folder.IsFolder); Assert.Equal("Proyekt", folder.Name);
        f.Fm.Open(folder);
        Assert.Equal("\\Proyekt", f.Fm.DisplayPath);
        Assert.Equal(["Ichki", "a.bin"], f.Fm.Items.Select(i => i.Name));       // papkalar birinchi
        Assert.Equal("3 MB", f.Fm.Items[1].SizeText);

        string dest = Path.Combine(f.Local, "olingan"); Directory.CreateDirectory(dest);
        Assert.Equal(2, await f.Fm.DownloadAsync([folder], dest));
        Assert.Equal(big, File.ReadAllBytes(Path.Combine(dest, "Proyekt", "a.bin")));
        Assert.Equal(new byte[] { 1, 2, 3 }, File.ReadAllBytes(Path.Combine(dest, "Proyekt", "Ichki", "b.txt")));
        Assert.Empty(Directory.GetFiles(dest, "*.part", SearchOption.AllDirectories));

        f.Fm.Up(); Assert.Equal("", f.Fm.CurrentPath); Assert.False(f.Fm.CanGoUp);
    }

    [Fact]
    public async Task Upload_ConflictPolicies()
    {
        await using var f = await FmFixture.CreateAsync();
        var p = f.MakeFile("x.txt", [1]);
        await f.Fm.UploadAsync([p]);
        File.WriteAllBytes(p, [9, 9]);

        Assert.Equal(0, await f.Fm.UploadAsync([p], ConflictPolicy.Skip));
        Assert.Single(f.Fm.Items);
        Assert.Equal(1, await f.Fm.UploadAsync([p], ConflictPolicy.KeepBoth));
        Assert.Equal(["x (1).txt", "x.txt"], f.Fm.Items.Select(i => i.Name));
        Assert.Equal(1, await f.Fm.UploadAsync([p], ConflictPolicy.Overwrite));
        Assert.Equal(2, f.Fm.Items.Count);
        Assert.Equal(2, f.Fm.Items.Single(i => i.Name == "x.txt").Size);
    }

    [Fact]
    public async Task NewFolder_Rename_Delete_AndErrorsReported()
    {
        await using var f = await FmFixture.CreateAsync();
        f.Fm.NewFolder("A");
        f.Fm.NewFolder("A");
        Assert.Equal(Strings.FmNameTaken, f.Fm.Status);
        f.Fm.NewFolder("yomon/nom");
        Assert.Equal(Strings.FmBadName, f.Fm.Status);

        f.Fm.Rename(f.Fm.Items[0], "B");
        Assert.Equal("B", f.Fm.Items[0].Name);
        f.Fm.Open(f.Fm.Items[0]);
        f.Fm.NewFolder("C");
        f.Fm.Up();
        f.Fm.Delete([f.Fm.Items[0]]);      // bo'sh emas papka ham rekursiv o'chadi
        Assert.Empty(f.Fm.Items);
    }

    [Fact]
    public async Task Search_FindsInNestedFolders_ShowsLocation_AndRenameWorksFromResults()
    {
        await using var f = await FmFixture.CreateAsync();
        f.MakeFile("A/B/hisobot-2026.txt", [1]);
        f.MakeFile("A/rasm.png", [2]);
        f.MakeFile("hisobot-eski.txt", [3]);
        await f.Fm.UploadAsync([Path.Combine(f.Local, "A"), Path.Combine(f.Local, "hisobot-eski.txt")]);
        f.Fm.Filter = "HISOBOT";
        Assert.Equal(2, f.Fm.Items.Count);
        var nested = f.Fm.Items.Single(i => i.Path == @"A\B\hisobot-2026.txt");
        Assert.Contains(@"\A\B", nested.Shown);
        f.Fm.Rename(nested, "yangi.txt");
        f.Fm.Filter = "yangi";
        Assert.Equal(@"A\B\yangi.txt", Assert.Single(f.Fm.Items).Path);
        f.Fm.Filter = "";
        Assert.Equal(["A", "hisobot-eski.txt"], f.Fm.Items.Select(i => i.Name));
    }

    [Fact]
    public async Task Filter_NarrowsItems_AndNavigationClearsIt()
    {
        await using var f = await FmFixture.CreateAsync();
        f.Fm.NewFolder("Rasmlar"); f.Fm.NewFolder("Hujjatlar");
        f.Fm.Filter = "rasm";
        Assert.Equal(["Rasmlar"], f.Fm.Items.Select(i => i.Name));
        f.Fm.Open(f.Fm.Items[0]);
        Assert.Equal("", f.Fm.Filter);
    }

    [Fact]
    public async Task WorksWithEncryption_AndDownloadNeverOverwritesExisting()
    {
        await using var f = await FmFixture.CreateAsync();
        f.C.KdfParams = new TgDisk.Core.Crypto.Argon2Params(1024, 1, 1);
        f.C.EnableEncryption("parol-12345");
        var data = RandomNumberGenerator.GetBytes(1_500_000);
        await f.Fm.UploadAsync([f.MakeFile("s.bin", data)]);
        string dest = Path.Combine(f.Local, "o"); Directory.CreateDirectory(dest);
        File.WriteAllBytes(Path.Combine(dest, "s.bin"), [0]);
        await f.Fm.DownloadAsync(f.Fm.Items, dest);
        Assert.Equal([0], File.ReadAllBytes(Path.Combine(dest, "s.bin")));
        Assert.Equal(data, File.ReadAllBytes(Path.Combine(dest, "s (1).bin")));
    }

    [Fact]
    public void FormatSize_Works()
    {
        Assert.Equal("0 B", FileManagerViewModel.FormatSize(0));
        Assert.Equal("1 KB", FileManagerViewModel.FormatSize(1024));
        Assert.Equal("1.5 MB", FileManagerViewModel.FormatSize(1536 * 1024));
    }

    [Fact]
    public async Task ManagerOnlyMode_MountsWithoutHost_AndEngineWorks()
    {
        await using var f = await FmFixture.CreateAsync(sb => sb.Config = sb.Config with { MountMode = "manager" });
        Assert.False(f.C.HasDrive);
        Assert.False(f.Sb.Hosts.Host.IsMounted);
        Assert.Equal(Strings.ManagerOnlyActive, f.C.Message);
        f.Fm.NewFolder("Z");
        Assert.Single(f.Fm.Items);
    }

    [Fact]
    public async Task StartManagerOnly_FromNeedsWinFsp()
    {
        using var sb = new Sandbox();
        sb.Hosts.Install = null;
        sb.SeedMachineVault(); sb.Env.Tg.SessionExists = true;
        var c = sb.Controller();
        await c.InitializeAsync();
        Assert.Equal(AppState.NeedsWinFsp, c.State);
        await c.StartManagerOnlyAsync();
        Assert.Equal(AppState.Mounted, c.State);
        Assert.NotNull(c.Engine); Assert.False(c.HasDrive);
        await c.StopAsync();
    }
}
