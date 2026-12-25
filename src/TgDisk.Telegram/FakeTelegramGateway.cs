using System.Runtime.CompilerServices;
using System.Security.Cryptography;

namespace TgDisk.Telegram;

/// <summary>Xotiradagi Telegram: testlar uchun. Xatolik/FLOOD_WAIT/file_reference eskirishini taqlid qiladi.</summary>
public sealed class FakeTelegramGateway : ITelegramGateway
{
    public const int Block = 1024 * 1024;

    private sealed class Stored(int id, ChannelRef ch, byte[] data, string caption, string name, long docId)
    {
        public int Id = id; public ChannelRef Channel = ch; public byte[] Data = data;
        public string Caption = caption; public string Name = name; public long DocId = docId;
        public byte[] FileRef = RandomNumberGenerator.GetBytes(8);
        public string? PhotoSize;
        public DateTimeOffset Date = DateTimeOffset.UtcNow;
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, ChannelRef> _channels = new();
    private readonly Dictionary<long, List<Stored>> _messages = new();
    private readonly Dictionary<long, int> _pinned = new();
    private int _nextMsg = 1; private long _nextDoc = 1000, _nextChan = 1;
    private AuthState _auth = AuthState.NeedPhone;

    public bool IsPremium { get; set; }
    public string ExpectedCode { get; set; } = "12345";
    public string? Password2Fa { get; set; }
    public bool SessionExists { get; set; }

    /// <summary>Keyingi N ta chaqiruv FLOOD_WAIT beradi.</summary>
    public int FloodNext { get; set; }
    public int FloodSeconds { get; set; } = 1;
    /// <summary>Keyingi N ta chaqiruv vaqtinchalik xato beradi.</summary>
    public int TransientNext { get; set; }
    /// <summary>Test: har bir yuklash boshida kutiladi (uzoq yuklashni taqlid qilish). ct bekor qilinsa OperationCanceledException.</summary>
    public Func<CancellationToken, Task>? UploadGate { get; set; }
    public int ReadBlockCalls { get; private set; }
    public int FileRefRefreshes { get; private set; }

    private void Inject()
    {
        lock (_gate)
        {
            if (FloodNext > 0) { FloodNext--; throw new TelegramFloodException(FloodSeconds); }
            if (TransientNext > 0) { TransientNext--; throw new TelegramTransientException("tarmoq uzildi"); }
        }
    }

    public Task<AuthState> BeginLoginAsync(string phone, CancellationToken ct)
    {
        _auth = SessionExists ? AuthState.LoggedIn : AuthState.NeedCode;
        return Task.FromResult(_auth);
    }

    /// <summary>Testlar: nechta so'rovdan keyin QR "skanerlangan" bo'ladi (-1 — hech qachon).</summary>
    public int QrScanAfterPolls { get; set; } = 2;
    public int QrTokenLifetimePolls { get; set; } = 100;
    public int QrPolls { get; private set; }

    public Task<QrLoginStatus> QrLoginStepAsync(CancellationToken ct)
    {
        Inject();
        if (_auth == AuthState.LoggedIn) return Task.FromResult(new QrLoginStatus(AuthState.LoggedIn, null, null));
        if (_auth == AuthState.NeedPassword) return Task.FromResult(new QrLoginStatus(AuthState.NeedPassword, null, null));
        QrPolls++;
        if (QrScanAfterPolls >= 0 && QrPolls > QrScanAfterPolls)
        {
            _auth = Password2Fa is null ? AuthState.LoggedIn : AuthState.NeedPassword;
            return Task.FromResult(new QrLoginStatus(_auth, null, null));
        }
        int gen = QrPolls / Math.Max(1, QrTokenLifetimePolls); // token muddati o'tgach yangisi
        return Task.FromResult(new QrLoginStatus(AuthState.WaitingForQr, $"tg://login?token=FAKE{gen}", DateTimeOffset.UtcNow.AddSeconds(30)));
    }

