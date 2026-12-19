using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Xml.Linq;
using TgDisk.Core.Metadata;
using TgDisk.Core.Models;
using TgDisk.Engine;

namespace TgDisk.Mount.WebDav;

/// <summary>
/// Minimal WebDAV (RFC 4918, class 1+2) serveri: faqat 127.0.0.1, URL'da tasodifiy token (boshqa mahalliy jarayonlar taxmin qila olmasin).
/// WinFsp o'rnatilmagan bo'lsa zaxira rejim: Windows "net use T: http://127.0.0.1:port/token/" bilan administratorsiz ulaydi.
/// </summary>
public sealed class WebDavServer : IAsyncDisposable
{
    private static readonly XNamespace D = "DAV:";
    private const int Buf = 1 << 20;

    private readonly DriveEngine _engine;
    private readonly long _totalBytes;
    private readonly Action<string>? _log;
    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private readonly string _prefixPath;

    public int Port { get; private set; }
    public string Token { get; }
    public Uri BaseUri => new($"http://127.0.0.1:{Port}/{Token}/");

    public WebDavServer(DriveEngine engine, long totalBytes, Action<string>? log = null, string? token = null)
    {
        _engine = engine; _totalBytes = totalBytes; _log = log;
        Token = token ?? Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(12)).ToLowerInvariant();
        _prefixPath = "/" + Token + "/";
    }

    public void Start()
    {
        for (int attempt = 0; attempt < 10; attempt++)
        {
            var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start();
            int port = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop();
            var l = new HttpListener();
            l.Prefixes.Add($"http://127.0.0.1:{port}/");
            try { l.Start(); }
            catch (HttpListenerException) { l.Close(); continue; } // port band bo'lib qoldi — qayta urinish
            _listener = l; Port = port; break;
        }
        if (_listener is null) throw new IOException("WebDAV uchun bo'sh port topilmadi.");
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => AcceptLoop(_cts.Token));
    }

    private async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener!.GetContextAsync().ConfigureAwait(false); }
            catch (Exception) when (ct.IsCancellationRequested || !(_listener?.IsListening ?? false)) { return; }
            catch (Exception e) { _log?.Invoke("WebDAV accept xatosi: " + e.Message); continue; }
            _ = Task.Run(() => HandleAsync(ctx, ct), ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request; var res = ctx.Response;
        try
        {
            var raw = req.Url!.AbsolutePath;
            if (!raw.StartsWith(_prefixPath, StringComparison.Ordinal) && raw + "/" != _prefixPath) { res.StatusCode = 404; return; }
            string rel = Uri.UnescapeDataString(raw.Length >= _prefixPath.Length ? raw[_prefixPath.Length..] : "").Trim('/');
            if (rel.Split('/').Any(s => s is ".." or ".")) { res.StatusCode = 400; return; }
            string path = rel.Replace('/', '\\');
            res.AddHeader("DAV", "1,2"); res.AddHeader("MS-Author-Via", "DAV");
            switch (req.HttpMethod.ToUpperInvariant())
            {
                case "OPTIONS":
                    res.AddHeader("Allow", "OPTIONS, PROPFIND, PROPPATCH, GET, HEAD, PUT, DELETE, MKCOL, MOVE, LOCK, UNLOCK");
                    res.StatusCode = 200; break;
                case "PROPFIND": await PropFindAsync(req, res, path, rel).ConfigureAwait(false); break;
                case "PROPPATCH": await PropPatchAsync(res, rel).ConfigureAwait(false); break;
                case "GET": case "HEAD": await GetAsync(req, res, path, ct).ConfigureAwait(false); break;
                case "PUT": await PutAsync(req, res, path, ct).ConfigureAwait(false); break;
                case "DELETE": DeleteRec(res, path); break;
                case "MKCOL": Mkcol(req, res, path); break;
                case "MOVE": Move(req, res, path); break;
                case "LOCK": await LockAsync(res).ConfigureAwait(false); break;
                case "UNLOCK": res.StatusCode = 204; break;
                default: res.StatusCode = 501; break; // COPY va boshqalar
            }
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _log?.Invoke($"WebDAV {req.HttpMethod} xatosi: {e.GetType().Name}");
            try { res.StatusCode = Map(e); } catch { }
        }
        finally { try { res.Close(); } catch { } }
    }

    private static int Map(Exception e) => e switch
    {
        NameCollisionException => 412,
        FolderNotEmptyException => 409,
        FileNotFoundException or DirectoryNotFoundException => 404,
        ArgumentException => 400,
        UnauthorizedAccessException => 403,
        InvalidOperationException => 403,
        _ => 500,
    };

    // ---------- PROPFIND ----------
    private async Task PropFindAsync(HttpListenerRequest req, HttpListenerResponse res, string path, string rel)
    {
        var node = _engine.Stat(path);
        if (node is null) { res.StatusCode = 404; return; }
        string depth = req.Headers["Depth"] ?? "infinity";
        var items = new List<(Node Node, string Href)> { (node, Href(rel, node.Kind == NodeKind.Folder)) };
        if (node.Kind == NodeKind.Folder && depth != "0")
            foreach (var c in _engine.List(path))
                items.Add((c, Href(rel.Length == 0 ? c.Name : rel + "/" + c.Name, c.Kind == NodeKind.Folder)));
        var ms = new XElement(D + "multistatus", items.Select(i => Response(i.Node, i.Href)));
        res.StatusCode = 207;
        await WriteXmlAsync(res, new XDocument(new XDeclaration("1.0", "utf-8", null), ms)).ConfigureAwait(false);
    }

    private string Href(string rel, bool folder)
    {
        var enc = string.Join('/', rel.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.EscapeDataString));
        return _prefixPath + enc + (folder && enc.Length > 0 ? "/" : "");
    }

    private XElement Response(Node n, string href)
    {
        bool folder = n.Kind == NodeKind.Folder;
        var prop = new XElement(D + "prop",
            new XElement(D + "displayname", n.Id == Node.RootId ? "TgDisk" : n.Name),
            new XElement(D + "resourcetype", folder ? new XElement(D + "collection") : null),
            new XElement(D + "creationdate", n.Created.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)),
            new XElement(D + "getlastmodified", n.Modified.UtcDateTime.ToString("R", CultureInfo.InvariantCulture)));
        if (!folder)
        {
            prop.Add(new XElement(D + "getcontentlength", n.Size.ToString(CultureInfo.InvariantCulture)));
            prop.Add(new XElement(D + "getcontenttype", "application/octet-stream"));
        }
        else
        {
            prop.Add(new XElement(D + "quota-available-bytes", _totalBytes.ToString(CultureInfo.InvariantCulture)));
            prop.Add(new XElement(D + "quota-used-bytes", "0"));
        }
        return new XElement(D + "response", new XElement(D + "href", href),
            new XElement(D + "propstat", prop, new XElement(D + "status", "HTTP/1.1 200 OK")));
    }

    private async Task PropPatchAsync(HttpListenerResponse res, string rel)
    {
        // Windows vaqtlarni o'rnatmoqchi bo'ladi — qabul qilamiz, e'tiborsiz qoldiramiz
        var ms = new XElement(D + "multistatus", new XElement(D + "response", new XElement(D + "href", Href(rel, false)),
            new XElement(D + "propstat", new XElement(D + "prop"), new XElement(D + "status", "HTTP/1.1 200 OK"))));
        res.StatusCode = 207;
        await WriteXmlAsync(res, new XDocument(ms)).ConfigureAwait(false);
    }

    private static async Task WriteXmlAsync(HttpListenerResponse res, XDocument doc)
    {
        var bytes = System.Text.Encoding.UTF8.GetBytes(doc.Declaration + "\n" + doc.Root);
        res.ContentType = "application/xml; charset=utf-8"; res.ContentLength64 = bytes.Length;
        await res.OutputStream.WriteAsync(bytes).ConfigureAwait(false);
    }

    // ---------- GET / HEAD ----------
    private async Task GetAsync(HttpListenerRequest req, HttpListenerResponse res, string path, CancellationToken ct)
    {
        var n = _engine.Stat(path);
        if (n is null) { res.StatusCode = 404; return; }
        if (n.Kind == NodeKind.Folder) { res.StatusCode = 405; return; }
        long size = n.Size, start = 0, end = size - 1;
        res.AddHeader("Accept-Ranges", "bytes");
        res.AddHeader("Last-Modified", n.Modified.UtcDateTime.ToString("R", CultureInfo.InvariantCulture));
        res.ContentType = "application/octet-stream";
        var range = req.Headers["Range"];
        if (range is not null && TryParseRange(range, size, out start, out end)) res.StatusCode = 206;
        else if (range is not null) { res.StatusCode = 416; res.AddHeader("Content-Range", $"bytes */{size}"); return; }
        long len = size == 0 ? 0 : end - start + 1;
        if (res.StatusCode == 206) res.AddHeader("Content-Range", $"bytes {start}-{end}/{size}");
        res.ContentLength64 = len;
        if (req.HttpMethod == "HEAD" || len == 0) return;
        var buf = new byte[Buf]; long pos = start;
        while (pos <= end)
        {
            int want = (int)Math.Min(Buf, end - pos + 1);
            int got = await _engine.ReadAsync(n.Id, pos, buf.AsMemory(0, want), ct).ConfigureAwait(false);
            if (got <= 0) throw new IOException("Fayl kutilganidan qisqa.");
            await res.OutputStream.WriteAsync(buf.AsMemory(0, got), ct).ConfigureAwait(false);
            pos += got;
        }
    }

    public static bool TryParseRange(string header, long size, out long start, out long end)
    {
        start = 0; end = size - 1;
        if (!header.StartsWith("bytes=") || header.Contains(',') || size == 0) return false;
        var parts = header[6..].Split('-', 2);
        if (parts.Length != 2) return false;
        if (parts[0].Length == 0) // suffix: oxirgi N bayt
        {
            if (!long.TryParse(parts[1], out long suf) || suf <= 0) return false;
            start = Math.Max(0, size - suf); end = size - 1; return true;
        }
        if (!long.TryParse(parts[0], out start) || start >= size) return false;
        if (parts[1].Length == 0) end = size - 1;
        else if (!long.TryParse(parts[1], out end) || end < start) return false;
        end = Math.Min(end, size - 1);
        return true;
    }

    // ---------- PUT ----------
    private async Task PutAsync(HttpListenerRequest req, HttpListenerResponse res, string path, CancellationToken ct)
    {
        var existing = _engine.Stat(path);
        if (existing is { Kind: NodeKind.Folder }) { res.StatusCode = 405; return; }
        var parts = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) { res.StatusCode = 405; return; }
        if (_engine.Stat(string.Join('\\', parts[..^1])) is not { Kind: NodeKind.Folder }) { res.StatusCode = 409; return; }
        bool created = existing is null;
        var node = existing ?? _engine.CreateFile(path);
        try
        {
            await _engine.PrepareWriteAsync(node.Id, truncate: true, ct).ConfigureAwait(false);
            var buf = new byte[Buf]; long off = 0; int n;
            while ((n = await req.InputStream.ReadAsync(buf, ct).ConfigureAwait(false)) > 0) { _engine.Write(node.Id, off, buf.AsSpan(0, n)); off += n; }
            await _engine.FlushAsync(node.Id, ct).ConfigureAwait(false);
        }
        catch when (created)
        {
            try { _engine.Delete(path); } catch (Exception) { }
            throw;
        }
        res.StatusCode = created ? 201 : 204;
    }

    // ---------- DELETE / MKCOL / MOVE / LOCK ----------
    private void DeleteRec(HttpListenerResponse res, string path)
    {
        var n = _engine.Stat(path);
        if (n is null) { res.StatusCode = 404; return; }
        if (n.Id == Node.RootId) { res.StatusCode = 403; return; }
        DeleteTree(path, n);
        res.StatusCode = 204;
    }

    private void DeleteTree(string path, Node n)
    {
        if (n.Kind == NodeKind.Folder)
            foreach (var c in _engine.List(path)) DeleteTree(path + "\\" + c.Name, c);
        _engine.Delete(path);
    }

    private void Mkcol(HttpListenerRequest req, HttpListenerResponse res, string path)
    {
        if (req.ContentLength64 > 0) { res.StatusCode = 415; return; }
        if (_engine.Stat(path) is not null) { res.StatusCode = 405; return; }
        var parts = path.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0 || _engine.Stat(string.Join('\\', parts[..^1])) is not { Kind: NodeKind.Folder }) { res.StatusCode = 409; return; }
        _engine.CreateFolder(path);
        res.StatusCode = 201;
    }

    private void Move(HttpListenerRequest req, HttpListenerResponse res, string path)
    {
        var dest = req.Headers["Destination"];
        if (dest is null || !Uri.TryCreate(dest, UriKind.RelativeOrAbsolute, out var du)) { res.StatusCode = 400; return; }
        string dpath = du.IsAbsoluteUri ? du.AbsolutePath : dest;
        dpath = Uri.UnescapeDataString(dpath);
        if (!dpath.StartsWith(_prefixPath, StringComparison.Ordinal)) { res.StatusCode = 502; return; }
        string to = dpath[_prefixPath.Length..].Trim('/').Replace('/', '\\');
        var src = _engine.Stat(path);
        if (src is null) { res.StatusCode = 404; return; }
        if (to.Length == 0 || src.Id == Node.RootId) { res.StatusCode = 403; return; }
        var parts = to.Split('\\', StringSplitOptions.RemoveEmptyEntries);
        if (_engine.Stat(string.Join('\\', parts[..^1])) is not { Kind: NodeKind.Folder }) { res.StatusCode = 409; return; }
        var existing = _engine.Stat(to);
        bool overwrite = !string.Equals(req.Headers["Overwrite"], "F", StringComparison.OrdinalIgnoreCase);
        if (existing is not null)
        {
            if (existing.Id == src.Id) { res.StatusCode = 204; return; } // faqat harf registri o'zgargan bo'lishi mumkin
            if (!overwrite) { res.StatusCode = 412; return; }
            DeleteTree(to, existing);
        }
        _engine.Rename(path, to);
        res.StatusCode = existing is null ? 201 : 204;
    }

    private static async Task LockAsync(HttpListenerResponse res)
    {
        // Office/Explorer LOCK talab qiladi; yagona foydalanuvchi — haqiqiy blokirovka kerak emas
        string token = "opaquelocktoken:" + Guid.NewGuid();
        var prop = new XElement(D + "prop", new XElement(D + "lockdiscovery", new XElement(D + "activelock",
            new XElement(D + "locktype", new XElement(D + "write")), new XElement(D + "lockscope", new XElement(D + "exclusive")),
            new XElement(D + "depth", "infinity"), new XElement(D + "timeout", "Second-3600"),
            new XElement(D + "locktoken", new XElement(D + "href", token)))));
        res.AddHeader("Lock-Token", $"<{token}>");
        res.StatusCode = 200;
        await WriteXmlAsync(res, new XDocument(prop)).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        _cts?.Cancel();
        try { _listener?.Close(); } catch { }
        if (_loop is not null) { try { await _loop.ConfigureAwait(false); } catch { } }
        _cts?.Dispose(); _listener = null;
    }
}
