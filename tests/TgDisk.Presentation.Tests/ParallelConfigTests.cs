using TgDisk.Presentation;

namespace TgDisk.Presentation.Tests;

public class ParallelConfigTests
{
    [Fact] public void Default_is_eight() => Assert.Equal(8, new AppConfig().Normalize().ParallelTransfers);

    [Theory]
    [InlineData(0, 1)]
    [InlineData(5, 5)]
    [InlineData(99, 10)]
    public void Parallel_is_clamped(int input, int expected) =>
        Assert.Equal(expected, (new AppConfig { ParallelTransfers = input }).Normalize().ParallelTransfers);
}
