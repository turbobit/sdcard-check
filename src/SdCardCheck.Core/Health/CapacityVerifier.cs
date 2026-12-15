using System.Diagnostics;
using SdCardCheck.Core.Benchmark;
using SdCardCheck.Core.IO;

namespace SdCardCheck.Core.Health;

/// <param name="FirstErrorOffset">검증 데이터 안에서 첫 불일치 위치(-1 = 없음).</param>
/// <param name="WriteError">쓰기 도중 오류가 나서 중단했다면 그 사유.</param>
public record VerifyResult(long BytesWritten, long BytesVerified, long MismatchBytes, long FirstErrorOffset,
    double WriteMBps, double ReadMBps, string? WriteError)
{
    public bool Ok => MismatchBytes == 0 && WriteError is null;
}

/// <summary>
/// 빈 공간을 검증 데이터로 채운 뒤 다시 읽어 비교한다. 표시 용량보다 실제 용량이 작은 가짜 카드와
/// 불량 영역을 찾아낸다. 기존 파일은 건드리지 않으며 끝나면 검증 파일을 지운다.
/// </summary>
public static class CapacityVerifier
{
    public const string FilePattern = "sdcheck_*.h2w";
    private const int Block = 1 << 20;
    private const long Reserve = 8L << 20;

    /// <param name="maxBytes">검증할 크기. 0이면 빈 공간 전체.</param>
    public static Task<VerifyResult> RunAsync(string root, long maxBytes, bool keepFiles,
        IProgress<OpProgress>? progress, CancellationToken ct, long fileBytes = 1L << 30) =>
        Task.Run(() => Run(root, maxBytes, keepFiles, progress, ct, fileBytes), ct);

    public static void Cleanup(string root)
    {
        try
        {
            foreach (var f in Directory.GetFiles(root, FilePattern)) DirectFile.TryDelete(f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private static string FileName(string root, int index) => Path.Combine(root, $"sdcheck_{index + 1:0000}.h2w");

    private static VerifyResult Run(string root, long maxBytes, bool keepFiles, IProgress<OpProgress>? progress,
        CancellationToken ct, long fileBytes)
    {
        Cleanup(root);
        long free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(root))!).AvailableFreeSpace - Reserve;
        long total = maxBytes > 0 ? Math.Min(maxBytes, free) : free;
        total -= total % Block;
        if (total < Block) throw new IOException("공간 부족: 검증할 빈 공간이 없습니다.");

        ulong seed = (ulong)Random.Shared.NextInt64();
        using var buf = new AlignedBuffer(Block);
        long written = 0, verified = 0, mismatch = 0, firstError = -1;
        string? writeError = null;
        double writeMbps = 0, readMbps = 0;

        try
        {
            // 1) 쓰기
            var sw = Stopwatch.StartNew();
            var tick = Stopwatch.StartNew();
            long tickBytes = 0;
            progress?.Report(new OpProgress("검증 데이터 쓰기", 0, 0));
            try
            {
                for (int fi = 0; written < total; fi++)
                {
                    long thisFile = Math.Min(fileBytes, total - written);
                    using var h = DirectFile.OpenWrite(FileName(root, fi));
                    for (long off = 0; off < thisFile; off += Block)
                    {
                        ct.ThrowIfCancellationRequested();
                        PatternGenerator.Fill(buf.Span, seed, written);
                        RandomAccess.Write(h, buf.Span, off);
                        written += Block;
                        tickBytes += Block;
                        if (tick.ElapsedMilliseconds >= 500)
                        {
                            progress?.Report(new OpProgress("검증 데이터 쓰기", 0.5 * written / total,
                                BenchmarkRunner.Mbps(tickBytes, tick.Elapsed)));
                            tickBytes = 0;
                            tick.Restart();
                        }
                    }
                }
            }
            catch (IOException ex) when (!IoErrors.IsDeviceGone(ex))
            {
                writeError = ex.Message; // 쓴 데까지만 검증한다
            }
            writeMbps = BenchmarkRunner.Mbps(written, sw.Elapsed);

            // 2) 다시 읽어 비교
            progress?.Report(new OpProgress("검증(읽기)", 0.5, 0));
            sw.Restart();
            tick.Restart();
            tickBytes = 0;
            for (int fi = 0; verified < written; fi++)
            {
                long thisFile = Math.Min(fileBytes, written - verified);
                Microsoft.Win32.SafeHandles.SafeFileHandle h;
                try { h = DirectFile.OpenRead(FileName(root, fi)); }
                catch (IOException) when (Directory.Exists(root))
                {
                    // 카드는 있는데 방금 쓴 파일이 없다: 파일시스템이 덮어쓰였다(가짜 용량 카드의 전형). 전부 불일치로 센다.
                    mismatch += thisFile;
                    if (firstError < 0) firstError = verified;
                    verified += thisFile;
                    continue;
                }
                using var _ = h;
                for (long off = 0; off < thisFile; off += Block)
                {
                    ct.ThrowIfCancellationRequested();
                    int bad, first;
                    try
                    {
                        int n = DirectFile.ReadFull(h, buf.Span, off);
                        buf.Span[n..].Clear();
                        (bad, first) = PatternGenerator.CountMismatch(buf.Span, seed, verified);
                    }
                    catch (IOException ex) when (!IoErrors.IsDeviceGone(ex))
                    {
                        (bad, first) = (Block, 0); // 읽기 오류 = 블록 전체 불량
                    }
                    if (bad > 0)
                    {
                        mismatch += bad;
                        if (firstError < 0) firstError = verified + first;
                    }
                    verified += Block;
                    tickBytes += Block;
                    if (tick.ElapsedMilliseconds >= 500)
                    {
                        progress?.Report(new OpProgress("검증(읽기)", 0.5 + 0.5 * verified / written,
                            BenchmarkRunner.Mbps(tickBytes, tick.Elapsed)));
                        tickBytes = 0;
                        tick.Restart();
                    }
                }
            }
            readMbps = BenchmarkRunner.Mbps(verified, sw.Elapsed);
            return new VerifyResult(written, verified, mismatch, firstError, writeMbps, readMbps, writeError);
        }
        finally
        {
            if (!keepFiles) Cleanup(root);
        }
    }
}
