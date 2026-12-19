using System.Net;
using System.Security.Cryptography;
using System.Xml.Linq;
using TgDisk.Core.Metadata;
using TgDisk.Engine;
using TgDisk.Mount;
using TgDisk.Mount.WebDav;
using TgDisk.Telegram;

namespace TgDisk.Mount.WebDav.Tests;

public sealed class Fx : IAsyncDisposable
{
    public string Dir = Path.Combine(Path.GetTempPath(), "dav-" + Guid.NewGuid().ToString("N"));
    public FakeTelegramGateway Tg = new();
    public MetadataStore Meta = null!;
    public DriveEngine Engine = null!;
    public WebDavServer Server = null!;
    public HttpClient Http = null!;
    public static readonly XNamespace D = "DAV:";

    public static async Task<Fx> CreateAsync()
    {
        var f = new Fx();
        await f.Tg.BeginLoginAsync("+1", default); await f.Tg.SubmitLoginAsync("12345", default);
        var ch = await f.Tg.EnsureChannelAsync("TgDisk", default);
        f.Meta = new MetadataStore(Path.Combine(f.Dir, "index"), Guid.NewGuid());
        f.Engine = new DriveEngine(f.Meta, f.Tg, ch, new BlockCache(Path.Combine(f.Dir, "cache"), 64 << 20),
            Path.Combine(f.Dir, "st"), Path.Combine(f.Dir, "ob.txt"), new EngineOptions(2 << 20, 2), new FloodPolicy((_, _) => Task.CompletedTask));
        f.Server = new WebDavServer(f.Engine, 1L << 40);
        f.Server.Start();
        f.Http = new HttpClient { BaseAddress = f.Server.BaseUri };
        return f;
    }

    public HttpRequestMessage Req(string method, string path, Action<HttpRequestMessage>? cfg = null)
    {
        var r = new HttpRequestMessage(new HttpMethod(method), path); cfg?.Invoke(r); return r;
    }

    public async Task<HttpResponseMessage> SendAsync(string method, string path, Action<HttpRequestMessage>? cfg = null) =>
        await Http.SendAsync(Req(method, path, cfg));

    public async ValueTask DisposeAsync()
    {
        Http.Dispose(); await Server.DisposeAsync(); await Engine.DisposeAsync(); Meta.Dispose();
        try { Directory.Delete(Dir, true); } catch { }
    }
}

public class WebDavTests
{
    [Fact]
    public async Task PutGet_RoundTrips_MultiChunk_AndOverwrite()
    {
        await using var f = await Fx.CreateAsync();
        var data = RandomNumberGenerator.GetBytes(5 * 1024 * 1024 + 11);
        var put = await f.Http.PutAsync("a.bin", new ByteArrayContent(data));
        Assert.Equal(HttpStatusCode.Created, put.StatusCode);
        Assert.Equal(data, await f.Http.GetByteArrayAsync("a.bin"));

        var data2 = RandomNumberGenerator.GetBytes(1000);
        Assert.Equal(HttpStatusCode.NoContent, (await f.Http.PutAsync("a.bin", new ByteArrayContent(data2))).StatusCode);
        Assert.Equal(data2, await f.Http.GetByteArrayAsync("a.bin"));
    }

    [Fact]
    public async Task Range_PartialAndSuffix_AndInvalid()
    {
        await using var f = await Fx.CreateAsync();
        var data = RandomNumberGenerator.GetBytes(3_000_000);
        await f.Http.PutAsync("r.bin", new ByteArrayContent(data));
        var r = await f.SendAsync("GET", "r.bin", q => q.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(2_000_000, 2_000_099));
        Assert.Equal(HttpStatusCode.PartialContent, r.StatusCode);
        Assert.Equal(data[2_000_000..2_000_100], await r.Content.ReadAsByteArrayAsync());
        var s = await f.SendAsync("GET", "r.bin", q => q.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(null, 10));
        Assert.Equal(data[^10..], await s.Content.ReadAsByteArrayAsync());
        var bad = await f.SendAsync("GET", "r.bin", q => q.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(9_000_000, null));
        Assert.Equal(HttpStatusCode.RequestedRangeNotSatisfiable, bad.StatusCode);
    }

