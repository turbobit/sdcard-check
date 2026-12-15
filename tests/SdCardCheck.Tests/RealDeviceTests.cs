using SdCardCheck.Core.Benchmark;
using Xunit.Abstractions;

namespace SdCardCheck.Tests;

/// <summary>
/// 실제 카드에서 돌리는 수동 확인용 테스트. 환경변수 SDCHECK_REAL_DRIVE(예: "E:")가 있을 때만 실행된다.
/// 빈 공간에 임시 파일만 쓰며 기존 데이터는 건드리지 않는다.
/// </summary>
public class RealDeviceTests(ITestOutputHelper output)
{
    private static string? Drive => Environment.GetEnvironmentVariable("SDCHECK_REAL_DRIVE");

    [Fact]
    public async Task 실제_카드_속도측정()
    {
        if (Drive is null) return;
        var r = await BenchmarkRunner.RunAsync(Drive + "\\", new BenchmarkOptions(TestFileBytes: 128 << 20, RandSeconds: 3),
            null, CancellationToken.None);
        output.WriteLine($"REAL {Drive} seqW {r.SeqWriteMBps:0.0} (min {r.SeqWriteMinMBps:0.0}) seqR {r.SeqReadMBps:0.0} MB/s, " +
                         $"randW {r.RandWriteIops:0} randR {r.RandReadIops:0} IOPS → {SpeedClass.Summary(r)}");
        Assert.False(File.Exists(Path.Combine(Drive + "\\", BenchmarkRunner.TempFileName)));
    }
}
