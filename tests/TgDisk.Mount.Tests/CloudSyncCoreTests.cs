using TgDisk.Mount;

namespace TgDisk.Mount.Tests;

public class CloudSyncCoreTests
{
    [Fact]
    public void ToEnginePath_maps_and_rejects_outside()
    {
        var root = Path.Combine(Path.GetTempPath(), "sr");
        Assert.Equal("", CloudSyncCore.ToEnginePath(root, root));
        Assert.Equal("a\\b.txt", CloudSyncCore.ToEnginePath(root, Path.Combine(root, "a", "b.txt")));
        Assert.Null(CloudSyncCore.ToEnginePath(root, root + "-other"));
        Assert.Null(CloudSyncCore.ToEnginePath(root, Path.Combine(Path.GetTempPath(), "x")));
    }

    [Fact]
    public async Task Import_then_children_and_hydrate_range()
    {
        await using var fx = await Fx.CreateAsync();
        var core = new CloudSyncCore(fx.Engine);
        core.EnsureFolder("Docs");
        var data = new byte[3_000_000]; new Random(5).NextBytes(data);
        await core.ImportFileAsync("Docs\\big.bin", new MemoryStream(data));

        var kids = core.Children("Docs");
        var k = Assert.Single(kids);
        Assert.Equal("big.bin", k.Name); Assert.Equal("Docs\\big.bin", k.Path);
        Assert.False(k.IsDirectory); Assert.Equal(data.Length, k.Size);
        Assert.True(core.Children("").Single().IsDirectory);

        var got = new MemoryStream();
        long n = await core.HydrateAsync("Docs\\big.bin", 1_000_000, 1_500_000, (m, off, _) =>
        {
            Assert.Equal(1_000_000 + got.Length, off); got.Write(m.Span); return Task.CompletedTask;
        });
        Assert.Equal(1_500_000, n);
        Assert.Equal(data.AsSpan(1_000_000, 1_500_000).ToArray(), got.ToArray());
    }

    [Fact]
    public async Task Hydrate_clamps_to_file_end_and_missing_throws()
    {
        await using var fx = await Fx.CreateAsync();
        var core = new CloudSyncCore(fx.Engine);
        await core.ImportFileAsync("a.txt", new MemoryStream("hello"u8.ToArray()));
        var got = new MemoryStream();
        long n = await core.HydrateAsync("a.txt", 2, 100, (m, _, _) => { got.Write(m.Span); return Task.CompletedTask; });
        Assert.Equal(3, n); Assert.Equal("llo", System.Text.Encoding.UTF8.GetString(got.ToArray()));
        await Assert.ThrowsAsync<FileNotFoundException>(() => core.HydrateAsync("yo'q", 0, 1, (_, _, _) => Task.CompletedTask));
    }

    [Fact]
    public async Task Import_overwrites_rename_and_delete()
    {
        await using var fx = await Fx.CreateAsync();
        var core = new CloudSyncCore(fx.Engine);
        await core.ImportFileAsync("a.txt", new MemoryStream("one"u8.ToArray()));
        await core.ImportFileAsync("a.txt", new MemoryStream("second"u8.ToArray()));
        Assert.Equal(6, fx.Engine.Stat("a.txt")!.Size);
        core.Rename("a.txt", "b.txt");
        Assert.Null(fx.Engine.Stat("a.txt")); Assert.NotNull(fx.Engine.Stat("b.txt"));
        core.Delete("b.txt"); core.Delete("b.txt"); // ikkinchisi xato bermaydi
        Assert.Null(fx.Engine.Stat("b.txt"));
    }
}
