using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace TgDisk.Engine.Tests;

public class ShareStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "sh-" + Guid.NewGuid().ToString("N"));
    public ShareStoreTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public void Create_Expire_Limit_Revoke_Persist()
    {
        var now = new DateTimeOffset(2026, 12, 24, 10, 0, 0, TimeSpan.Zero);
        var path = Path.Combine(_dir, "s.json"); var f = Guid.NewGuid();
        var st = new ShareStore(path, () => now);
        var a = st.Create(f, "a.bin", hours: 2, maxDownloads: 2);
        Assert.Equal(32, a.Token.Length); Assert.NotEqual(a.Token, st.Create(f, "a.bin", 2, 0).Token);
        Assert.NotNull(st.TryConsume(a.Token)); Assert.NotNull(st.TryConsume(a.Token));
        Assert.Null(st.TryConsume(a.Token));                                  // limit tugadi
        Assert.Null(st.Find(a.Token));
        var b = st.Create(f, "b.bin", 1, 0);
        Assert.Contains(st.Active(), x => x.Token == b.Token);
        var again = new ShareStore(path, () => now);                          // qayta ochilganda saqlanadi
        Assert.NotNull(again.Find(b.Token));
        now = now.AddHours(2);                                                // muddat o'tdi
        Assert.Null(st.Find(b.Token)); Assert.Empty(st.Active());
        var c = st.Create(f, "c", 5, 0);
        Assert.True(st.Revoke(c.Token)); Assert.False(st.Revoke(c.Token)); Assert.Null(st.Find(c.Token));
        var d1 = st.Create(f, "d", 5, 0); var d2 = st.Create(Guid.NewGuid(), "e", 5, 0);
        Assert.Equal(1, st.RevokeForFile(f)); Assert.Null(st.Find(d1.Token)); Assert.NotNull(st.Find(d2.Token));
    }

    [Fact]
    public void Limits_AreClamped()
    {
        var st = new ShareStore(Path.Combine(_dir, "c.json"), () => DateTimeOffset.UnixEpoch);
        var l = st.Create(Guid.NewGuid(), "x", hours: 0, maxDownloads: -5);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddHours(1), l.ExpiresAt); Assert.Equal(0, l.MaxDownloads);
        Assert.Equal(DateTimeOffset.UnixEpoch.AddHours(24 * 365), st.Create(Guid.NewGuid(), "y", 999_999, 0).ExpiresAt);
    }
}

public class ShareServerTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "shs-" + Guid.NewGuid().ToString("N"));
    private readonly HttpClient _http = new();
    public ShareServerTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { _http.Dispose(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    [Fact]
    public async Task Serves_File_WithRange_CountsOnlyFullDownloads_AndRejectsUnknown()
    {
        await using var e = await Env.CreateAsync();
        var data = RandomNumberGenerator.GetBytes(3 * 1024 * 1024 + 11);
        var n = await e.PutAsync(@"\katta fayl.bin", data);
        var store = new ShareStore(Path.Combine(_dir, "s.json"));
        await using var srv = new ShareServer(e.Engine, store); srv.Start(0, lan: false);
        var link = store.Create(n.Id, n.Name, 1, maxDownloads: 2);
        var url = srv.UrlFor(link);
        Assert.StartsWith("http://127.0.0.1:", url);

        var full = await _http.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Equal(data, await full.Content.ReadAsByteArrayAsync());
        Assert.Contains("attachment", full.Content.Headers.ContentDisposition!.ToString());

        var req = new HttpRequestMessage(HttpMethod.Get, url) { Headers = { Range = new RangeHeaderValue(1000, 1999) } };
        var part = await _http.SendAsync(req);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal(data.AsSpan(1000, 1000).ToArray(), await part.Content.ReadAsByteArrayAsync());
        Assert.Equal(1, store.Find(link.Token)!.Downloads);                    // Range bo'lagi alohida yuklash hisoblanmaydi

        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"http://127.0.0.1:{srv.Port}/s/{new string('0', 32)}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"http://127.0.0.1:{srv.Port}/")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync($"http://127.0.0.1:{srv.Port}/s/../x")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync(url)).StatusCode);   // 2-yuklash
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync(url)).StatusCode); // limit tugadi
        Assert.Equal(HttpStatusCode.NotFound, (await _http.PostAsync(url, new StringContent(""))).StatusCode);   // faqat GET/HEAD
    }

    [Fact]
    public async Task DeletedFile_AndRevokedLink_Return404()
    {
        await using var e = await Env.CreateAsync();
        var n = await e.PutAsync(@"\x.txt", "salom"u8.ToArray());
        var store = new ShareStore(Path.Combine(_dir, "s2.json"));
        await using var srv = new ShareServer(e.Engine, store); srv.Start(0, false);
        var l1 = store.Create(n.Id, "x.txt", 1, 0); var l2 = store.Create(n.Id, "x.txt", 1, 0);
        Assert.Equal("salom", await _http.GetStringAsync(srv.UrlFor(l1)));
        store.Revoke(l1.Token);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync(srv.UrlFor(l1))).StatusCode);
        e.Engine.Delete(@"\x.txt");
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync(srv.UrlFor(l2))).StatusCode);
    }

    [Theory]
    [InlineData("bytes=0-9", 100, true, 0L, 9L)] [InlineData("bytes=90-", 100, true, 90L, 99L)] [InlineData("bytes=-10", 100, true, 90L, 99L)]
    [InlineData("bytes=0-999", 100, true, 0L, 99L)] [InlineData("bytes=100-", 100, false, 0L, 0L)] [InlineData("bytes=5-2", 100, false, 0L, 0L)]
    [InlineData("bytes=0-1,5-6", 100, false, 0L, 0L)] [InlineData("items=0-1", 100, false, 0L, 0L)] [InlineData("bytes=-0", 100, false, 0L, 0L)]
    public void Range_Parsing(string h, long size, bool ok, long s, long en)
    {
        Assert.Equal(ok, ShareServer.TryParseRange(h, size, out var a, out var b));
        if (ok) { Assert.Equal(s, a); Assert.Equal(en, b); }
    }
}
