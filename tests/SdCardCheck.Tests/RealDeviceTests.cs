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

    [Fact]
    public async Task 실제_카드_용량검증_64MB()
    {
        if (Drive is null) return;
        var r = await SdCardCheck.Core.Health.CapacityVerifier.RunAsync(Drive + "\\", 64 << 20, false, null, CancellationToken.None);
        output.WriteLine($"REAL verify written {r.BytesWritten} verified {r.BytesVerified} mismatch {r.MismatchBytes} W {r.WriteMBps:0.0} R {r.ReadMBps:0.0} err {r.WriteError}");
        Assert.True(r.Ok);
        Assert.Empty(Directory.GetFiles(Drive + "\\", "sdcheck_*.h2w"));
    }

    [Fact]
    public void 실제_카드_원시_읽기()
    {
        if (Drive is null) return;
        try
        {
            using var dev = SdCardCheck.Core.IO.RawDevice.OpenVolume(Drive, write: false);
            var buf = new byte[4096];
            int n = dev.Read(0, buf);
            var odd = new byte[100];
            int m = dev.Read(3, odd);
            output.WriteLine($"REAL raw length {dev.Length} sector {dev.SectorSize} read {n} sig {buf[510]:X2}{buf[511]:X2} oem {System.Text.Encoding.ASCII.GetString(buf, 3, 8)} unaligned {m} {System.Text.Encoding.ASCII.GetString(odd, 0, 8)}");
        }
        catch (UnauthorizedAccessException ex)
        {
            output.WriteLine("REAL raw 접근 거부(관리자 필요): " + ex.Message);
        }
    }

    [Fact]
    public void 실제_카드_읽기전용_복구_점검()
    {
        if (Drive is null) return;
        using var dev = SdCardCheck.Core.IO.RawDevice.OpenVolume(Drive, write: false);
        var boot = SdCardCheck.Core.Recovery.BootSectorRepair.Inspect(dev, 0);
        output.WriteLine($"REAL boot {boot.State} {boot.FileSystem} partOffset {dev.PartitionOffset}");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var deleted = boot.FileSystem == "exFAT"
            ? SdCardCheck.Core.Recovery.ExFatDeletedScanner.Scan(dev, 0, CancellationToken.None)
            : SdCardCheck.Core.Recovery.FatDeletedScanner.Scan(dev, 0, CancellationToken.None);
        output.WriteLine($"REAL deleted {deleted.Count} ({deleted.Count(d => d.LikelyRecoverable)} recoverable) in {sw.ElapsedMilliseconds} ms");
        foreach (var d in deleted.Take(5))
            output.WriteLine($"REAL   size {d.Size} ok {d.LikelyRecoverable} ext {Path.GetExtension(d.Name)} time {d.Modified}");
        Assert.Equal(SdCardCheck.Core.Recovery.BootState.정상, boot.State);
    }
}