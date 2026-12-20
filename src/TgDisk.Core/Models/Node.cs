namespace TgDisk.Core.Models;

public enum NodeKind { File = 0, Folder = 1 }

public sealed record Chunk(
    int Index, long Offset, long Length, long ChannelId, int MessageId,
    long DocumentId, long AccessHash, byte[] FileReference, int DcId,
    /// <summary>null — oddiy hujjat. Berilsa — Telegram RASMI (xabarda MessageMediaPhoto) va bu uning yuklab olinadigan o'lcham turi ("y", "x" ...).</summary>
    string? PhotoSize = null);

public sealed record FileVersion(
    int Version, string Sha256, bool Encrypted, byte[]? WrappedFileKey,
    IReadOnlyList<Chunk> Chunks,
    /// <summary>Shifrlangan versiya uchun 4 baytli nonce prefiksi (fayl kaliti masterKey'dan HKDF bilan hosil qilinadi).</summary>
    byte[]? NoncePrefix = null);

/// <summary>Fayl/papka tuguni. Tugunlar ID orqali bog'langan, shuning uchun rename/move faqat Name/ParentId'ni o'zgartiradi.</summary>
public sealed record Node(
    Guid Id, Guid ParentId, string Name, NodeKind Kind,
    long Size, DateTimeOffset Created, DateTimeOffset Modified,
    FileAttributes Attributes, long? ChannelId,
    FileVersion? Current, bool Deleted, Hlc Clock,
    /// <summary>"Papka = kanal": papka o'z kanalida saqlansa, kanal nomi (ChannelId bilan birga). Boshqa qurilma nom bo'yicha kanalni topadi.</summary>
    string? ChannelTitle = null)
{
    public static readonly Guid RootId = Guid.Empty;
}
