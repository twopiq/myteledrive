using System.Security.Cryptography;
using TgDisk.Engine;
using TgDisk.Telegram;

namespace TgDisk.Engine.Tests;

public class ExcludeTests
{
    [Theory]
    [InlineData("~$report.docx", true)]
    [InlineData("a.TMP", true)]
    [InlineData("Thumbs.db", true)]
    [InlineData("report.docx", false)]
    [InlineData("tmp.txt", false)]
    [InlineData("x.tmp.exe", false)]
    public void Glob_matching(string name, bool expected) =>
        Assert.Equal(expected, new ExcludeMatcher(["~$*", "*.tmp", "Thumbs.db"]).IsExcluded(name));

    [Fact] public void Empty_or_null_patterns_exclude_nothing()
    {
        Assert.False(new ExcludeMatcher(null).IsExcluded("a.tmp"));
        Assert.False(new ExcludeMatcher(["", "  "]).IsExcluded("a.tmp"));
    }

    private static int Count(Env e) { int c = 0; foreach (var _ in e.Tg.ReadHistoryAsync(e.Ch, 0, default).ToBlockingEnumerable()) c++; return c; }

    [Fact]
    public async Task Excluded_file_is_not_uploaded_and_outbox_stays_empty()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.Exclude = new ExcludeMatcher(["*.tmp"]);
        await e.PutAsync(@"\~wrl0001.tmp", RandomNumberGenerator.GetBytes(5000));
        Assert.Equal(0, Count(e));
        Assert.Equal(0, e.Engine.PendingUploads);
    }

    [Fact]
    public async Task ClearCaches_KeepsLocalOnlyCopyOfExcludedFile()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.Exclude = new ExcludeMatcher(["*.tmp"]);
        var data = RandomNumberGenerator.GetBytes(5000);
        var n = await e.PutAsync(@"\keep.tmp", data);
        await e.Engine.DisposeAsync();
        await Env.CreateAsync(reuse: e); // dastur qayta ishga tushdi: staging endi "ochiq" emas
        e.Engine.Exclude = new ExcludeMatcher(["*.tmp"]);
        e.Engine.ClearCaches(); // dastur yopilganda
        Assert.Equal(data, await e.ReadAllAsync(n.Id, data.Length)); // yagona nusxa yo'qolmagan
    }

    [Fact]
    public async Task Excluded_file_renamed_after_restart_gets_uploaded()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.Exclude = new ExcludeMatcher(["*.tmp"]);
        var data = RandomNumberGenerator.GetBytes(5000);
        var n = await e.PutAsync(@"\late.tmp", data);
        await e.Engine.DisposeAsync();
        await Env.CreateAsync(reuse: e);
        e.Engine.Exclude = new ExcludeMatcher(["*.tmp"]);
        e.Engine.Rename(@"\late.tmp", @"\final.docx");
        for (int i = 0; i < 100 && Count(e) == 0; i++) await Task.Delay(100);
        Assert.Equal(1, Count(e));
        Assert.Equal(data, await e.ReadAllAsync(n.Id, data.Length));
    }

    [Fact]
    public async Task Excluded_temp_renamed_to_real_name_gets_uploaded()
    {
        await using var e = await Env.CreateAsync();
        e.Engine.Exclude = new ExcludeMatcher(["*.tmp"]);
        var data = RandomNumberGenerator.GetBytes(5000);
        var n = await e.PutAsync(@"\save.tmp", data);
        Assert.Equal(0, Count(e));
        e.Engine.Rename(@"\save.tmp", @"\report.docx");
        for (int i = 0; i < 100 && Count(e) == 0; i++) await Task.Delay(100);
        Assert.Equal(1, Count(e));
        Assert.Equal(data, await e.ReadAllAsync(n.Id, data.Length));
    }
}
