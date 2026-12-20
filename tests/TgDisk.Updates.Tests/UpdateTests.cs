using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using TgDisk.Updates;

namespace TgDisk.Updates.Tests;

public class SemVerTests
{
    [Theory]
    [InlineData("1.2.3", "1.2.4", -1)]
    [InlineData("1.10.0", "1.9.9", 1)]
    [InlineData("v2.0.0", "2.0.0", 0)]
    [InlineData("1.0.0-rc1", "1.0.0", -1)]
    [InlineData("1.0.0-rc.2", "1.0.0-rc.10", -1)]
    [InlineData("1.0.0-alpha", "1.0.0-beta", -1)]
    [InlineData("1.0.0+build5", "1.0.0", 0)]
    public void Compare(string a, string b, int sign)
    {
        Assert.True(SemVer.TryParse(a, out var x)); Assert.True(SemVer.TryParse(b, out var y));
        Assert.Equal(sign, Math.Sign(x.CompareTo(y)));
    }

    [Theory] [InlineData("")] [InlineData("1.2")] [InlineData("abc")] [InlineData("1.2.x")] [InlineData(null)]
    public void Invalid(string? s) => Assert.False(SemVer.TryParse(s, out _));
}

public class GitHubUpdateTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> f) : HttpMessageHandler
    {
        public List<string> Urls = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        { Urls.Add(r.RequestUri!.ToString()); var resp = f(r); resp.RequestMessage = r; return Task.FromResult(resp); }
    }

    private static string ReleaseJson(string tag, bool pre = false, bool draft = false, bool withSums = true, string zip = "TgDisk-1.2.0-win-x64.zip") => $$"""
    {"tag_name":"{{tag}}","html_url":"https://github.com/o/r/releases/tag/{{tag}}","draft":{{draft.ToString().ToLower()}},"prerelease":{{pre.ToString().ToLower()}},
     "assets":[{"name":"{{zip}}","browser_download_url":"https://github.com/o/r/releases/download/{{tag}}/{{zip}}"}
     {{(withSums ? $",{{\"name\":\"SHA256SUMS.txt\",\"browser_download_url\":\"https://github.com/o/r/releases/download/{tag}/SHA256SUMS.txt\"}}" : "")}}]}
    """;

    [Fact]
    public void Parse_newer_release() 
    {
        var r = GitHubUpdateService.ParseRelease(ReleaseJson("v1.2.0"), new SemVer(1, 1, 0, ""));
        Assert.NotNull(r); Assert.Equal("1.2.0", r!.Version.ToString()); Assert.EndsWith("SHA256SUMS.txt", r.SumsUrl);
    }

    [Fact]
    public void Parse_ignores_same_older_prerelease_draft_and_incomplete()
    {
        var cur = new SemVer(1, 2, 0, "");
        Assert.Null(GitHubUpdateService.ParseRelease(ReleaseJson("v1.2.0"), cur));
        Assert.Null(GitHubUpdateService.ParseRelease(ReleaseJson("v1.1.0"), cur));
        Assert.Null(GitHubUpdateService.ParseRelease(ReleaseJson("v1.3.0", pre: true), cur));
        Assert.Null(GitHubUpdateService.ParseRelease(ReleaseJson("v1.3.0", draft: true), cur));
        Assert.Null(GitHubUpdateService.ParseRelease(ReleaseJson("v1.3.0", withSums: false), cur));
        Assert.Null(GitHubUpdateService.ParseRelease(ReleaseJson("v1.3.0", zip: "evil.zip"), cur));
        Assert.Throws<UpdateException>(() => GitHubUpdateService.ParseRelease("not json", cur));
        Assert.Throws<UpdateException>(() => GitHubUpdateService.ParseRelease("[]", cur));
    }

    [Fact]
    public async Task Check_calls_only_api_without_user_data()
    {
        var h = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReleaseJson("v1.2.0")) });
        var svc = new GitHubUpdateService(new HttpClient(h), "o/r");
        Assert.NotNull(await svc.CheckAsync("1.0.0"));
        Assert.Equal(["https://api.github.com/repos/o/r/releases/latest"], h.Urls);
        await Assert.ThrowsAsync<UpdateException>(() => new GitHubUpdateService(new HttpClient(h), "bad repo!").CheckAsync("1.0.0"));
        await Assert.ThrowsAsync<UpdateException>(() => svc.CheckAsync("dev"));
    }

    [Fact]
    public async Task Check_http_error_throws()
    {
        var svc = new GitHubUpdateService(new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.Forbidden))), "o/r");
        await Assert.ThrowsAsync<UpdateException>(() => svc.CheckAsync("1.0.0"));
    }

    private static (byte[] Zip, string Hash) MakeZip(params (string Name, string Text)[] files)
    {
        var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
            foreach (var (n, t) in files) { using var w = new StreamWriter(z.CreateEntry(n).Open()); w.Write(t); }
        var b = ms.ToArray();
        return (b, Convert.ToHexString(SHA256.HashData(b)).ToLowerInvariant());
    }

    private static ReleaseInfo Rel() => new(new SemVer(1, 2, 0, ""), "v1.2.0", "https://github.com/o/r/releases/tag/v1.2.0",
        "TgDisk-1.2.0-win-x64.zip", "https://github.com/o/r/releases/download/v1.2.0/TgDisk-1.2.0-win-x64.zip",
        "https://github.com/o/r/releases/download/v1.2.0/SHA256SUMS.txt");

    private static string Tmp() => Path.Combine(Path.GetTempPath(), "upd-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Download_verifies_hash_and_extracts()
    {
        var (zip, hash) = MakeZip(("TgDisk.exe", "EXE"), ("sub/readme.txt", "hi"));
        var h = new Handler(r => r.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($"{hash}  TgDisk-1.2.0-win-x64.zip\nabc  other.zip\n") }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) });
        var dest = Tmp();
        try
        {
            double last = 0;
            var dir = await new GitHubUpdateService(new HttpClient(h), "o/r").DownloadAsync(Rel(), dest, new Progress<double>(p => last = p));
            Assert.Equal("EXE", File.ReadAllText(Path.Combine(dir, "TgDisk.exe")));
            Assert.Equal("hi", File.ReadAllText(Path.Combine(dir, "sub", "readme.txt")));
        }
        finally { if (Directory.Exists(dest)) Directory.Delete(dest, true); }
    }

    [Fact]
    public async Task Download_hash_mismatch_deletes_everything()
    {
        var (zip, _) = MakeZip(("TgDisk.exe", "EXE"));
        var h = new Handler(r => r.RequestUri!.AbsolutePath.EndsWith("SHA256SUMS.txt")
            ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(new string('0', 64) + "  TgDisk-1.2.0-win-x64.zip") }
            : new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(zip) });
        var dest = Tmp();
        try
        {
            var ex = await Assert.ThrowsAsync<UpdateException>(() => new GitHubUpdateService(new HttpClient(h), "o/r").DownloadAsync(Rel(), dest));
            Assert.Contains("SHA-256", ex.Message);
            Assert.False(Directory.Exists(Path.Combine(dest, "1.2.0")));
        }
        finally { if (Directory.Exists(dest)) Directory.Delete(dest, true); }
    }

    [Fact]
    public async Task Download_rejects_untrusted_host_and_http()
    {
        var svc = new GitHubUpdateService(new HttpClient(new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK))), "o/r");
        var dest = Tmp();
        try
        {
            await Assert.ThrowsAsync<UpdateException>(() => svc.DownloadAsync(Rel() with { SumsUrl = "https://evil.example/SHA256SUMS.txt" }, dest));
            await Assert.ThrowsAsync<UpdateException>(() => svc.DownloadAsync(Rel() with { SumsUrl = "http://github.com/SHA256SUMS.txt" }, dest));
        }
        finally { if (Directory.Exists(dest)) Directory.Delete(dest, true); }
    }

    [Fact]
    public void SafeExtract_blocks_zip_slip()
    {
        var (zip, _) = MakeZip(("../evil.txt", "x"));
        var dir = Tmp(); Directory.CreateDirectory(dir); var zp = Path.Combine(dir, "a.zip"); File.WriteAllBytes(zp, zip);
        try { Assert.Throws<UpdateException>(() => GitHubUpdateService.SafeExtract(zp, Path.Combine(dir, "out"))); Assert.False(File.Exists(Path.Combine(dir, "evil.txt"))); }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ExpectedHash_handles_formats()
    {
        var h = new string('a', 64);
        Assert.Equal(h, GitHubUpdateService.ExpectedHash($"{h}  x.zip\r\n", "x.zip"));
        Assert.Equal(h, GitHubUpdateService.ExpectedHash($"{h} *x.zip", "x.zip"));
        Assert.Null(GitHubUpdateService.ExpectedHash($"{h}  y.zip", "x.zip"));
        Assert.Null(GitHubUpdateService.ExpectedHash("garbage", "x.zip"));
    }
}