    public Task<AuthState> SubmitLoginAsync(string value, CancellationToken ct)
    {
        switch (_auth)
        {
            case AuthState.NeedCode:
                if (value != ExpectedCode) throw new InvalidOperationException("PHONE_CODE_INVALID");
                _auth = Password2Fa is null ? AuthState.LoggedIn : AuthState.NeedPassword; break;
            case AuthState.NeedPassword:
                if (value != Password2Fa) throw new InvalidOperationException("PASSWORD_HASH_INVALID");
                _auth = AuthState.LoggedIn; break;
            default: throw new InvalidOperationException("Kirish holati noto'g'ri.");
        }
        return Task.FromResult(_auth);
    }

    private void RequireLogin() { if (_auth != AuthState.LoggedIn) throw new InvalidOperationException("AUTH_KEY_UNREGISTERED"); }

    public Task<IReadOnlyList<ChannelRef>> ListOwnChannelsAsync(CancellationToken ct)
    {
        RequireLogin(); Inject();
        lock (_gate) return Task.FromResult<IReadOnlyList<ChannelRef>>(_channels.Values.ToList());
    }

    public Task<ChannelRef> RenameChannelAsync(ChannelRef channel, string newTitle, CancellationToken ct)
    {
        RequireLogin(); Inject();
        lock (_gate)
        {
            var key = _channels.First(kv => kv.Value.Id == channel.Id).Key;
            var renamed = channel with { Title = newTitle };
            _channels.Remove(key); _channels[newTitle] = renamed;
            return Task.FromResult(renamed);
        }
    }

    /// <summary>Test: telefonda yaratilgan kanalni taqlid qiladi (shu nomli kanal Telegram'da allaqachon bor).</summary>
    public ChannelRef AddChannelExternally(string title) => EnsureChannelAsync(title, default).GetAwaiter().GetResult();

    public Task<ChannelRef> EnsureChannelAsync(string title, CancellationToken ct)
    {
        RequireLogin(); Inject();
        lock (_gate)
        {
            if (!_channels.TryGetValue(title, out var c))
            {
                c = new ChannelRef(_nextChan++, 777, title);
                _channels[title] = c; _messages[c.Id] = [];
            }
            return Task.FromResult(c);
        }
    }

    public async Task<UploadedDoc> UploadStreamAsync(ChannelRef channel, Stream data, long? length, string fileName,
        string caption, IProgress<long>? progress, CancellationToken ct)
    {
        RequireLogin();
        if (UploadGate is { } gate) await gate(ct);
        try { Inject(); }
        catch { await data.DisposeAsync(); throw; } // WTelegramClient kabi: xatodan keyin oqim yopiladi
        long max = IsPremium ? 4_194_304_000L : 2_097_152_000L;
        using var ms = new MemoryStream();
        var buf = new byte[512 * 1024]; int n;
        while ((n = await data.ReadAsync(buf, ct)) > 0)
        {
            ms.Write(buf, 0, n); progress?.Report(ms.Length);
            if (ms.Length > max) throw new InvalidOperationException("FILE_PARTS_INVALID");
        }
        if (length is { } l && l != ms.Length) throw new InvalidOperationException("Uzunlik mos kelmadi.");
        lock (_gate)
        {
            var s = new Stored(_nextMsg++, channel, ms.ToArray(), caption, fileName, _nextDoc++);
            _messages[channel.Id].Add(s);
            return new UploadedDoc(channel, s.Id, Loc(s), s.Data.Length);
        }
    }

    private static DocLocation Loc(Stored s) =>
        new(s.DocId, 555, s.FileRef, 2, s.Data.Length, s.Channel, s.Id, s.PhotoSize);

