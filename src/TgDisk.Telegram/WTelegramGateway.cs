using System.Runtime.CompilerServices;
using TL;
using WTelegram;

namespace TgDisk.Telegram;

public sealed record TelegramCredentials(int ApiId, string ApiHash);

/// <summary>WTelegramClient asosidagi gateway. Sessiya biz bergan Stream'da saqlanadi (vault tomonidan shifrlanadi).</summary>
public sealed class WTelegramGateway : ITelegramGateway
{
    private const int Block = 1024 * 1024;
    /// <summary>upload.getFile limiti: 4096 ga karrali va 1 MiB ni bo'ladigan bo'lishi shart.</summary>
    internal const int RequestLimit = Block;

    private readonly Client _client;
    private readonly FloodPolicy _policy;
    private readonly Dictionary<long, Channel> _channelCache = new();
    private User? _me;
    private string? _phone;

    public WTelegramGateway(TelegramCredentials creds, Stream sessionStore, FloodPolicy? policy = null, int parallelTransfers = 10)
    {
        _policy = policy ?? new FloodPolicy();
        _client = new Client(what => what switch
        {
            "api_id" => creds.ApiId.ToString(),
            "api_hash" => creds.ApiHash,
            "phone_number" => _phone,
            // MUHIM: sessiya tiklanganda WTelegramClient joriy foydalanuvchini "user_id" yoki telefon bilan solishtiradi, mos kelmasa
            // sessiyani LOGOUT qiladi. QR bilan kirganda telefon yo'q ("qr" belgisi) — natijada har safar qayta ishga tushganda
            // sessiya serverda o'chirilar edi. "-1" = "har qanday foydalanuvchi qabul" (sessiya baribir shu akkauntga tegishli).
            "user_id" => "-1",
            "password" => OnPasswordRequested(),
            _ => null,
        }, sessionStore)
        { ParallelTransfers = Math.Clamp(parallelTransfers, 1, 16) }; // WTelegramClient standarti 2; Telegram rasmiy hujjati bir nechta parallel qismni tavsiya qiladi. FLOOD_WAIT chiqsa FloodPolicy kutadi
    }

    public bool IsPremium => _me?.flags.HasFlag(User.Flags.premium) == true;

    public async Task<AuthState> BeginLoginAsync(string phone, CancellationToken ct)
    {
        _phone = phone;
        return await StepAsync(phone).ConfigureAwait(false);
    }

