using TgDisk.Presentation;

namespace TgDisk.Presentation.Tests;

public class SyncScheduleTests
{
    [Theory]
    [InlineData("7:5", "07:05")] [InlineData("07:05", "07:05")] [InlineData("23.59", "23:59")] [InlineData(" 00:00 ", "00:00")]
    [InlineData("24:00", "")] [InlineData("12:60", "")] [InlineData("abc", "")] [InlineData("", "")] [InlineData(null, "")] [InlineData("12", "")]
    public void Normalize_AcceptsValidTimes_RejectsOthers(string? input, string expected) => Assert.Equal(expected, SyncSchedule.Normalize(input));

    [Fact]
    public void Next_IsTodayIfLater_ElseTomorrow_AndStrictlyAfterNow()
    {
        var now = new DateTime(2026, 12, 23, 10, 0, 0);
        Assert.Equal(new DateTime(2026, 12, 23, 18, 30, 0), SyncSchedule.Next(now, "18:30"));
        Assert.Equal(new DateTime(2026, 12, 24, 3, 0, 0), SyncSchedule.Next(now, "03:00"));
        Assert.Equal(new DateTime(2026, 12, 24, 10, 0, 0), SyncSchedule.Next(now, "10:00"));   // aynan hozir — keyingi kunga
        Assert.Equal(new DateTime(2027, 1, 1, 0, 0, 0), SyncSchedule.Next(new DateTime(2026, 12, 31, 23, 59, 30), "00:00"));
        Assert.Null(SyncSchedule.Next(now, ""));
        Assert.Null(SyncSchedule.Next(now, "xx"));
    }

    [Fact]
    public void Config_NormalizesDailyTime_AndHasNewDefaults()
    {
        Assert.Equal("06:00", new AppConfig { DailySyncTime = "6:0" }.Normalize().DailySyncTime);
        Assert.Equal("", new AppConfig { DailySyncTime = "bad" }.Normalize().DailySyncTime);
        var d = new AppConfig();
        Assert.True(d.ImportByCategory); Assert.True(d.ThumbnailPrefetch); Assert.Equal("", d.DailySyncTime);
    }
}
