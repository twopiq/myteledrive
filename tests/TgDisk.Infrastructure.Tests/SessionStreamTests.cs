using TgDisk.Infrastructure;

namespace TgDisk.Infrastructure.Tests;

public class SessionStreamTests
{
    private static (DpapiVault V, string Dir) NewVault()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ss-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        var v = new DpapiVault(Path.Combine(dir, "v.bin"), d => d, d => d); v.Create();
        return (v, dir);
    }

    /// <summary>WTelegram ketma-ketligi: Position=0, Write(yangi), SetLength(yangi uzunlik). Oraliq (buzuq) holat vault'ga tushmasligi kerak.</summary>
    [Fact]
    public void Write_is_not_persisted_until_SetLength()
    {
        var (v, dir) = NewVault();
        try
        {
            var s = new SessionStream(v, "session");
            s.Position = 0; s.Write(new byte[100].Select(_ => (byte)1).ToArray()); s.SetLength(100);
            Assert.Equal(100, Convert.FromBase64String(v.Get("session")!).Length);

            // keyingi, QISQAROQ yozuv: Write'dan keyin (SetLength'dan oldin) jarayon o'chirildi deb tasavvur qilamiz
            s.Position = 0; s.Write(new byte[40].Select(_ => (byte)2).ToArray());
            var mid = Convert.FromBase64String(v.Get("session")!);
            Assert.Equal(100, mid.Length); Assert.All(mid, b => Assert.Equal(1, b)); // hali eski, to'liq sessiya

            s.SetLength(40);
            var done = Convert.FromBase64String(v.Get("session")!);
            Assert.Equal(40, done.Length); Assert.All(done, b => Assert.Equal(2, b));

            var again = new SessionStream(v, "session");
            Assert.Equal(40, again.Length);
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>Mavjud sessiya vault'dan yuklangach u O'SISHI mumkin (yangi DC kaliti): oldin NotSupportedException "Memory stream is not expandable".</summary>
    [Fact]
    public void Loaded_session_can_grow()
    {
        var (v, dir) = NewVault();
        try
        {
            var first = new SessionStream(v, "g"); first.Write(new byte[50]); first.Flush();
            var s = new SessionStream(v, "g");
            Assert.Equal(50, s.Length);
            s.Position = 0; s.Write(new byte[120]); s.SetLength(120);
            Assert.Equal(120, Convert.FromBase64String(v.Get("g")!).Length);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Flush_and_Dispose_persist_pending_write()
    {
        var (v, dir) = NewVault();
        try
        {
            var s = new SessionStream(v, "k"); s.Write([1, 2, 3]); Assert.Null(v.Get("k")); s.Flush();
            Assert.Equal(3, Convert.FromBase64String(v.Get("k")!).Length);
            var s2 = new SessionStream(v, "j"); s2.Write([9]); s2.Dispose();
            Assert.Single(Convert.FromBase64String(v.Get("j")!));
        }
        finally { Directory.Delete(dir, true); }
    }
}