    [Fact]
    public async Task Mkcol_Propfind_Depth_AndHead()
    {
        await using var f = await Fx.CreateAsync();
        Assert.Equal(HttpStatusCode.Created, (await f.SendAsync("MKCOL", "Docs")).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await f.SendAsync("MKCOL", "Docs")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await f.SendAsync("MKCOL", "Yo'q/Ichki")).StatusCode);
        await f.Http.PutAsync("Docs/salom dunyo.txt", new ByteArrayContent(new byte[42]));

        var pf = await f.SendAsync("PROPFIND", "Docs/", r => r.Headers.Add("Depth", "1"));
        Assert.Equal((HttpStatusCode)207, pf.StatusCode);
        var doc = XDocument.Parse(await pf.Content.ReadAsStringAsync());
        var responses = doc.Descendants(Fx.D + "response").ToList();
        Assert.Equal(2, responses.Count);
        var file = responses.Single(x => x.Element(Fx.D + "href")!.Value.EndsWith("salom%20dunyo.txt"));
        Assert.Equal("42", file.Descendants(Fx.D + "getcontentlength").Single().Value);
        Assert.NotNull(responses[0].Descendants(Fx.D + "collection").SingleOrDefault());

        var d0 = await f.SendAsync("PROPFIND", "Docs/", r => r.Headers.Add("Depth", "0"));
        Assert.Single(XDocument.Parse(await d0.Content.ReadAsStringAsync()).Descendants(Fx.D + "response"));
        Assert.Equal(HttpStatusCode.NotFound, (await f.SendAsync("PROPFIND", "yoq", r => r.Headers.Add("Depth", "0"))).StatusCode);

