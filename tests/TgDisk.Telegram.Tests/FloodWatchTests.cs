using TgDisk.Telegram;

namespace TgDisk.Telegram.Tests;

public class FloodWatchTests
{
    [Fact]
    public async Task FloodWait_IsVisibleWhileWaiting()
    {
        (string Op, int SecondsLeft)? during = null;
        var p = new FloodPolicy((_, _) => { during = FloodWatch.Current; return Task.CompletedTask; });
        int n = 0;
        await p.ExecuteAsync(() => ++n == 1 ? throw new TelegramFloodException(30, "Upload") : Task.FromResult(1), default);
        Assert.NotNull(during);
        Assert.Equal("Upload", during!.Value.Op);
        Assert.InRange(during.Value.SecondsLeft, 30, 40);
    }
}