    /// <summary>Test: kanalga telefondan forward qilingan RASM (MessageMediaPhoto) qo'shadi.</summary>
    public int AddForeignPhoto(ChannelRef channel, byte[] data, string caption = "")
    {
        lock (_gate)
        {
            var s = new Stored(_nextMsg++, channel, data, caption, "", _nextDoc++) { PhotoSize = "y" };
            s.Name = $"photo_{s.Id}.jpg";
            _messages[channel.Id].Add(s);
            return s.Id;
        }
    }

    /// <summary>file_reference'ni eskirtiradi (keyingi o'qish uni yangilashi kerak).</summary>
    public void ExpireFileReferences() { lock (_gate) foreach (var l in _messages.Values) foreach (var s in l) s.FileRef = RandomNumberGenerator.GetBytes(8); }

    public Task<int> ReadBlockAsync(DocLocation loc, long offset, Memory<byte> dest, CancellationToken ct)
    {
        RequireLogin(); Inject();
        if (offset % Block != 0) throw new ArgumentException("OFFSET_INVALID: offset 1 MiB ga tekislanmagan.");
        if (dest.Length > Block) throw new ArgumentException("LIMIT_INVALID");
        lock (_gate)
        {
            ReadBlockCalls++;
            var s = _messages[loc.Channel.Id].FirstOrDefault(m => m.Id == loc.MessageId)
                ?? throw new FileNotFoundException("MESSAGE_ID_INVALID");
            if (s.PhotoSize != loc.PhotoSize) throw new InvalidOperationException("LOCATION_INVALID: rasm/hujjat turi mos emas.");
            if (!s.FileRef.AsSpan().SequenceEqual(loc.FileReference))
            {
                FileRefRefreshes++; loc = Loc(s); // gateway xabarni qayta olib, yangi file_reference bilan takrorlaydi
            }
            if (offset >= s.Data.Length) return Task.FromResult(0);
            int n = (int)Math.Min(Math.Min(dest.Length, Block), s.Data.Length - offset);
            s.Data.AsMemory((int)offset, n).CopyTo(dest);
            return Task.FromResult(n);
        }
    }

    public async IAsyncEnumerable<ChannelMessage> ReadHistoryAsync(ChannelRef channel, int minId,
        [EnumeratorCancellation] CancellationToken ct)
    {
        RequireLogin(); Inject();
        List<Stored> snap;
        lock (_gate) snap = _messages[channel.Id].Where(m => m.Id > minId).OrderBy(m => m.Id).ToList();
        foreach (var s in snap) { ct.ThrowIfCancellationRequested(); await Task.Yield(); yield return new ChannelMessage(s.Id, s.Date, s.Caption, Loc(s), s.Name); }
    }

    public Task DeleteMessagesAsync(ChannelRef channel, IReadOnlyList<int> ids, CancellationToken ct)
    {
        RequireLogin(); Inject();
        lock (_gate) _messages[channel.Id].RemoveAll(m => ids.Contains(m.Id));
        return Task.CompletedTask;
    }

    public Task<IReadOnlySet<int>> GetExistingMessageIdsAsync(ChannelRef channel, IReadOnlyList<int> ids, CancellationToken ct)
    {
        RequireLogin(); Inject();
        lock (_gate) return Task.FromResult<IReadOnlySet<int>>(_messages[channel.Id].Where(m => ids.Contains(m.Id)).Select(m => m.Id).ToHashSet());
    }

    public Task PinAsync(ChannelRef channel, int messageId, CancellationToken ct)
    {
        RequireLogin(); Inject();
        lock (_gate) _pinned[channel.Id] = messageId;
        return Task.CompletedTask;
    }

    public int? PinnedMessage(ChannelRef channel) { lock (_gate) return _pinned.TryGetValue(channel.Id, out var m) ? m : null; }
    public byte[]? RawData(ChannelRef ch, int id) { lock (_gate) return _messages[ch.Id].FirstOrDefault(m => m.Id == id)?.Data; }
    public void Corrupt(ChannelRef ch, int id, int index) { lock (_gate) _messages[ch.Id].First(m => m.Id == id).Data[index] ^= 1; }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
