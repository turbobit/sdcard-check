using System.Buffers.Binary;
using System.Text;
using SdCardCheck.Core.IO;

namespace SdCardCheck.Core.Recovery;

/// <summary>
/// exFAT에서 지워진 파일을 찾는다. exFAT는 파일을 지울 때 디렉터리 항목의 '사용 중' 비트만 끄므로
/// 이름·크기·위치가 그대로 남는다. 읽기만 한다.
/// </summary>
public static class ExFatDeletedScanner
{
    private const int MaxDirectories = 50_000;
    private const long MaxDirectoryBytes = 64L << 20;
    private const int MaxResults = 200_000;

    public static IReadOnlyList<DeletedFile> Scan(IBlockDevice dev, long partOffset, CancellationToken ct)
    {
        var results = new List<DeletedFile>();
        byte[] bs = dev.ReadBytes(partOffset, 512);
        if (!BootSectors.IsExFat(bs)) return results;

        int sectorShift = bs[108], clusterShift = bs[109];
        long bps = 1L << sectorShift;
        long clusterSize = bps << clusterShift;
        long fatStart = partOffset + BinaryPrimitives.ReadUInt32LittleEndian(bs.AsSpan(80)) * bps;
        long heapStart = partOffset + BinaryPrimitives.ReadUInt32LittleEndian(bs.AsSpan(88)) * bps;
        long clusterCount = BinaryPrimitives.ReadUInt32LittleEndian(bs.AsSpan(92));
        uint rootCluster = BinaryPrimitives.ReadUInt32LittleEndian(bs.AsSpan(96));
        if (clusterSize > 32 << 20 || clusterCount == 0) return results;

        bool Valid(long c) => c >= 2 && c < clusterCount + 2;
        long OffsetOf(long c) => heapStart + (c - 2) * clusterSize;

        uint Fat(uint c)
        {
            try { return BinaryPrimitives.ReadUInt32LittleEndian(dev.ReadBytes(fatStart + c * 4L, 4)); }
            catch (IOException ex) when (!IoErrors.IsDeviceGone(ex)) { return 0xFFFFFFFF; }
        }

        // 디렉터리 내용을 통째로 읽는다. contiguousBytes > 0 이면 FAT를 따르지 않고 연속으로 읽는다.
        byte[] ReadDirectory(uint first, long contiguousBytes)
        {
            using var ms = new MemoryStream();
            var buf = new byte[clusterSize];
            if (contiguousBytes > 0)
            {
                long clusters = Math.Min((contiguousBytes + clusterSize - 1) / clusterSize, MaxDirectoryBytes / clusterSize);
                for (long i = 0; i < clusters && Valid(first + i); i++)
                {
                    try { dev.ReadFull(OffsetOf(first + i), buf); } catch (IOException ex) when (!IoErrors.IsDeviceGone(ex)) { break; }
                    ms.Write(buf);
                }
            }
            else
            {
                var seen = new HashSet<uint>();
                for (uint c = first; Valid(c) && seen.Add(c) && ms.Length < MaxDirectoryBytes; c = Fat(c))
                {
                    try { dev.ReadFull(OffsetOf(c), buf); } catch (IOException ex) when (!IoErrors.IsDeviceGone(ex)) { break; }
                    ms.Write(buf);
                }
            }
            return ms.ToArray();
        }

        // 할당 비트맵: 지워진 파일의 자리가 아직 비어 있는지 확인하는 데 쓴다
        byte[]? bitmap = null;
        bool IsFree(long first, long count)
        {
            if (bitmap is null) return true;
            for (long c = first; c < first + count; c++)
            {
                long bit = c - 2;
                if (bit / 8 >= bitmap.Length) return false;
                if ((bitmap[bit / 8] >> (int)(bit % 8) & 1) != 0) return false;
            }
            return true;
        }

        var queue = new Queue<(uint cluster, long contiguous, string path, bool live)>();
        var visited = new HashSet<uint>();
        queue.Enqueue((rootCluster, 0, "", true));

        while (queue.Count > 0 && visited.Count < MaxDirectories && results.Count < MaxResults)
        {
            ct.ThrowIfCancellationRequested();
            var (dirCluster, contiguous, path, live) = queue.Dequeue();
            if (!Valid(dirCluster) || !visited.Add(dirCluster)) continue;
            byte[] dir = ReadDirectory(dirCluster, contiguous);

            for (int off = 0; off + 32 <= dir.Length; off += 32)
            {
                byte type = dir[off];
                if (type == 0x00) break;

                if (type == 0x81 && bitmap is null && path.Length == 0)
                {
                    uint bc = BinaryPrimitives.ReadUInt32LittleEndian(dir.AsSpan(off + 20));
                    long bl = (long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(dir.AsSpan(off + 24)), 64UL << 20);
                    if (Valid(bc) && bl > 0)
                    {
                        try { bitmap = dev.ReadBytes(OffsetOf(bc), (int)bl); }
                        catch (IOException ex) when (!IoErrors.IsDeviceGone(ex)) { bitmap = null; }
                    }
                    continue;
                }
                if ((type & 0x7F) != 0x05) continue;   // 파일 항목(사용 중 0x85, 삭제됨 0x05)만 본다

                bool deleted = (type & 0x80) == 0;
                int primary = off;
                int secondary = dir[off + 1];
                if (secondary < 2 || off + 32 * (1 + secondary) > dir.Length) continue;
                var stream = dir.AsSpan(off + 32, 32);
                if ((stream[0] & 0x7F) != 0x40) continue;

                int nameLength = stream[3];
                var sb = new StringBuilder();
                for (int k = 2; k <= secondary && sb.Length < nameLength; k++)
                {
                    var ne = dir.AsSpan(off + 32 * k, 32);
                    if ((ne[0] & 0x7F) != 0x41) break;
                    sb.Append(Encoding.Unicode.GetString(ne.Slice(2, 30)));
                }
                string name = sb.Length > nameLength ? sb.ToString(0, nameLength) : sb.ToString();
                name = name.TrimEnd('\0');
                int entrySetBytes = 32 * (1 + secondary);

                ushort attr = BinaryPrimitives.ReadUInt16LittleEndian(dir.AsSpan(off + 4));
                bool noFatChain = (stream[1] & 0x02) != 0;
                uint first = BinaryPrimitives.ReadUInt32LittleEndian(stream[20..]);
                ulong dataLength = BinaryPrimitives.ReadUInt64LittleEndian(stream[24..]);
                off += entrySetBytes - 32;
                if (name.Length == 0 || dataLength > (ulong)dev.Length) continue;
                long size = (long)dataLength;
                string childPath = path.Length == 0 ? name : path + "/" + name;

                if ((attr & 0x10) != 0)
                {
                    // 지워진 폴더는 FAT 체인이 지워졌으므로 연속으로 읽는다
                    bool childLive = live && !deleted;
                    if (!childLive)
                    {
                        uint dstamp = BinaryPrimitives.ReadUInt32LittleEndian(dir.AsSpan(primary + 12));
                        results.Add(new DeletedFile(name, path, 0, Valid(first) ? OffsetOf(first) : -1,
                            FatDeletedScanner.DosDateTime((int)(dstamp >> 16), (int)(dstamp & 0xFFFF)), Valid(first), IsFolder: true));
                    }
                    queue.Enqueue((first, childLive && !noFatChain ? 0 : Math.Max(size, clusterSize), childPath, childLive));
                    continue;
                }
                if (!deleted && live) continue;
                if (size == 0) continue;

                long clusters = (size + clusterSize - 1) / clusterSize;
                bool ok = Valid(first) && Valid(first + clusters - 1) && IsFree(first, clusters);
                uint stamp = BinaryPrimitives.ReadUInt32LittleEndian(dir.AsSpan(primary + 12));
                results.Add(new DeletedFile(name, path, size, Valid(first) ? OffsetOf(first) : -1,
                    FatDeletedScanner.DosDateTime((int)(stamp >> 16), (int)(stamp & 0xFFFF)), ok));
                if (results.Count >= MaxResults) break;
            }
        }
        return results;
    }
}
