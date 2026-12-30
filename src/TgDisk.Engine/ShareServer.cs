using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using TgDisk.Core.Models;

namespace TgDisk.Engine;

/// <summary>
/// Ulashish havolalari uchun kichik HTTP server: faqat <c>GET/HEAD /s/{token}</c> — bitta fayl yuklab olinadi (Range bilan). Papka ro'yxati yo'q,
/// token noma'lum/eskirgan/limiti tugagan bo'lsa bir xil 404. Shifrlangan fayllar HECH QACHON berilmaydi. Standart: faqat shu kompyuter (127.0.0.1);
/// lan=true bo'lsa tarmoqdagi boshqa qurilmalar ham ochadi (administrator huquqi va xavfsizlik devori ruxsati kerak bo'lishi mumkin).
/// </summary>
public sealed class ShareServer : IAsyncDisposable
{
    private const int Buf = 256 * 1024;
    private readonly DriveEngine _engine; private readonly ShareStore _store; private readonly Action<string>? _log;
    private HttpListener? _listener; private CancellationTokenSource? _cts; private Task? _loop;

    public int Port { get; private set; }
    public bool LanActive { get; private set; }

    public ShareServer(DriveEngine engine, ShareStore store, Action<string>? log = null) { _engine = engine; _store = store; _log = log; }

    /// <param name="port">0 — tasodifiy bo'sh port.</param>
    public void Start(int port, bool lan)
    {
        for (int attempt = 0; attempt < 10 && _listener is null; attempt++)
        {
            int p = port;
            if (p == 0) { var probe = new TcpListener(IPAddress.Loopback, 0); probe.Start(); p = ((IPEndPoint)probe.LocalEndpoint).Port; probe.Stop(); }
            foreach (var host in lan ? new[] { "+", "127.0.0.1" } : new[] { "127.0.0.1" })
            {
                var l = new HttpListener();
                l.Prefixes.Add($"http://{host}:{p}/");
                try { l.Start(); _listener = l; Port = p; LanActive = host == "+"; break; }
                catch (HttpListenerException) { l.Close(); }
            }
            if (port != 0) break; // qat'iy port so'ralgan: qayta tasodifiy urinish yo'q
        }
        if (_listener is null) throw new IOException("Ulashish serveri uchun port ochib bo'lmadi (band yoki ruxsat yo'q).");
        if (lan && !LanActive) _log?.Invoke("Ulashish serveri faqat shu kompyuterda ochildi (tarmoq uchun administrator huquqi kerak).");
        _cts = new CancellationTokenSource();
        _loop = Task.Run(() => AcceptLoop(_cts.Token));
    }

    /// <summary>Havola uchun URL: tarmoq rejimida kompyuterning LAN IPv4 manzili, aks holda 127.0.0.1.</summary>
    public string UrlFor(ShareLink link) => $"http://{(LanActive ? LanAddress() ?? "127.0.0.1" : "127.0.0.1")}:{Port}/s/{link.Token}";

    public static string? LanAddress() =>
        // Standart shlyuzi (gateway) bor adapter afzal: virtual adapterlar (WSL, Hyper-V, VPN-sizlar) odatda shlyuzsiz bo'ladi
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .OrderByDescending(n => n.GetIPProperties().GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .Select(a => a.Address).FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(a) && !a.ToString().StartsWith("169.254."))?.ToString();

    private async Task AcceptLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext ctx;
            try { ctx = await _listener!.GetContextAsync().ConfigureAwait(false); }
            catch (Exception) when (ct.IsCancellationRequested || !(_listener?.IsListening ?? false)) { return; }
            catch (Exception e) { _log?.Invoke("Ulashish serveri xatosi: " + e.Message); continue; }
            _ = Task.Run(() => HandleAsync(ctx, ct), ct);
        }
    }

    private async Task HandleAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        var req = ctx.Request; var res = ctx.Response;
        try
        {
            res.AddHeader("X-Content-Type-Options", "nosniff"); res.AddHeader("Cache-Control", "no-store");
            var path = req.Url?.AbsolutePath ?? "";
            if (!(req.HttpMethod is "GET" or "HEAD") || !path.StartsWith("/s/", StringComparison.Ordinal)) { res.StatusCode = 404; return; }
            var token = path[3..];
            var link = _store.Find(token);
            var node = link is null ? null : _engine.Get(link.FileId);
            if (link is null || node is null || node.Deleted || node.Kind != NodeKind.File || node.Current is null || node.Current.Encrypted) { res.StatusCode = 404; return; }

            long size = node.Size, start = 0, end = size - 1;
            res.AddHeader("Accept-Ranges", "bytes");
            res.ContentType = "application/octet-stream";
            res.AddHeader("Content-Disposition", $"attachment; filename*=UTF-8''{Uri.EscapeDataString(node.Name)}");
            var range = req.Headers["Range"];
            if (range is not null && TryParseRange(range, size, out start, out end)) res.StatusCode = 206;
            else if (range is not null) { res.StatusCode = 416; res.AddHeader("Content-Range", $"bytes */{size}"); return; }
            long len = size == 0 ? 0 : end - start + 1;
            if (res.StatusCode == 206) res.AddHeader("Content-Range", $"bytes {start}-{end}/{size}");
            res.ContentLength64 = len;
            if (req.HttpMethod == "HEAD" || len == 0) return;
            // yuklash hisobi: faqat fayl boshidan boshlanganda (davom ettirish bo'laklari alohida yuklash hisoblanmaydi)
            if (start == 0 && _store.TryConsume(token) is null) { res.StatusCode = 404; return; }
            if (start == 0) _log?.Invoke($"Ulashish: '{node.Name}' yuklab olinmoqda ({req.RemoteEndPoint?.Address}).");
            var buf = new byte[Buf]; long pos = start;
            while (pos <= end)
            {
                int want = (int)Math.Min(Buf, end - pos + 1);
                int got = await _engine.ReadAsync(node.Id, pos, buf.AsMemory(0, want), ct).ConfigureAwait(false);
                if (got <= 0) throw new IOException("Fayl kutilganidan qisqa.");
                await res.OutputStream.WriteAsync(buf.AsMemory(0, got), ct).ConfigureAwait(false);
                pos += got;
            }
        }
        catch (Exception e) when (e is HttpListenerException or IOException or OperationCanceledException or ObjectDisposedException) { /* mijoz uzildi */ }
        catch (Exception e) { _log?.Invoke("Ulashish xatosi: " + e.Message); try { res.StatusCode = 500; } catch (Exception) { } }
        finally { try { res.Close(); } catch (Exception) { } }
    }

    public static bool TryParseRange(string header, long size, out long start, out long end)
    {
        start = 0; end = size - 1;
        if (!header.StartsWith("bytes=", StringComparison.Ordinal) || header.Contains(',') || size == 0) return false;
        var parts = header[6..].Split('-', 2);
        if (parts.Length != 2) return false;
        if (parts[0].Length == 0)
        {
            if (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out long suf) || suf <= 0) return false;
            start = Math.Max(0, size - suf); end = size - 1; return true;
        }
        if (!long.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out start) || start >= size) return false;
        if (parts[1].Length == 0) end = size - 1;
        else if (!long.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out end) || end < start) return false;
        end = Math.Min(end, size - 1);
        return true;
    }

    public async ValueTask DisposeAsync()
    {
        try { _cts?.Cancel(); } catch (ObjectDisposedException) { }
        try { _listener?.Stop(); _listener?.Close(); } catch (Exception) { }
        if (_loop is not null) { try { await _loop.ConfigureAwait(false); } catch (Exception) { } }
    }
}