        var head = await f.SendAsync("HEAD", "Docs/salom dunyo.txt");
        Assert.Equal(42, head.Content.Headers.ContentLength);
    }

    [Fact]
    public async Task PutIntoMissingParent_Conflicts_AndNoGhostFile()
    {
        await using var f = await Fx.CreateAsync();
        Assert.Equal(HttpStatusCode.Conflict, (await f.Http.PutAsync("yoq/a.txt", new ByteArrayContent([1]))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.Http.GetAsync("yoq/a.txt")).StatusCode);
    }

    [Fact]
    public async Task Move_RenamesFile_AndFolder_RespectsOverwrite()
    {
        await using var f = await Fx.CreateAsync();
        await f.SendAsync("MKCOL", "A");
        await f.Http.PutAsync("A/x.txt", new ByteArrayContent([1, 2, 3]));
        await f.Http.PutAsync("y.txt", new ByteArrayContent([9]));
        string dest(string p) => new Uri(f.Server.BaseUri, p).AbsoluteUri;

        Assert.Equal(HttpStatusCode.Created, (await f.SendAsync("MOVE", "A/x.txt", r => r.Headers.Add("Destination", dest("z.txt")))).StatusCode);
        Assert.Equal(new byte[] { 1, 2, 3 }, await f.Http.GetByteArrayAsync("z.txt"));

        var noOver = await f.SendAsync("MOVE", "z.txt", r => { r.Headers.Add("Destination", dest("y.txt")); r.Headers.Add("Overwrite", "F"); });
        Assert.Equal(HttpStatusCode.PreconditionFailed, noOver.StatusCode);
        var over = await f.SendAsync("MOVE", "z.txt", r => r.Headers.Add("Destination", dest("y.txt")));
        Assert.Equal(HttpStatusCode.NoContent, over.StatusCode);
        Assert.Equal(new byte[] { 1, 2, 3 }, await f.Http.GetByteArrayAsync("y.txt"));

        Assert.Equal(HttpStatusCode.Created, (await f.SendAsync("MOVE", "A", r => r.Headers.Add("Destination", dest("B")))).StatusCode);
        Assert.Equal((HttpStatusCode)207, (await f.SendAsync("PROPFIND", "B/", r => r.Headers.Add("Depth", "0"))).StatusCode);
    }

    [Fact]
    public async Task Delete_FileAndNonEmptyFolderRecursively()
    {
        await using var f = await Fx.CreateAsync();
        await f.SendAsync("MKCOL", "D"); await f.SendAsync("MKCOL", "D/E");
        await f.Http.PutAsync("D/E/f.txt", new ByteArrayContent([1]));
        Assert.Equal(HttpStatusCode.NoContent, (await f.SendAsync("DELETE", "D")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await f.SendAsync("DELETE", "D")).StatusCode);
        Assert.Null(f.Engine.Stat(@"\D\E\f.txt"));
    }

    [Fact]
    public async Task OptionsLockUnlockProppatch_AndUnknownMethod()
    {
        await using var f = await Fx.CreateAsync();
        var o = await f.SendAsync("OPTIONS", "");
        Assert.Contains("1,2", string.Join(",", o.Headers.GetValues("DAV")));
        var l = await f.SendAsync("LOCK", "a.txt");
        Assert.Equal(HttpStatusCode.OK, l.StatusCode);
        Assert.True(l.Headers.Contains("Lock-Token"));
        Assert.Equal(HttpStatusCode.NoContent, (await f.SendAsync("UNLOCK", "a.txt")).StatusCode);
        Assert.Equal((HttpStatusCode)207, (await f.SendAsync("PROPPATCH", "a.txt")).StatusCode);
        Assert.Equal(HttpStatusCode.NotImplemented, (await f.SendAsync("COPY", "a.txt")).StatusCode);
    }

    [Fact]
    public async Task WrongTokenOrTraversal_IsRejected()
    {
        await using var f = await Fx.CreateAsync();
        using var raw = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{f.Server.Port}/") };
        Assert.Equal(HttpStatusCode.NotFound, (await raw.GetAsync("tokensiz/a.txt")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await raw.GetAsync("")).StatusCode);
        Assert.NotEqual(HttpStatusCode.OK, (await raw.SendAsync(new HttpRequestMessage(new HttpMethod("PROPFIND"), f.Server.Token + "/../x"))).StatusCode);
    }

    [Theory]
    [InlineData("bytes=0-9", 100, true, 0, 9)]
    [InlineData("bytes=90-", 100, true, 90, 99)]
    [InlineData("bytes=-5", 100, true, 95, 99)]
    [InlineData("bytes=0-999", 100, true, 0, 99)]
    [InlineData("bytes=100-", 100, false, 0, 0)]
    [InlineData("bytes=5-2", 100, false, 0, 0)]
    [InlineData("bytes=1-2,4-5", 100, false, 0, 0)]
    public void RangeParser(string h, long size, bool ok, long s, long e)
    {
        Assert.Equal(ok, WebDavServer.TryParseRange(h, size, out var st, out var en));
        if (ok) { Assert.Equal(s, st); Assert.Equal(e, en); }
    }

    private sealed class FakeMapper(bool ok) : IDriveMapper
    {
        public string? Letter; public Uri? Url; public bool Unmapped;
        public Task<bool> MapAsync(string l, Uri u, CancellationToken ct) { Letter = l; Url = u; return Task.FromResult(ok); }
        public Task UnmapAsync(string l, CancellationToken ct) { Unmapped = true; return Task.CompletedTask; }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Host_StartsServer_MapsDrive_AndUnmounts(bool mapOk)
    {
        await using var f = await Fx.CreateAsync();
        var m = new FakeMapper(mapOk);
        await using var host = new WebDavDriveHost(null, m);
        using var fs = new DriveFileSystem(f.Engine);
        await host.MountAsync(fs, new MountOptions("T:"), default);
        Assert.True(host.IsMounted);
        Assert.Equal("T:", m.Letter);
        Assert.Equal(mapOk, host.Mapped);
        using var http = new HttpClient();
        Assert.Equal(HttpStatusCode.OK, (await http.SendAsync(new HttpRequestMessage(HttpMethod.Options, host.Url))).StatusCode);
        await host.UnmountAsync(default);
        Assert.False(host.IsMounted);
        Assert.Equal(mapOk, m.Unmapped);
    }
}
