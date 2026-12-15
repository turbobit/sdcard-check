using System.Diagnostics;
using SdCardCheck.Core.Benchmark;
using SdCardCheck.Core.IO;

namespace SdCardCheck.Core.Recovery;

/// <param name="BadBlocks">읽지 못해 0으로 채운 4KB 조각 수.</param>
public record BackupResult(long Bytes, int BadBlocks);

/// <summary>
/// 카드 전체를 이미지 파일로 떠 두고(백업), 이미지를 카드에 되돌린다(복원).
/// 상태가 나쁜 카드는 먼저 이미지를 떠서 이미지로 복구 작업을 하는 것이 안전하다.
/// </summary>
public static class ImageBackup
{
    private const int Block = 1 << 20;
    private const int Piece = 4096;

    public static Task<BackupResult> BackupAsync(IBlockDevice src, string imagePath,
        IProgress<OpProgress>? progress, CancellationToken ct) =>
        Task.Run(() => Backup(src, imagePath, progress, ct), ct);

    private static BackupResult Backup(IBlockDevice src, string imagePath, IProgress<OpProgress>? progress,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        string dir = Path.GetDirectoryName(Path.GetFullPath(imagePath))!;
        Directory.CreateDirectory(dir);
        long free = new DriveInfo(Path.GetPathRoot(dir)!).AvailableFreeSpace;
        if (free < src.Length)
            throw new IOException($"공간 부족: 이미지에 {Drives.Format.Bytes(src.Length)}가 필요하지만 " +
                                  $"저장 위치의 여유 공간은 {Drives.Format.Bytes(free)}입니다.");

        var buf = new byte[Block];
        int bad = 0;
        bool done = false;
        try
        {
            using var fs = new FileStream(imagePath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
            var tick = Stopwatch.StartNew();
            long tickBytes = 0;
            for (long off = 0; off < src.Length; off += Block)
            {
                ct.ThrowIfCancellationRequested();
                int want = (int)Math.Min(Block, src.Length - off);
                var span = buf.AsSpan(0, want);
                try
                {
                    src.ReadFull(off, span);
                }
                catch (IOException ex) when (!IoErrors.IsDeviceGone(ex))
                {
                    // 블록 전체를 버리지 않고 4KB씩 다시 읽어 살릴 수 있는 만큼 살린다
                    for (int p = 0; p < want; p += Piece)
                    {
                        var piece = span.Slice(p, Math.Min(Piece, want - p));
                        try { src.ReadFull(off + p, piece); }
                        catch (IOException ex2) when (!IoErrors.IsDeviceGone(ex2)) { piece.Clear(); bad++; }
                    }
                }
                fs.Write(span);
                tickBytes += want;
                if (tick.ElapsedMilliseconds >= 500)
                {
                    progress?.Report(new OpProgress(bad > 0 ? $"이미지 백업 (불량 {bad})" : "이미지 백업",
                        (double)(off + want) / src.Length, BenchmarkRunner.Mbps(tickBytes, tick.Elapsed)));
                    tickBytes = 0;
                    tick.Restart();
                }
            }
            done = true;
            return new BackupResult(src.Length, bad);
        }
        finally
        {
            if (!done) DirectFile.TryDelete(imagePath);
        }
    }

    /// <summary>이미지를 장치에 덮어쓴다. 장치의 기존 내용은 사라진다.</summary>
    public static Task RestoreAsync(string imagePath, IBlockDevice dst, IProgress<OpProgress>? progress,
        CancellationToken ct) =>
        Task.Run(() => Restore(imagePath, dst, progress, ct), ct);

    private static void Restore(string imagePath, IBlockDevice dst, IProgress<OpProgress>? progress,
        CancellationToken ct)
    {
        using var fs = new FileStream(imagePath, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        long length = fs.Length;
        int ss = dst.SectorSize;
        long padded = (length + ss - 1) / ss * ss;
        if (padded > dst.Length)
            throw new ArgumentException($"이미지({Drives.Format.Bytes(length)})가 대상 장치({Drives.Format.Bytes(dst.Length)})보다 큽니다.");

        var buf = new byte[Block];
        var tick = Stopwatch.StartNew();
        long tickBytes = 0;
        for (long off = 0; off < length; off += Block)
        {
            ct.ThrowIfCancellationRequested();
            int want = (int)Math.Min(Block, length - off);
            fs.ReadExactly(buf, 0, want);
            int write = (want + ss - 1) / ss * ss;
            buf.AsSpan(want, write - want).Clear();
            dst.Write(off, buf.AsSpan(0, write));
            tickBytes += want;
            if (tick.ElapsedMilliseconds >= 500)
            {
                progress?.Report(new OpProgress("이미지 복원", (double)(off + want) / length,
                    BenchmarkRunner.Mbps(tickBytes, tick.Elapsed)));
                tickBytes = 0;
                tick.Restart();
            }
        }
    }
}
