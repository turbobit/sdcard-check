using SdCardCheck.Core.Benchmark;

namespace SdCardCheck.Tests;

public class SpeedClassTests
{
    private static BenchmarkResult R(double minWrite, double randW = 0, double randR = 0) =>
        new(minWrite + 5, minWrite, 80, randW, randR, 1 << 30);

    [Theory]
    [InlineData(1.9, "")]
    [InlineData(2, "C2")]
    [InlineData(6, "C6,V6")]
    [InlineData(9.9, "C6,V6")]
    [InlineData(10, "C10,U1,V10")]
    [InlineData(29.9, "C10,U1,V10")]
    [InlineData(30, "C10,U3,V30")]
    [InlineData(60, "C10,U3,V60")]
    [InlineData(90, "C10,U3,V90")]
    public void 순차쓰기_최소속도로_등급을_정한다(double minWrite, string expected)
    {
        Assert.Equal(expected, string.Join(",", SpeedClass.Classify(R(minWrite))));
    }

    [Theory]
    [InlineData(1500, 500, "A1")]
    [InlineData(1499, 500, null)]
    [InlineData(1500, 499, null)]
    [InlineData(4000, 2000, "A2")]
    [InlineData(4000, 1999, "A1")]
    public void 랜덤_IOPS로_앱_등급을_정한다(double randR, double randW, string? expected)
    {
        var classes = SpeedClass.Classify(R(10, randW, randR));
        Assert.Equal(expected, classes.FirstOrDefault(c => c.StartsWith('A')));
    }

    [Fact]
    public void 순차쓰기가_10_미만이면_앱_등급_없음()
    {
        Assert.DoesNotContain(SpeedClass.Classify(R(9, 5000, 5000)), c => c.StartsWith('A'));
    }
}
