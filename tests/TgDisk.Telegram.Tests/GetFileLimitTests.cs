using System.Reflection;
using TgDisk.Telegram;

namespace TgDisk.Telegram.Tests;

public class GetFileLimitTests
{
    /// <summary>Regressiya (Windows'da topilgan LIMIT_INVALID): upload.getFile limiti 4096 ga karrali va 1 MiB ni bo'luvchi bo'lishi shart.</summary>
    [Fact]
    public void RequestLimit_is_valid_for_Telegram()
    {
        var f = typeof(WTelegramGateway).GetField("RequestLimit", BindingFlags.NonPublic | BindingFlags.Static)!;
        int limit = (int)f.GetRawConstantValue()!;
        Assert.Equal(0, limit % 4096);
        Assert.Equal(0, (1 << 20) % limit);
    }
}
