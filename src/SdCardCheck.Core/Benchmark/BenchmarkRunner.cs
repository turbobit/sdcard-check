using System.Diagnostics;
using SdCardCheck.Core.IO;

namespace SdCardCheck.Core.Benchmark;

/// <summary>빈 공간에 임시 파일을 만들어 속도를 잰다. 기존 데이터는 건드리지 않는다.</summary>
public static class BenchmarkRunner
{
    public const string TempFileName = "sdcheck_bench.tmp";
    private const long MinTestBytes = 16L << 20;

    /// <summary>빈 공간에 맞춰 테스트 크기를 정한다(빈 공간의 90% 이하, 블록 배수).</summary>
    public static long FitTestSize(long freeBytes, long requested, int blockBytes, long maxFileBytes = long.MaxValue)
    {
        long limit = freeBytes / 10 * 9;
        long size = Math.Min(Math.Min(requested, limit), maxFileBytes);
        size -= size % blockBytes;
        if (size < MinTestBytes)
            throw new IOException($"공간 부족: 속도 측정에는 빈 공간이 최소 {Format(MinTestBytes * 10 / 9)} 필요합니다.");
        return size;
    }

    private static string Format(long b) => Drives.Format.Bytes(b);

    public static Task<BenchmarkResult> RunAsync(string root, BenchmarkOptions o,
        IProgress<OpProgress>? progress, CancellationToken ct) =>
        Task.Run(() => Run(root, o, progress, ct), ct);

    private static BenchmarkResult Run(string root, BenchmarkOptions o, IProgress<OpProgress>? progress,
        CancellationToken ct)
    {
        string path = Path.Combine(root, TempFileName);
        DirectFile.TryDelete(path);
        var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!);
        long free = drive.AvailableFreeSpace;
        // FAT32는 파일 하나가 4GB-1바이트를, FAT16은 2GB-1바이트를 넘을 수 없다
        long maxFile = drive.DriveFormat switch { "FAT32" => uint.MaxValue, "FAT" => int.MaxValue, _ => long.MaxValue };
        long size = FitTestSize(free, o.TestFileBytes, o.SeqBlockBytes, maxFile);

        try
        {
            using var seq = new AlignedBuffer(o.SeqBlockBytes);
            using var rnd = new AlignedBuffer(o.RandBlockBytes);
            var rng = new Random(12345);
            rng.NextBytes(seq.Span);
            rng.NextBytes(rnd.Span);

            double seqW, seqWMin, seqR, randW, randR;
            using (var h = DirectFile.OpenWrite(path))
            {
                (seqW, seqWMin) = Sequential(size, o.SeqBlockBytes, "순차 쓰기", 0.0, progress, ct,
                    off => RandomAccess.Write(h, seq.Span, off));
            }
            using (var h = DirectFile.OpenReadWrite(path))
            {
                (seqR, _) = Sequential(size, o.SeqBlockBytes, "순차 읽기", 0.25, progress, ct,
                    off => DirectFile.ReadFull(h, seq.Span, off));
                randW = RandomOps(size, o, "랜덤 쓰기", 0.5, progress, ct, rng,
                    off => RandomAccess.Write(h, rnd.Span, off));
                randR = RandomOps(size, o, "랜덤 읽기", 0.75, progress, ct, rng,
                    off => DirectFile.ReadFull(h, rnd.Span, off));
            }
            return new BenchmarkResult(seqW, seqWMin, seqR, randW, randR, size);
        }
        finally
        {
            DirectFile.TryDelete(path);
        }
    }

    private static (double avg, double min) Sequential(long size, int block, string stage, double baseFraction,
        IProgress<OpProgress>? progress, CancellationToken ct, Action<long> op)
    {
        long window = Math.Max(block, size / 32 / block * block);
        double min = double.MaxValue;
        var total = Stopwatch.StartNew();
        var win = Stopwatch.StartNew();
        long winBytes = 0;
        progress?.Report(new OpProgress(stage, baseFraction, 0));

        for (long off = 0; off < size; off += block)
        {
            ct.ThrowIfCancellationRequested();
            op(off);
            winBytes += block;
            if (winBytes >= window)
            {
                double mbps = Mbps(winBytes, win.Elapsed);
                min = Math.Min(min, mbps);
                progress?.Report(new OpProgress(stage, baseFraction + 0.25 * (off + block) / size, mbps));
                winBytes = 0;
                win.Restart();
            }
        }
        double avg = Mbps(size, total.Elapsed);
        if (min == double.MaxValue || min > avg) min = Math.Min(min, avg);
        return (avg, min);
    }

    private static double RandomOps(long size, BenchmarkOptions o, string stage, double baseFraction,
        IProgress<OpProgress>? progress, CancellationToken ct, Random rng, Action<long> op)
    {
        long slots = size / o.RandBlockBytes;
        var sw = Stopwatch.StartNew();
        long ops = 0;
        long nextReport = 0;
        progress?.Report(new OpProgress(stage, baseFraction, 0));
        while (sw.Elapsed.TotalSeconds < o.RandSeconds || ops == 0)
        {
            ct.ThrowIfCancellationRequested();
            op(rng.NextInt64(slots) * o.RandBlockBytes);
            ops++;
            if (sw.ElapsedMilliseconds >= nextReport)
            {
                nextReport = sw.ElapsedMilliseconds + 250;
                double f = Math.Min(1, sw.Elapsed.TotalSeconds / Math.Max(0.001, o.RandSeconds));
                progress?.Report(new OpProgress(stage, baseFraction + 0.25 * f,
                    Mbps(ops * o.RandBlockBytes, sw.Elapsed)));
            }
        }
        return ops / Math.Max(1e-6, sw.Elapsed.TotalSeconds);
    }

    internal static double Mbps(long bytes, TimeSpan t) => bytes / 1048576.0 / Math.Max(1e-6, t.TotalSeconds);
}
