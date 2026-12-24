using System.Security.Cryptography;
using TgDisk.Telegram;

namespace TgDisk.Engine.Tests;

public class ChannelFolderTests
{
    private static async Task Forward(Env e, ChannelRef ch, string name, byte[] data)
    {
        using var ms = new MemoryStream(data);
        await e.Tg.UploadStreamAsync(ch, ms, data.Length, name, "", null, default);
    }

    [Fact]
    public async Task PhoneCreatedChannel_BecomesFolder_AndForeignFilesAppear()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.SyncChannelFolders = true;
        var ch = e.Tg.AddChannelExternally("TgDisk · Foto");
        e.Tg.AddChannelExternally("Boshqa kanal");                       // prefiksi yo'q — e'tiborsiz
        var data = RandomNumberGenerator.GetBytes(40_000);
        await Forward(e, ch, "men.zip", data);
        Assert.True(await e.Engine.SyncChannelFoldersAsync() >= 2);
        var folder = e.Engine.Stat(@"\Foto")!;
        Assert.NotNull(folder);
        Assert.Null(e.Engine.Stat(@"\Boshqa kanal"));
        var file = e.Engine.Stat(@"\Foto\men.zip")!;
        Assert.Equal(data, await e.ReadAllAsync(file.Id, data.Length));
        Assert.Equal(0, await e.Engine.SyncChannelFoldersAsync());       // takror o'zgarish yo'q
    }

    [Fact]
    public async Task DeletedChannelFolder_IsNotResurrected_AndFilesStayDeleted()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.SyncChannelFolders = true;
        var ch = e.Tg.AddChannelExternally("TgDisk · Vaqtincha");
        await Forward(e, ch, "a.bin", RandomNumberGenerator.GetBytes(100));
        await e.Engine.SyncChannelFoldersAsync();
        e.Engine.Delete(@"\Vaqtincha\a.bin"); e.Engine.Delete(@"\Vaqtincha");
        await e.Engine.SyncChannelFoldersAsync();
        Assert.Null(e.Engine.Stat(@"\Vaqtincha"));
    }

    [Fact]
    public async Task TelegramRename_RenamesFolder()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.SyncChannelFolders = true;
        var ch = e.Tg.AddChannelExternally("TgDisk · Eski");
        await e.Engine.SyncChannelFoldersAsync();
        var id = e.Engine.Stat(@"\Eski")!.Id;
        await e.Tg.RenameChannelAsync(ch, "TgDisk · Yangi", default);
        await e.Engine.SyncChannelFoldersAsync();
        Assert.Null(e.Engine.Stat(@"\Eski"));
        Assert.Equal(id, e.Engine.Stat(@"\Yangi")!.Id);
    }

    [Fact]
    public async Task LocalRename_RenamesTelegramChannel()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.SyncChannelFolders = true;
        e.Tg.AddChannelExternally("TgDisk · Eski");
        await e.Engine.SyncChannelFoldersAsync();
        e.Engine.Rename(@"\Eski", @"\Surat");
        await e.Engine.DrainBackgroundAsync();
        var titles = (await e.Tg.ListOwnChannelsAsync(default)).Select(c => c.Title).ToList();
        Assert.Contains("TgDisk · Surat", titles);
        Assert.DoesNotContain("TgDisk · Eski", titles);
        Assert.Equal(0, await e.Engine.SyncChannelFoldersAsync());       // o'z o'zgarishimiz qayta aks etmaydi
        Assert.NotNull(e.Engine.Stat(@"\Surat"));
    }

    [Fact]
    public async Task Disabled_DoesNothing_AndMainChannelIsNeverAFolder()
    {
        await using var e = await Env.CreateAsync();
        e.Tg.AddChannelExternally("TgDisk · Foto");
        Assert.Equal(0, await e.Engine.SyncChannelFoldersAsync());
        Assert.Null(e.Engine.Stat(@"\Foto"));
        e.Engine.SyncChannelFolders = true;
        await e.Engine.SyncChannelFoldersAsync();
        Assert.Single(e.Engine.List(@"\"), n => n.Name == "Foto");        // faqat bitta papka (asosiy kanal papka bo'lmadi)
    }
}
