using TgDisk.Core.Chunking;

namespace TgDisk.Core.Tests;

public class ChunkPlannerTests
{
    private const long MiB = ChunkPlanner.MiB;

    [Fact]
    public void Plan_SplitsFileAndCoversEveryByte()
    {
        long size = 5L * 1024 * MiB + 123;
        var plan = ChunkPlanner.Plan(size, 1024 * MiB);
        Assert.Equal(6, plan.Count);
        Assert.Equal(size, plan.Sum(c => c.Length));
        for (int i = 1; i < plan.Count; i++) Assert.Equal(plan[i - 1].Offset + plan[i - 1].Length, plan[i].Offset);
        Assert.Equal(123, plan[^1].Length);
    }

    [Fact]
    public void Plan_EmptyFile_HasOneEmptyChunk() => Assert.Single(ChunkPlanner.Plan(0, 1024 * MiB));

    [Fact]
    public void Plan_RejectsUnalignedChunkSize() =>
        Assert.Throws<ArgumentException>(() => ChunkPlanner.Plan(10, 1000));

    [Theory]
    [InlineData(0, false, 256)]
    [InlineData(5000, false, 2000)]
    [InlineData(5000, true, 3900)]
    [InlineData(1024, false, 1024)]
    public void NormalizeChunkSize_Clamps(long requestedMiB, bool premium, long expectedMiB) =>
        Assert.Equal(expectedMiB * MiB, ChunkPlanner.NormalizeChunkSize(requestedMiB * MiB, premium));

    [Fact]
    public void MaxChunks_FitTelegramPartLimits()
    {
        Assert.True(ChunkPlanner.MaxChunkFree <= 4000L * 512 * 1024);
        Assert.True(ChunkPlanner.MaxChunkPremium <= 8000L * 512 * 1024);
    }

    [Fact]
    public void Locate_MapsOffset()
    {
        var (idx, off) = ChunkPlanner.Locate(2500 * MiB + 7, 1024 * MiB);
        Assert.Equal(2, idx);
        Assert.Equal(452 * MiB + 7, off);
    }

    [Fact]
    public void AlignedBlocks_AreMiBAlignedAndCoverRange()
    {
        var blocks = ChunkPlanner.AlignedBlocks(MiB + 10, 2 * MiB, 10 * MiB).ToList();
        Assert.Equal([MiB, 2 * MiB, 3 * MiB], blocks.Select(b => b.BlockStart));
        Assert.All(blocks, b => Assert.Equal(0, b.BlockStart % MiB));
    }

    [Fact]
    public void AlignedBlocks_LastBlockIsTruncatedToChunkEnd()
    {
        var last = ChunkPlanner.AlignedBlocks(0, 100 * MiB, MiB + 5).Last();
        Assert.Equal((MiB, 5), last);
    }
}
