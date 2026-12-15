using System.Diagnostics;
using SdCardCheck.Core.Benchmark;
using SdCardCheck.Core.IO;

namespace SdCardCheck.Core.Health;

/// <param name="SlowBlocks">평균의 1/5보다 느리게 읽힌 블록 수(약해진 셀의 신호).</param>
public record ScanResult(long BytesScanned, int ErrorBlocks, int SlowBlocks, IReadOnlyList<long> ErrorOffsets,
    double AvgMBps);

/// <summary>장치 전체를 읽기만 하면서 읽기 오류와 느린 구간을 찾는다. 데이터는 바꾸지 않는다.</summary>
public static class SurfaceScanner
{
    private const int Block = 1 << 20;
    private const int MaxRecordedOffsets = 200;

    public static Task<ScanResult> RunAsync(IBlockDevice dev, IProgress<OpProgress>? progress, CancellationToken ct) =>
        Task.Run(() => Run(dev, progress, ct), ct);

    private static ScanResult Run(IBlockDevice dev, IProgress<OpProgress>? progress, CancellationToken ct)
    {
        using var buf = new AlignedBuffer(Block);
        long length = dev.Length;
        long scanned = 0;
        int errors = 0, slow = 0, goodBlocks = 0;
        double goodSeconds = 0;
        var offsets = new List<long>();
        var total = Stopwatch.StartNew();
        var tick = Stopwatch.StartNew();
        long tickBytes = 0;
        progress?.Report(new OpProgress("읽기 스캔", 0, 0));

        for (long off = 0; off < length; off += Block)
        {
            ct.ThrowIfCancellationRequested();
            int want = (int)Math.Min(Block, length - off);
            var sw = Stopwatch.StartNew();
            try
            {
                dev.ReadFull(off, buf.Span[..want]);
                double sec = sw.Elapsed.TotalSeconds;
                if (want == Block)
                {
                    if (goodBlocks >= 16 && sec > goodSeconds / goodBlocks * 5 && sec > 0.05) slow++;
                    goodBlocks++;
                    goodSeconds += sec;
                }
            }
            catch (IOException ex) when (!IoErrors.IsDeviceGone(ex))
            {
                errors++;
                if (offsets.Count < MaxRecordedOffsets) offsets.Add(off);
            }
            scanned += want;
            tickBytes += want;
            if (tick.ElapsedMilliseconds >= 500)
            {
                progress?.Report(new OpProgress(errors > 0 ? $"읽기 스캔 (오류 {errors})" : "읽기 스캔",
                    (double)scanned / length, BenchmarkRunner.Mbps(tickBytes, tick.Elapsed)));
                tickBytes = 0;
                tick.Restart();
            }
        }
        return new ScanResult(scanned, errors, slow, offsets, BenchmarkRunner.Mbps(scanned, total.Elapsed));
    }
}
