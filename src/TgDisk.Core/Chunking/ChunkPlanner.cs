namespace TgDisk.Core.Chunking;

public readonly record struct ChunkSpan(int Index, long Offset, long Length);

/// <summary>Faylni Telegram xabarlariga mos bo'laklarga bo'ladi va ofsetlarni xaritalaydi.</summary>
public static class ChunkPlanner
{
    public const long MiB = 1024 * 1024;
    /// <summary>Telegram upload.getFile bloki.</summary>
    public const long BlockSize = MiB;
    public const long MinChunk = 256 * MiB;
    public const long DefaultChunk = 1024 * MiB;
    public const long MaxChunkFree = 2000 * MiB;       // 2 097 152 000 baytdan kichik
    public const long MaxChunkPremium = 3900 * MiB;    // 4 194 304 000 baytdan kichik

    /// <summary>Bo'lak o'lchamini [MinChunk, max] ga siqib, 1 MiB ga karrali qiladi.</summary>
    public static long NormalizeChunkSize(long requested, bool premium = false)
    {
        long max = premium ? MaxChunkPremium : MaxChunkFree;
        long v = Math.Clamp(requested, MinChunk, max);
        return v / MiB * MiB;
    }

    public static IReadOnlyList<ChunkSpan> Plan(long fileSize, long chunkSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fileSize);
        if (chunkSize <= 0 || chunkSize % MiB != 0)
            throw new ArgumentException("Bo'lak o'lchami 1 MiB ga karrali bo'lishi shart.", nameof(chunkSize));
        if (fileSize == 0) return [new ChunkSpan(0, 0, 0)];
        var list = new List<ChunkSpan>((int)((fileSize + chunkSize - 1) / chunkSize));
        int i = 0;
        for (long off = 0; off < fileSize; off += chunkSize)
            list.Add(new ChunkSpan(i++, off, Math.Min(chunkSize, fileSize - off)));
        return list;
    }

    /// <summary>Tekislash talab qilmaydigan reja (shifrlangan fayllar: bo'lak = butun segmentlar soni × ochiq matn segmenti).</summary>
    public static IReadOnlyList<ChunkSpan> PlanRaw(long fileSize, long chunkSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fileSize);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(chunkSize);
        if (fileSize == 0) return [new ChunkSpan(0, 0, 0)];
        var list = new List<ChunkSpan>();
        int i = 0;
        for (long off = 0; off < fileSize; off += chunkSize)
            list.Add(new ChunkSpan(i++, off, Math.Min(chunkSize, fileSize - off)));
        return list;
    }

    /// <summary>Fayl ofsetini (bo'lak indeksi, bo'lak ichidagi ofset) ga aylantiradi.</summary>
    public static (int ChunkIndex, long OffsetInChunk) Locate(long fileOffset, long chunkSize)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(fileOffset);
        return ((int)(fileOffset / chunkSize), fileOffset % chunkSize);
    }

    /// <summary>1 MiB ga tekislangan o'qish bloklari: (blok boshi, uzunligi).</summary>
    public static IEnumerable<(long BlockStart, int Length)> AlignedBlocks(long offset, long length, long chunkLength)
    {
        if (length <= 0 || offset >= chunkLength) yield break;
        long end = Math.Min(offset + length, chunkLength);
        for (long b = offset / BlockSize * BlockSize; b < end; b += BlockSize)
            yield return (b, (int)Math.Min(BlockSize, chunkLength - b));
    }
}
