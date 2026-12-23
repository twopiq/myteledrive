using System.Security.Cryptography;
using TgDisk.Engine;
using TgDisk.Telegram;

namespace TgDisk.Engine.Tests;

public class ImportCacheTests
{
    private static async Task<UploadedDoc> ForwardAsync(Env e, string name, byte[] data, string? caption = "forwarded")
    {
        using var ms = new MemoryStream(data);
        return await e.Tg.UploadStreamAsync(e.Ch, ms, data.Length, name, caption ?? "", null, default);
    }

    [Fact]
    public async Task Foreign_document_in_channel_appears_on_disk_and_is_readable()
    {
        await using var e = await Env.CreateAsync();
        var data = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 7);
        await ForwardAsync(e, "photo-from-phone.zip", data);
        Assert.Equal(1, await e.Engine.ImportForeignAsync());
        var node = e.Engine.Stat(@"\Telegram\photo-from-phone.zip")!;
        Assert.Equal(data.Length, node.Size);
        Assert.Equal(data, await e.ReadAllAsync(node.Id, data.Length));
        Assert.Equal(0, await e.Engine.ImportForeignAsync()); // takror qo'shilmaydi
    }

    [Fact]
    public async Task Import_works_again_after_user_deleted_the_Telegram_folder()
    {
        await using var e = await Env.CreateAsync();
        int first = e.Tg.AddForeignPhoto(e.Ch, RandomNumberGenerator.GetBytes(10_000));
        Assert.Equal(1, await e.Engine.ImportForeignAsync());
        e.Engine.Delete($@"\Telegram\photo_{first}.jpg"); e.Engine.Delete(@"\Telegram");   // tozalash: papkaning o'zi ham o'chirildi
        var data = RandomNumberGenerator.GetBytes(20_000);
        int second = e.Tg.AddForeignPhoto(e.Ch, data);
        Assert.Equal(1, await e.Engine.ImportForeignAsync());                                  // oldin "Tugun topilmadi" bilan yiqilardi
        var node = e.Engine.Stat($@"\Telegram\photo_{second}.jpg")!;
        Assert.Equal(data, await e.ReadAllAsync(node.Id, data.Length));
        Assert.Null(e.Engine.Stat($@"\Telegram\photo_{first}.jpg"));                          // eski o'chirilgan rasm qaytib kelmaydi
    }

    [Fact]
    public async Task Foreign_photo_in_channel_appears_on_disk_as_jpg_and_is_readable_after_restart()
    {
        await using var e = await Env.CreateAsync();
        var data = RandomNumberGenerator.GetBytes(1_500_000);
        int msg = e.Tg.AddForeignPhoto(e.Ch, data);
        Assert.Equal(1, await e.Engine.ImportForeignAsync());
        var node = e.Engine.Stat($@"\Telegram\photo_{msg}.jpg")!;
        Assert.Equal(data.Length, node.Size);
        Assert.Equal(data, await e.ReadAllAsync(node.Id, data.Length));
        e.Engine.ClearCaches();
        await e.Engine.DisposeAsync(); await Env.CreateAsync(reuse: e);          // qayta ishga tushish: ma'lumot indeksdan (rasm turi saqlangan)
        Assert.Equal(data, await e.ReadAllAsync(node.Id, data.Length));
        Assert.Equal(0, await e.Engine.ImportForeignAsync());                    // takror qo'shilmaydi
    }

    [Fact]
    public async Task Own_chunks_and_index_messages_are_not_imported()
    {
        await using var e = await Env.CreateAsync();
        await e.PutAsync(@"\mine.bin", RandomNumberGenerator.GetBytes(3 * 1024 * 1024));
        Assert.Equal(0, await e.Engine.ImportForeignAsync());
        Assert.Null(e.Engine.Stat(@"\Telegram"));
    }

    [Fact]
    public async Task Deleted_imported_file_is_not_resurrected()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.PurgeDelaySeconds = 3600;
        await ForwardAsync(e, "x.bin", RandomNumberGenerator.GetBytes(5000));
        await e.Engine.ImportForeignAsync();
        e.Engine.Delete(@"\Telegram\x.bin");
        Assert.Equal(0, await e.Engine.ImportForeignAsync());
        Assert.Null(e.Engine.Stat(@"\Telegram\x.bin"));
    }

    [Fact]
    public async Task Cache_is_cleared_after_file_read_fully_in_sequence()
    {
        await using var e = await Env.CreateAsync(readAhead: 0);
        var data = RandomNumberGenerator.GetBytes(5 * 1024 * 1024);
        var n = await e.PutAsync(@"\big.bin", data);
        e.Cache.Clear();
        Assert.Equal(data, await e.ReadAllAsync(n.Id, data.Length, step: 1 << 20));
        Assert.Equal(0, e.Cache.CurrentBytes);
    }
}
