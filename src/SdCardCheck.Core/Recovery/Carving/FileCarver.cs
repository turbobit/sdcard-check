using SdCardCheck.Core.Benchmark;
using SdCardCheck.Core.IO;

namespace SdCardCheck.Core.Recovery.Carving;

/// <summary>
/// 파일시스템 정보 없이, 파일 머리글(시그니처)만으로 파일을 찾아낸다. 포맷했거나 파일시스템이 완전히 깨진
/// 카드에서 쓰는 방법이다. 파일 이름과 폴더는 알 수 없고, 조각난 파일은 온전하지 않을 수 있다. 읽기만 한다.
/// </summary>
public static class FileCarver
{
    private const int Sector = 512;
    private const int Chunk = 1 << 20;
    private const int HeadBytes = 16;
    private const long MinFileBytes = 128;

    public static IEnumerable<CarvedFile> Scan(IBlockDevice dev, IReadOnlyList<ICarveFormat> formats,
        IProgress<OpProgress>? progress, CancellationToken ct)
    {
        var reader = new DeviceReader(dev);
        var chunk = new byte[Chunk];
        long chunkStart = -1;
        int chunkLen = 0;
        long length = dev.Length;
        long nextReport = 0;
        int found = 0;

        for (long pos = 0; pos + HeadBytes <= length;)
        {
            ct.ThrowIfCancellationRequested();
            if (chunkStart < 0 || pos < chunkStart || pos + HeadBytes > chunkStart + chunkLen)
            {
                try
                {
                    chunkLen = dev.ReadFull(pos, chunk.AsSpan(0, (int)Math.Min(Chunk, length - pos)));
                    chunkStart = pos;
                }
                catch (IOException ex) when (!IoErrors.IsDeviceGone(ex))
                {
                    pos += Chunk; // 읽을 수 없는 구간은 건너뛴다
                    chunkStart = -1;
                    continue;
                }
                if (chunkLen < HeadBytes) break;
            }
            if (pos >= nextReport)
            {
                progress?.Report(new OpProgress($"시그니처 검색 (찾은 파일 {found})", (double)pos / length, 0));
                nextReport = pos + (8L << 20);
            }

            var head = chunk.AsSpan((int)(pos - chunkStart), HeadBytes);
            CarvedFile? hit = null;
            foreach (var format in formats)
            {
                if (!format.Match(head)) continue;
                var m = format.Measure(reader, pos);
                if (m is { Length: >= MinFileBytes } && pos + m.Value.Length <= length)
                {
                    hit = new CarvedFile(pos, m.Value.Length, m.Value.Ext);
                    break;
                }
            }
            if (hit is null) { pos += Sector; continue; }

            found++;
            yield return hit;
            pos = (hit.Offset + hit.Length + Sector - 1) / Sector * Sector; // 찾은 파일 안쪽은 다시 뒤지지 않는다
        }
        progress?.Report(new OpProgress($"시그니처 검색 완료 (찾은 파일 {found})", 1, 0));
    }
}