public class UpdateApplierTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "upd-" + Guid.NewGuid().ToString("N"));
    private string Src => Path.Combine(_root, "src");
    private string Dst => Path.Combine(_root, "dst");
    public void Dispose() { try { Directory.Delete(_root, true); } catch (IOException) { } }

    private void Put(string dir, string rel, string text)
    {
        var p = Path.Combine(dir, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(p)!);
        File.WriteAllText(p, text);
    }

    [Fact]
    public void Apply_ReplacesFiles_KeepsBackups_AndDoesNotTouchData()
    {
        Put(Dst, "TgDisk.exe", "old"); Put(Dst, @"TgDisk-data/config.json", "SAQLANADI");
        Put(Src, "TgDisk.exe", "new"); Put(Src, "extra/lib.dll", "lib"); Put(Src, @"TgDisk-data/config.json", "BUZILADI");

        Assert.Equal(2, UpdateApplier.Apply(Src, Dst));
        Assert.Equal("new", File.ReadAllText(Path.Combine(Dst, "TgDisk.exe")));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Dst, "TgDisk.exe.old")));
        Assert.Equal("lib", File.ReadAllText(Path.Combine(Dst, "extra", "lib.dll")));
        Assert.Equal("SAQLANADI", File.ReadAllText(Path.Combine(Dst, "TgDisk-data", "config.json")));

        Assert.Equal(1, UpdateApplier.CleanupBackups(Dst));
        Assert.False(File.Exists(Path.Combine(Dst, "TgDisk.exe.old")));
    }

    [Fact]
    public void Apply_RollsBack_WhenACopyFails()
    {
        Put(Dst, "TgDisk.exe", "old"); Put(Dst, "b.dll", "oldb");
        Put(Src, "TgDisk.exe", "new"); Put(Src, "b.dll", "newb");
        // b.dll ni nusxalash muvaffaqiyatsiz bo'lsin: manzilda shu nomli PAPKA (nom to'qnashuvi emas, lekin yozib bo'lmaydi) — qo'lda taqlid
        Directory.CreateDirectory(Path.Combine(Dst, "c.dll"));
        Put(Src, "c.dll", "newc"); // File.Move(dest,...) ga yetib bormaydi: c.dll papka -> File.Exists false -> Copy xato beradi

        Assert.ThrowsAny<Exception>(() => UpdateApplier.Apply(Src, Dst));
        Assert.Equal("old", File.ReadAllText(Path.Combine(Dst, "TgDisk.exe")));
        Assert.Equal("oldb", File.ReadAllText(Path.Combine(Dst, "b.dll")));
        Assert.False(File.Exists(Path.Combine(Dst, "TgDisk.exe.old")));
    }

    [Fact]
    public void Apply_RejectsUpdateWithoutMainExe()
    {
        Put(Src, "readme.txt", "x"); Directory.CreateDirectory(Dst);
        Assert.Throws<UpdateException>(() => UpdateApplier.Apply(Src, Dst));
    }
}
