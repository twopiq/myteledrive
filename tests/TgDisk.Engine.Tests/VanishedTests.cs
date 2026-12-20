using System.Security.Cryptography;
using TgDisk.Engine;
using TgDisk.Telegram;

namespace TgDisk.Engine.Tests;

public class VanishedTests
{
    [Fact]
    public async Task File_deleted_in_telegram_disappears_from_disk_and_remaining_chunks_are_purged()
    {
        await using var e = await Env.CreateAsync(chunk: 2 * Env.MiB);
        e.Engine.PurgeDelaySeconds = 0;
        var keep = await e.PutAsync(@"\keep.bin", RandomNumberGenerator.GetBytes(1000));
        var big = await e.PutAsync(@"\big.bin", RandomNumberGenerator.GetBytes((int)(3 * Env.MiB))); // 2 ta bo'lak
        var chunks = e.Meta.Get(big.Id)!.Current!.Chunks;
        Assert.Equal(2, chunks.Count);
        await e.Tg.DeleteMessagesAsync(e.Ch, [chunks[0].MessageId], default); // foydalanuvchi Telegram'da bitta bo'lakni o'chirdi

        Assert.Equal(1, await e.Engine.RemoveVanishedAsync());
        Assert.Null(e.Engine.Stat(@"\big.bin"));
        Assert.NotNull(e.Engine.Stat(@"\keep.bin"));
        await e.Engine.PurgeDeletedAsync();
        int left = 0; await foreach (var m in e.Tg.ReadHistoryAsync(e.Ch, 0, default)) if (m.Document is not null) left++;
        Assert.Equal(1, left); // faqat keep.bin
    }

    [Fact]
    public async Task Nothing_removed_when_all_messages_look_missing()
    {
        await using var e = await Env.CreateAsync();
        var ids = new List<int>();
        for (int i = 0; i < 5; i++) { var n = await e.PutAsync($@"\f{i}.bin", RandomNumberGenerator.GetBytes(500)); ids.Add(e.Meta.Get(n.Id)!.Current!.Chunks[0].MessageId); }
        await e.Tg.DeleteMessagesAsync(e.Ch, ids, default);
        Assert.Equal(0, await e.Engine.RemoveVanishedAsync()); // himoya ishladi
        Assert.NotNull(e.Engine.Stat(@"\f0.bin"));
    }

    [Fact]
    public async Task Existing_files_are_untouched()
    {
        await using var e = await Env.CreateAsync();
        await e.PutAsync(@"\a.bin", RandomNumberGenerator.GetBytes(500));
        Assert.Equal(0, await e.Engine.RemoveVanishedAsync());
        Assert.NotNull(e.Engine.Stat(@"\a.bin"));
    }
}