    public async Task<AuthState> SubmitLoginAsync(string value, CancellationToken ct)
    {
        if (_qrTask is null || !_pwWanted) return await StepAsync(value).ConfigureAwait(false);
        int requestsBefore = _pwRequests;
        _pwTcs!.TrySetResult(value);
        // kutamiz: kirish tugaydi, yoki kutubxona parolni yana so'raydi (noto'g'ri parol)
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            ct.ThrowIfCancellationRequested();
            if (_qrTask.IsCompleted) break;
            if (_pwRequests > requestsBefore) throw new InvalidOperationException("PASSWORD_HASH_INVALID");
            await Task.Delay(50, ct).ConfigureAwait(false);
        }
        return await FinishQrAsync().ConfigureAwait(false);
    }

    // ---- QR bilan kirish: kutubxonaning LoginWithQRCode'i fon vazifada ishlaydi; UI qadamma-qadam so'raydi ----
    private Task<User>? _qrTask;
    private volatile string? _qrUrl;
    private DateTimeOffset _qrExpires;
    private volatile bool _pwWanted;
    private int _pwRequests;
    private TaskCompletionSource<string>? _pwTcs;

    private string? OnPasswordRequested()
    {
        if (_qrTask is null) return null;
        var tcs = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pwTcs = tcs; Interlocked.Increment(ref _pwRequests); _pwWanted = true;
        try { return tcs.Task.GetAwaiter().GetResult(); }
        finally { _pwWanted = false; }
    }

    public async Task<QrLoginStatus> QrLoginStepAsync(CancellationToken ct)
    {
        if (_qrTask is null)
        {
            _qrTask = Task.Run(() => _client.LoginWithQRCode((url, expires) => { _qrUrl = url; _qrExpires = new DateTimeOffset(DateTime.SpecifyKind(expires, DateTimeKind.Utc)); }));
        }
        // birinchi URL kelguncha (yoki tugaguncha) qisqa kutish
        for (int i = 0; i < 60 && _qrUrl is null && !_qrTask.IsCompleted && !_pwWanted; i++) await Task.Delay(50, ct).ConfigureAwait(false);
        if (_qrTask.IsCompleted) return new QrLoginStatus(await FinishQrAsync().ConfigureAwait(false), null, null);
        if (_pwWanted) return new QrLoginStatus(AuthState.NeedPassword, null, null);
        return new QrLoginStatus(AuthState.WaitingForQr, _qrUrl, _qrExpires);
    }

    private async Task<AuthState> FinishQrAsync()
    {
        if (_qrTask is null || !_qrTask.IsCompleted) return _pwWanted ? AuthState.NeedPassword : AuthState.WaitingForQr;
        try { _me = await _qrTask.ConfigureAwait(false); }
        catch (RpcException e) { _qrTask = null; _qrUrl = null; throw Map(e); }
        catch (Exception) { _qrTask = null; _qrUrl = null; throw; }
        return AuthState.LoggedIn;
    }

    private async Task<AuthState> StepAsync(string input)
    {
        try
        {
            string? next = await _client.Login(input).ConfigureAwait(false);
            if (next is null) { _me = _client.User; return AuthState.LoggedIn; }
            return next switch
            {
                "verification_code" => AuthState.NeedCode,
                "password" => AuthState.NeedPassword,
                "phone_number" => AuthState.NeedPhone,
                _ => throw new InvalidOperationException($"Kutilmagan kirish bosqichi: {next}"),
            };
        }
        catch (RpcException e) { throw Map(e); }
    }

    public async Task<ChannelRef> EnsureChannelAsync(string title, CancellationToken ct) =>
        await _policy.ExecuteAsync(async () =>
        {
            try
            {
                var chats = await _client.Messages_GetAllChats().ConfigureAwait(false);
                var existing = chats.chats.Values.OfType<Channel>()
                    .FirstOrDefault(c => c.title == title && c.IsChannel && c.flags.HasFlag(Channel.Flags.creator));
                if (existing is null)
                {
                    var upd = await _client.Channels_CreateChannel(title, "TgDisk", broadcast: true).ConfigureAwait(false);
                    existing = upd.Chats.Values.OfType<Channel>().First();
                }
                _channelCache[existing.id] = existing;
                return new ChannelRef(existing.id, existing.access_hash, existing.title);
            }
            catch (RpcException e) { throw Map(e); }
        }, ct).ConfigureAwait(false);

    public async Task<IReadOnlyList<ChannelRef>> ListOwnChannelsAsync(CancellationToken ct) =>
        await _policy.ExecuteAsync(async () =>
        {
            try
            {
                var chats = await _client.Messages_GetAllChats().ConfigureAwait(false);
                var own = chats.chats.Values.OfType<Channel>().Where(c => c.IsChannel && c.flags.HasFlag(Channel.Flags.creator)).ToList();
                foreach (var c in own) _channelCache[c.id] = c;
                return (IReadOnlyList<ChannelRef>)own.Select(c => new ChannelRef(c.id, c.access_hash, c.title)).ToList();
            }
            catch (RpcException e) { throw Map(e); }
        }, ct).ConfigureAwait(false);

    public async Task<ChannelRef> RenameChannelAsync(ChannelRef channel, string newTitle, CancellationToken ct) =>
        await _policy.ExecuteAsync(async () =>
        {
            try
            {
                await _client.Channels_EditTitle(new InputChannel(channel.Id, channel.AccessHash), newTitle).ConfigureAwait(false);
                return channel with { Title = newTitle };
            }
            catch (RpcException e) when (e.Message == "CHAT_NOT_MODIFIED") { return channel with { Title = newTitle }; }
            catch (RpcException e) { throw Map(e); }
        }, ct).ConfigureAwait(false);

    /// <summary>
    /// DIQQAT: bu yerda qayta urinish YO'Q. WTelegramClient yuklashdan keyin (xato bo'lsa ham) oqimni yopadi, shuning uchun
    /// bir xil <paramref name="data"/> bilan qayta urinish "Cannot access a closed Stream" beradi. Vaqtinchalik xato va FLOOD_WAIT
    /// domen xatolari sifatida chiqariladi; qayta urinishni chaqiruvchi har safar YANGI oqim yaratib bajaradi (DriveEngine, IndexSync).
    /// </summary>
    public async Task<UploadedDoc> UploadStreamAsync(ChannelRef ch, Stream data, long? length, string fileName,
        string caption, IProgress<long>? progress, CancellationToken ct)
    {
        try
        {
            var work = _client.UploadFileAsync(new ThrottledStream(data, TransferLimits.Upload), fileName,
                (transmitted, total) => { progress?.Report(transmitted); ct.ThrowIfCancellationRequested(); });
            // kutubxona bekor qilishni faqat keyingi qism tugagach payqaydi (sekin tarmoqda o'nlab soniya): biz darhol qaytamiz,
            // fon vazifasi o'zi to'xtaydi (xatosi kuzatiladi, jurnalga tushmaydi)
            var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using (ct.Register(static s => ((TaskCompletionSource)s!).TrySetResult(), cancelled))
            {
                if (await Task.WhenAny(work, cancelled.Task).ConfigureAwait(false) != work)
                {
                    _ = work.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                    ct.ThrowIfCancellationRequested();
                }
            }
            var file = await work.ConfigureAwait(false);
            var msg = await _client.SendMediaAsync(Peer(ch), caption, file, "application/octet-stream").ConfigureAwait(false);
            var doc = (msg.media as MessageMediaDocument)?.document as Document
                ?? throw new InvalidOperationException("Xabarda hujjat topilmadi.");
            return new UploadedDoc(ch, msg.id, ToLoc(doc, ch, msg.id), doc.size);
        }
        catch (RpcException e) { throw Map(e); }
        catch (ObjectDisposedException) { throw new OperationCanceledException("Telegram ulanishi yopildi (dastur chiqmoqda)."); }
        catch (Exception e) when (e is IOException or TimeoutException or System.Net.Sockets.SocketException or WTelegram.WTException)
        { throw new TelegramTransientException(e.Message, e); }
    }

    public async Task<int> ReadBlockAsync(DocLocation loc, long offset, Memory<byte> dest, CancellationToken ct)
    {
        if (offset % Block != 0 || dest.Length > Block) throw new ArgumentException("Blok 1 MiB ga tekislangan bo'lishi shart.");
        return await _policy.ExecuteAsync(async () =>
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    InputFileLocationBase input = loc.PhotoSize is { } ps
                        ? new InputPhotoFileLocation { id = loc.DocumentId, access_hash = loc.AccessHash, file_reference = loc.FileReference, thumb_size = ps }
                        : new InputDocumentFileLocation { id = loc.DocumentId, access_hash = loc.AccessHash, file_reference = loc.FileReference, thumb_size = "" };
                    // MUHIM: Telegram limit 4096 ga karrali bo'lishini talab qiladi (aks holda LIMIT_INVALID). Oxirgi (to'liq bo'lmagan) blok va kichik
                    // fayllar (masalan indeks, 2.6 KB) uchun ham har doim to'liq 1 MiB so'raymiz; server fayl oxirigacha qaytaradi.
                    await TransferLimits.Download.WaitAsync(Block, ct).ConfigureAwait(false);
                    var res = await _client.Upload_GetFile(input, offset, RequestLimit).ConfigureAwait(false);
                    if (res is not Upload_File f) throw new NotSupportedException("CDN javoblari qo'llab-quvvatlanmaydi.");
                    f.bytes.AsSpan(0, Math.Min(f.bytes.Length, dest.Length)).CopyTo(dest.Span);
                    return Math.Min(f.bytes.Length, dest.Length);
                }
                catch (RpcException e) when (e.Message.StartsWith("FILE_REFERENCE_") && attempt == 0)
                {
                    loc = await RefreshAsync(loc).ConfigureAwait(false); // xabarni qayta olib, yangi file_reference
                }
                catch (RpcException e) { throw Map(e); }
            }
        }, ForegroundFloodLimit, ct).ConfigureAwait(false);
    }

    /// <summary>Fayl o'qishda shundan uzun FLOOD_WAIT kutilmaydi: o'qish xato bilan tugaydi (Explorer qotib qolmaydi). Fon vazifalari o'z siyosati bilan kutadi.</summary>
    internal static readonly TimeSpan ForegroundFloodLimit = TimeSpan.FromSeconds(60);

    private async Task<DocLocation> RefreshAsync(DocLocation loc)
    {
        var msgs = await _client.Channels_GetMessages(InChannel(loc.Channel), loc.MessageId).ConfigureAwait(false);
        var m = msgs.Messages.OfType<Message>().FirstOrDefault()
            ?? throw new FileNotFoundException("Xabar o'chirilgan.");
        if (m.media is MessageMediaPhoto { photo: Photo ph } && PickPhotoSize(ph) is { } pz)
            return ToPhotoLoc(ph, pz, loc.Channel, m.id);
        var doc = (m.media as MessageMediaDocument)?.document as Document
            ?? throw new FileNotFoundException("Xabarda hujjat yo'q.");
        return ToLoc(doc, loc.Channel, m.id);
    }

    public async IAsyncEnumerable<ChannelMessage> ReadHistoryAsync(ChannelRef ch, int minId,
        [EnumeratorCancellation] CancellationToken ct)
    {
        int offsetId = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = await _policy.ExecuteAsync(async () =>
            {
                try { return await _client.Messages_GetHistory(Peer(ch), offset_id: offsetId, limit: 100, min_id: minId).ConfigureAwait(false); }
                catch (RpcException e) { throw Map(e); }
            }, ct).ConfigureAwait(false);
            var batch = page.Messages.OfType<Message>().ToList();
            if (batch.Count == 0) yield break;
            foreach (var m in batch)
            {
                var doc = (m.media as MessageMediaDocument)?.document as Document;
                var name = doc?.attributes.OfType<DocumentAttributeFilename>().FirstOrDefault()?.file_name;
                DocLocation? loc = doc is null ? null : ToLoc(doc, ch, m.id);
                if (doc is null && m.media is MessageMediaPhoto { photo: Photo ph } && PickPhotoSize(ph) is { } pz)
                { loc = ToPhotoLoc(ph, pz, ch, m.id); name = $"photo_{m.id}.jpg"; } // forward qilingan rasm
                yield return new ChannelMessage(m.id, m.Date, m.message, loc, name);
            }
            offsetId = batch.Min(m => m.id);
            if (batch.Count < 100) yield break;
        }
    }

    public Task DeleteMessagesAsync(ChannelRef ch, IReadOnlyList<int> ids, CancellationToken ct) =>
        _policy.ExecuteAsync(async () =>
        {
            try { await _client.DeleteMessages(Peer(ch), ids.ToArray()).ConfigureAwait(false); }
            catch (RpcException e) { throw Map(e); }
        }, ct);

    public async Task<IReadOnlySet<int>> GetExistingMessageIdsAsync(ChannelRef ch, IReadOnlyList<int> ids, CancellationToken ct)
    {
        var found = new HashSet<int>();
        for (int i = 0; i < ids.Count; i += 100) // Telegram: bir so'rovda ko'pi bilan 100 ta
        {
            var chunkIds = ids.Skip(i).Take(100).ToList();
            // id <= 0 haqiqiy xabar bo'la olmaydi (so'rovni butunlay buzadi): tekshirib bo'lmaydi — "mavjud" deb hisoblaymiz (xavfsiz tomon)
            foreach (var bad in chunkIds.Where(x => x <= 0)) found.Add(bad);
            chunkIds = chunkIds.Where(x => x > 0).ToList();
            if (chunkIds.Count == 0) continue;
            try { await QueryExistingAsync(ch, chunkIds, found, ct).ConfigureAwait(false); }
            catch (RpcException e) when (e.Message == "MESSAGE_ID_INVALID")
            {
                // paketdagi bitta ID rad etildi: bittalab tekshiramiz; rad etilgan ID kanalda mavjud emas deb hisoblanadi
                foreach (var id in chunkIds)
                    try { await QueryExistingAsync(ch, [id], found, ct).ConfigureAwait(false); }
                    catch (RpcException e2) when (e2.Message == "MESSAGE_ID_INVALID") { /* yo'q */ }
            }
        }
        return found;
    }

    private async Task QueryExistingAsync(ChannelRef ch, List<int> ids, HashSet<int> found, CancellationToken ct)
    {
        var batch = ids.Select(id => (InputMessage)new InputMessageID { id = id }).ToArray();
        var res = await _policy.ExecuteAsync(async () =>
        {
            try { return await _client.Channels_GetMessages(InChannel(ch), batch).ConfigureAwait(false); }
            catch (RpcException e) when (e.Message != "MESSAGE_ID_INVALID") { throw Map(e, nameof(GetExistingMessageIdsAsync)); }
        }, ct).ConfigureAwait(false);
        foreach (var m in res.Messages.OfType<Message>()) found.Add(m.id); // MessageEmpty = o'chirilgan
    }

    public Task PinAsync(ChannelRef ch, int messageId, CancellationToken ct) =>
        _policy.ExecuteAsync(async () =>
        {
            try { await _client.Messages_UpdatePinnedMessage(Peer(ch), messageId, silent: true).ConfigureAwait(false); }
            catch (RpcException e) { throw Map(e); }
        }, ct);

    // ---------- yordamchilar ----------
    private InputPeerChannel Peer(ChannelRef c) => new(c.Id, c.AccessHash);
    private static InputChannel InChannel(ChannelRef c) => new(c.Id, c.AccessHash);

    /// <summary>Rasmning eng katta yuklab olinadigan o'lchami (turi va bayt hajmi). Faqat kichik "stripped" ko'rinishi bo'lsa null.</summary>
    internal static (string Type, long Size)? PickPhotoSize(Photo p)
    {
        (string, long)? best = null;
        foreach (var s in p.sizes ?? [])
        {
            (string, long)? c = s switch
            {
                PhotoSizeProgressive pp when pp.sizes is { Length: > 0 } => (pp.type, pp.sizes[^1]),
                PhotoSize ps => (ps.type, ps.size),
                _ => null, // PhotoCachedSize/PhotoStrippedSize — yuklab olinmaydi
            };
            if (c is { } cc && cc.Item2 > 0 && (best is null || cc.Item2 > best.Value.Item2)) best = c;
        }
        return best;
    }

    private static DocLocation ToPhotoLoc(Photo p, (string Type, long Size) sz, ChannelRef ch, int msgId) =>
        new(p.id, p.access_hash, p.file_reference, p.dc_id, sz.Size, ch, msgId, sz.Type);

    private static DocLocation ToLoc(Document d, ChannelRef ch, int msgId) =>
        new(d.id, d.access_hash, d.file_reference, d.dc_id, d.size, ch, msgId);

    /// <summary>RPC xatolarini domen xatolariga aylantiradi (FLOOD_WAIT va vaqtinchalik xatolar siyosat tomonidan qayta ishlanadi).</summary>
    internal static Exception Map(RpcException e, [System.Runtime.CompilerServices.CallerMemberName] string? op = null)
    {
        if (e.Message.StartsWith("FLOOD_WAIT") || e.Message.StartsWith("FLOOD_PREMIUM_WAIT") || e.Message.StartsWith("SLOWMODE_WAIT"))
            return new TelegramFloodException(Math.Max(e.X, 1), op);
        if (e.Code >= 500 || e.Message is "TIMEOUT" or "RPC_CALL_FAIL" or "RPC_MCGET_FAIL")
            return new TelegramTransientException(e.Message, e);
        return e;
    }

    public async ValueTask DisposeAsync() => _client.Dispose();
}
