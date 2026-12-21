namespace TgDisk.Engine;

public enum UploadItemState { Waiting, Uploading, Paused }

/// <summary>Yuklash navbatidagi bitta fayl (UI uchun). <see cref="Fraction"/> faqat yuklanayotgan fayl uchun 0..1.</summary>
public sealed record UploadQueueItem(Guid Id, string Name, long Size, UploadItemState State, double Fraction);
