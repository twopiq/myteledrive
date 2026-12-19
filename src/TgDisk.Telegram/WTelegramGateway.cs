using System.Runtime.CompilerServices;
using TL;
using WTelegram;

namespace TgDisk.Telegram;

public sealed record TelegramCredentials(int ApiId, string ApiHash);

/// <summary>WTelegramClient asosidagi gateway. Sessiya biz bergan Stream'da saqlanadi (vault tomonidan shifrlanadi).</summary>
public sealed class WTelegramGateway : ITelegramGateway
{
    private const int Block = 1024 * 1024;

    private readonly Client _client;
    private readonly FloodPolicy _policy;
    private readonly Dictionary<long, Channel> _channelCache = new();
    private User? _me;
    private string? _phone;

    public WTelegramGateway(TelegramCredentials creds, Stream sessionStore, FloodPolicy? policy = null, int parallelTransfers = 4)
    {
        _policy = policy ?? new FloodPolicy();
        _client = new Client(what => what switch
        {
            "api_id" => creds.ApiId.ToString(),
            "api_hash" => creds.ApiHash,
            "phone_number" => _phone,
            _ => null,
        }, sessionStore)
        { ParallelTransfers = Math.Clamp(parallelTransfers, 1, 4) }; // R1: parallel ulanishlar ≤4
    }

    public bool IsPremium => _me?.flags.HasFlag(User.Flags.premium) == true;

    public async Task<AuthState> BeginLoginAsync(string phone, CancellationToken ct)
    {
        _phone = phone;
        return await StepAsync(phone).ConfigureAwait(false);
    }

    public Task<AuthState> SubmitLoginAsync(string value, CancellationToken ct) => StepAsync(value);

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

    public async Task<UploadedDoc> UploadStreamAsync(ChannelRef ch, Stream data, long? length, string fileName,
        string caption, IProgress<long>? progress, CancellationToken ct) =>
        await _policy.ExecuteAsync(async () =>
        {
            try
            {
                var file = await _client.UploadFileAsync(data, fileName,
                    (transmitted, total) => { progress?.Report(transmitted); ct.ThrowIfCancellationRequested(); })
                    .ConfigureAwait(false);
                var msg = await _client.SendMediaAsync(Peer(ch), caption, file, "application/octet-stream").ConfigureAwait(false);
                var doc = (msg.media as MessageMediaDocument)?.document as Document
                    ?? throw new InvalidOperationException("Xabarda hujjat topilmadi.");
                return new UploadedDoc(ch, msg.id, ToLoc(doc, ch, msg.id), doc.size);
            }
            catch (RpcException e) { throw Map(e); }
        }, ct).ConfigureAwait(false);

    public async Task<int> ReadBlockAsync(DocLocation loc, long offset, Memory<byte> dest, CancellationToken ct)
    {
        if (offset % Block != 0 || dest.Length > Block) throw new ArgumentException("Blok 1 MiB ga tekislangan bo'lishi shart.");
        return await _policy.ExecuteAsync(async () =>
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    var input = new InputDocumentFileLocation
                    { id = loc.DocumentId, access_hash = loc.AccessHash, file_reference = loc.FileReference, thumb_size = "" };
                    var res = await _client.Upload_GetFile(input, offset, dest.Length).ConfigureAwait(false);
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
        }, ct).ConfigureAwait(false);
    }

    private async Task<DocLocation> RefreshAsync(DocLocation loc)
    {
        var msgs = await _client.Channels_GetMessages(InChannel(loc.Channel), loc.MessageId).ConfigureAwait(false);
        var m = msgs.Messages.OfType<Message>().FirstOrDefault()
            ?? throw new FileNotFoundException("Xabar o'chirilgan.");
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
                yield return new ChannelMessage(m.id, m.Date, m.message, doc is null ? null : ToLoc(doc, ch, m.id), name);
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

    public Task PinAsync(ChannelRef ch, int messageId, CancellationToken ct) =>
        _policy.ExecuteAsync(async () =>
        {
            try { await _client.Messages_UpdatePinnedMessage(Peer(ch), messageId, silent: true).ConfigureAwait(false); }
            catch (RpcException e) { throw Map(e); }
        }, ct);

    // ---------- yordamchilar ----------
    private InputPeerChannel Peer(ChannelRef c) => new(c.Id, c.AccessHash);
    private static InputChannel InChannel(ChannelRef c) => new(c.Id, c.AccessHash);

    private static DocLocation ToLoc(Document d, ChannelRef ch, int msgId) =>
        new(d.id, d.access_hash, d.file_reference, d.dc_id, d.size, ch, msgId);

    /// <summary>RPC xatolarini domen xatolariga aylantiradi (FLOOD_WAIT va vaqtinchalik xatolar siyosat tomonidan qayta ishlanadi).</summary>
    internal static Exception Map(RpcException e)
    {
        if (e.Message.StartsWith("FLOOD_WAIT") || e.Message.StartsWith("FLOOD_PREMIUM_WAIT") || e.Message.StartsWith("SLOWMODE_WAIT"))
            return new TelegramFloodException(Math.Max(e.X, 1));
        if (e.Code >= 500 || e.Message is "TIMEOUT" or "RPC_CALL_FAIL" or "RPC_MCGET_FAIL")
            return new TelegramTransientException(e.Message, e);
        return e;
    }

    public async ValueTask DisposeAsync() => _client.Dispose();
}
