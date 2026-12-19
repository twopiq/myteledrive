using System.Security.Cryptography;
using TgDisk.Core.Crypto;
using TgDisk.Core.Models;
using TgDisk.Engine;
using TgDisk.Telegram;

namespace TgDisk.Engine.Tests;

public class FolderChannelTests
{
    private const long MiB = Env.MiB;

    private static async Task<int> CountAsync(Env e, ChannelRef ch)
    {
        int n = 0; await foreach (var _ in e.Tg.ReadHistoryAsync(ch, 0, default)) n++; return n;
    }

    [Fact]
    public async Task FilesGoToTheirFolderChannel_RootFilesToMain_AndReadBack()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        e.Engine.FolderChannels = true;
        e.Engine.CreateFolder(@"\Rasmlar"); e.Engine.CreateFolder(@"\Rasmlar\2026"); e.Engine.CreateFolder(@"\Hujjatlar");
        var d1 = RandomNumberGenerator.GetBytes((int)(3 * MiB)); var d2 = RandomNumberGenerator.GetBytes(1000); var d3 = RandomNumberGenerator.GetBytes(500);
        var f1 = await e.PutAsync(@"\Rasmlar\2026\a.jpg", d1);
        var f2 = await e.PutAsync(@"\Hujjatlar\b.txt", d2);
        var f3 = await e.PutAsync(@"\root.txt", d3);

        var c1 = f1.Current!.Chunks[0].ChannelId; var c2 = f2.Current!.Chunks[0].ChannelId; var c3 = f3.Current!.Chunks[0].ChannelId;
        Assert.Equal(3, new[] { c1, c2, c3 }.Distinct().Count());
        Assert.Equal(e.Ch.Id, c3);
        Assert.All(f1.Current.Chunks, c => Assert.Equal(c1, c.ChannelId));

        var folder = e.Meta.Resolve(@"\Rasmlar")!;
        Assert.Equal(c1, folder.ChannelId);
        Assert.StartsWith("TgDisk · Rasmlar", folder.ChannelTitle);
        Assert.Equal(d1, await e.ReadAllAsync(f1.Id, d1.Length));
        Assert.Equal(d2, await e.ReadAllAsync(f2.Id, d2.Length));
        Assert.Equal(d3, await e.ReadAllAsync(f3.Id, d3.Length));
    }

    [Fact]
    public async Task SecondFileInSameFolder_ReusesChannel()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        e.Engine.FolderChannels = true;
        e.Engine.CreateFolder(@"\F");
        var a = await e.PutAsync(@"\F\1.bin", new byte[10]);
        var b = await e.PutAsync(@"\F\2.bin", new byte[10]);
        Assert.Equal(a.Current!.Chunks[0].ChannelId, b.Current!.Chunks[0].ChannelId);
    }

    [Fact]
    public async Task Disabled_UsesMainChannelOnly()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        e.Engine.CreateFolder(@"\F");
        var a = await e.PutAsync(@"\F\1.bin", new byte[10]);
        Assert.Equal(e.Ch.Id, a.Current!.Chunks[0].ChannelId);
        Assert.Null(e.Meta.Resolve(@"\F")!.ChannelId);
    }

    [Fact]
    public async Task AfterRestart_ChannelReopenedByTitle_ForReadAndDelete()
    {
        var e = await Env.CreateAsync(chunk: 2 * MiB);
        try
        {
            e.Engine.FolderChannels = true;
            e.Engine.CreateFolder(@"\F");
            var data = RandomNumberGenerator.GetBytes((int)(2 * MiB));
            var f = await e.PutAsync(@"\F\x.bin", data);
            var chId = f.Current!.Chunks[0].ChannelId;
            await e.Engine.DisposeAsync(); e.Meta.Dispose();
            e.Open(2 * MiB, 64 * MiB, 4); // yangi dvigatel: _channels bo'sh
            e.Engine.FolderChannels = true;
            Assert.Equal(data, await e.ReadAllAsync(f.Id, data.Length));

            e.Engine.Delete(@"\F\x.bin");
            await e.Engine.PurgeDeletedAsync();
            var ch = await e.Tg.EnsureChannelAsync(e.Meta.Resolve(@"\F")!.ChannelTitle!, default);
            Assert.Equal(chId, ch.Id);
            Assert.Equal(0, await CountAsync(e, ch));
        }
        finally { await e.DisposeAsync(); }
    }

    [Fact]
    public async Task EncryptedFiles_WorkAcrossFolderChannels()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        e.Engine.FolderChannels = true;
        e.Engine.Crypto = new EngineCrypto(RandomNumberGenerator.GetBytes(32), true);
        e.Engine.CreateFolder(@"\S");
        var data = RandomNumberGenerator.GetBytes((int)(3 * MiB + 1));
        var f = await e.PutAsync(@"\S\s.bin", data);
        Assert.True(f.Current!.Encrypted);
        Assert.NotEqual(e.Ch.Id, f.Current.Chunks[0].ChannelId);
        Assert.Equal(data, await e.ReadAllAsync(f.Id, data.Length));
    }

    [Fact]
    public async Task MovedFile_StillReadableFromOldChannel()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * MiB);
        e.Engine.FolderChannels = true;
        e.Engine.CreateFolder(@"\A"); e.Engine.CreateFolder(@"\B");
        var data = RandomNumberGenerator.GetBytes(5000);
        var f = await e.PutAsync(@"\A\m.bin", data);
        e.Engine.Rename(@"\A\m.bin", @"\B\m.bin");
        Assert.Equal(data, await e.ReadAllAsync(f.Id, data.Length));
    }

    [Fact]
    public void SetChannel_RejectsRootAndFiles()
    {
        using var m = new TgDisk.Core.Metadata.MetadataStore(Path.Combine(Path.GetTempPath(), "sc-" + Guid.NewGuid().ToString("N")), Guid.NewGuid());
        var f = m.Create(Node.RootId, "f.txt", NodeKind.File);
        Assert.Throws<InvalidOperationException>(() => m.SetChannel(f.Id, 1, "t"));
        Assert.Throws<InvalidOperationException>(() => m.SetChannel(Node.RootId, 1, "t"));
    }
}
