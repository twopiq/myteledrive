namespace TgDisk.Engine;

public enum UploadItemState { Waiting, Uploading, Paused }

/// <summary>Yuklash navbatidagi bitta fayl (UI uchun). <see cref="Fraction"/> faqat yuklanayotgan fayl uchun 0..1.</summary>
public sealed record UploadQueueItem(Guid Id, string Name, long Size, UploadItemState State, double Fraction);

/// <summary>Savatdagi fayl.</summary>
public sealed record TrashItem(Guid Id, string Name, long Size, DateTimeOffset? DeletedAt, DateTimeOffset? ExpiresAt, int Versions);

/// <summary>Faylning saqlangan oldingi versiyasi.</summary>
public sealed record VersionItem(int Version, long Size, DateTimeOffset? At);
