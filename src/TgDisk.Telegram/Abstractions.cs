namespace TgDisk.Telegram;

public enum AuthState { NeedPhone, NeedCode, NeedPassword, LoggedIn, WaitingForQr }

/// <summary>QR bilan kirish qadami: WaitingForQr bo'lsa Url (tg://login?token=…) QR sifatida ko'rsatiladi va ExpiresAt gacha amal qiladi.</summary>
public sealed record QrLoginStatus(AuthState State, string? Url, DateTimeOffset? ExpiresAt);

public sealed record ChannelRef(long Id, long AccessHash, string Title);

/// <summary>Hujjatni o'qish uchun kerakli ma'lumot. MessageId/Channel — file_reference eskirganda xabarni qayta olish uchun.</summary>
public sealed record DocLocation(long DocumentId, long AccessHash, byte[] FileReference, int DcId, long Size,
    ChannelRef Channel, int MessageId,
    /// <summary>null — hujjat; berilsa — rasm (InputPhotoFileLocation) va uning o'lcham turi.</summary>
    string? PhotoSize = null);

public sealed record UploadedDoc(ChannelRef Channel, int MessageId, DocLocation Location, long Size);

public sealed record ChannelMessage(int Id, DateTimeOffset Date, string? Caption, DocLocation? Document, string? FileName);

/// <summary>Telegram bilan ishlash qatlami. Dvigatel faqat shu interfeysni biladi (WTelegramClient/TDLib almashtirilishi mumkin).</summary>
public interface ITelegramGateway : IAsyncDisposable
{
    bool IsPremium { get; }

    /// <summary>Telefon raqami bilan kirishni boshlaydi. Sessiya mavjud bo'lsa LoggedIn qaytadi.</summary>
    Task<AuthState> BeginLoginAsync(string phone, CancellationToken ct);
    /// <summary>Kod yoki 2FA parolini yuboradi; keyingi talab qilingan holatni qaytaradi.</summary>
    Task<AuthState> SubmitLoginAsync(string value, CancellationToken ct);

    /// <summary>
    /// QR bilan kirish: har chaqiruv joriy tokenni (yoki yangisini) qaytaradi yoki skanerlangan bo'lsa LoggedIn / NeedPassword (2FA; parol SubmitLoginAsync bilan).
    /// UI buni ~2 soniyada bir marta chaqiradi.
    /// </summary>
    Task<QrLoginStatus> QrLoginStepAsync(CancellationToken ct);

    /// <summary>Shu nomli shaxsiy kanalni topadi yoki yaratadi.</summary>
    Task<ChannelRef> EnsureChannelAsync(string title, CancellationToken ct);
    /// <summary>Foydalanuvchi o'zi egasi bo'lgan barcha broadcast kanallar (yaratmaydi).</summary>
    Task<IReadOnlyList<ChannelRef>> ListOwnChannelsAsync(CancellationToken ct);
    /// <summary>Kanal nomini o'zgartiradi (Telegram'da ham o'zgaradi). Yangi ChannelRef qaytadi.</summary>
    Task<ChannelRef> RenameChannelAsync(ChannelRef channel, string newTitle, CancellationToken ct);

    /// <param name="length">Noma'lum bo'lsa null (oqimli yuklash).</param>
    Task<UploadedDoc> UploadStreamAsync(ChannelRef channel, Stream data, long? length, string fileName,
        string caption, IProgress<long>? progress, CancellationToken ct);

    /// <summary>1 MiB ga tekislangan blokni o'qiydi (offset % 1 MiB == 0). Qaytgan qiymat — o'qilgan baytlar soni.
    /// FILE_REFERENCE_EXPIRED bo'lsa gateway ichida xabarni qayta olib, urinishni takrorlaydi.</summary>
    Task<int> ReadBlockAsync(DocLocation location, long offset, Memory<byte> destination, CancellationToken ct);

    IAsyncEnumerable<ChannelMessage> ReadHistoryAsync(ChannelRef channel, int minId, CancellationToken ct);
    Task DeleteMessagesAsync(ChannelRef channel, IReadOnlyList<int> messageIds, CancellationToken ct);
    /// <summary>Berilgan xabar ID'laridan kanalda HALI MAVJUDLARINI qaytaradi (o'chirilganlari yo'q). Xato bo'lsa istisno — hech qachon "yo'q" deb taxmin qilinmaydi.</summary>
    Task<IReadOnlySet<int>> GetExistingMessageIdsAsync(ChannelRef channel, IReadOnlyList<int> messageIds, CancellationToken ct);
    Task PinAsync(ChannelRef channel, int messageId, CancellationToken ct);
}

/// <summary>Telegram FLOOD_WAIT_X (X soniya kutish shart).</summary>
public sealed class TelegramFloodException(int seconds, string? operation = null) : Exception($"FLOOD_WAIT_{seconds}")
{
    public int Seconds { get; } = seconds;
    /// <summary>Qaysi operatsiya (gateway metodi) FLOOD_WAIT oldi — diagnostika uchun.</summary>
    public string? Operation { get; } = operation;
}

/// <summary>Vaqtinchalik tarmoq/server xatosi — qayta urinish mumkin.</summary>
public sealed class TelegramTransientException(string message, Exception? inner = null) : Exception(message, inner);
