using System.Buffers.Binary;
using System.Text;
using SdCardCheck.Core.IO;

namespace SdCardCheck.Core.Recovery;

/// <summary>
/// FAT32에서 지워진 파일을 찾는다. 파일을 지워도 디렉터리 항목은 첫 글자만 0xE5로 바뀐 채 남고
/// 데이터도 덮어쓰기 전까지 그대로 있다. 읽기만 한다.
/// </summary>
public static class FatDeletedScanner
{
    private const int MaxDirectories = 50_000;
    private const int MaxClustersPerDirectory = 4096;
    private const int MaxResults = 200_000;

    public static IReadOnlyList<DeletedFile> Scan(IBlockDevice dev, long partOffset, CancellationToken ct)
    {
        var results = new List<DeletedFile>();
        byte[] bs = dev.ReadBytes(partOffset, 512);
        if (!BootSectors.IsFat32(bs)) return results;

        int bps = BinaryPrimitives.ReadUInt16LittleEndian(bs.AsSpan(11));
        int spc = bs[13];
        long fatStart = partOffset + (long)BinaryPrimitives.ReadUInt16LittleEndian(bs.AsSpan(14)) * bps;
        long fatBytes = (long)BinaryPrimitives.ReadUInt32LittleEndian(bs.AsSpan(36)) * bps;
        long dataStart = fatStart + bs[16] * fatBytes;
        int clusterSize = bps * spc;
        long totalSectors = BinaryPrimitives.ReadUInt32LittleEndian(bs.AsSpan(32));
        long clusterCount = (partOffset + totalSectors * bps - dataStart) / clusterSize;
        uint rootCluster = BinaryPrimitives.ReadUInt32LittleEndian(bs.AsSpan(44));
        if (clusterCount <= 0) return results;

        var fat = new FatReader(dev, fatStart, Math.Min(fatBytes, (clusterCount + 2) * 4));
        bool Valid(long c) => c >= 2 && c < clusterCount + 2;
        long OffsetOf(long c) => dataStart + (c - 2) * clusterSize;

        // (첫 클러스터, 경로, 체인을 따라갈 수 있는지). 지워진 폴더는 체인이 끊겨 첫 클러스터만 본다.
        var queue = new Queue<(uint cluster, string path, bool live)>();
        var visited = new HashSet<uint>();
        queue.Enqueue((rootCluster, "", true));
        var dirBuf = new byte[clusterSize];

        while (queue.Count > 0 && visited.Count < MaxDirectories && results.Count < MaxResults)
        {
            ct.ThrowIfCancellationRequested();
            var (first, path, live) = queue.Dequeue();
            if (!Valid(first) || !visited.Add(first)) continue;

            var lfn = new List<string>();
            uint cluster = first;
            bool end = false;
            for (int n = 0; n < MaxClustersPerDirectory && Valid(cluster) && !end; n++)
            {
                try { dev.ReadFull(OffsetOf(cluster), dirBuf); }
                catch (IOException ex) when (!IoErrors.IsDeviceGone(ex)) { break; }

                for (int off = 0; off + 32 <= clusterSize; off += 32)
                {
                    var e = dirBuf.AsSpan(off, 32);
                    if (e[0] == 0x00) { end = true; break; }
                    byte attr = e[11];
                    if ((attr & 0x3F) == 0x0F) { lfn.Add(LfnPart(e)); continue; }

                    bool deleted = e[0] == 0xE5;
                    bool isDir = (attr & 0x10) != 0;
                    bool isLabel = (attr & 0x08) != 0;
                    string name = lfn.Count > 0 ? JoinLfn(lfn) : ShortName(e, deleted);
                    lfn.Clear();
                    if (isLabel || name is "." or ".." || name.Length == 0) continue;

                    uint start = (uint)(BinaryPrimitives.ReadUInt16LittleEndian(e[20..]) << 16 |
                                        BinaryPrimitives.ReadUInt16LittleEndian(e[26..]));
                    uint size = BinaryPrimitives.ReadUInt32LittleEndian(e[28..]);
                    string childPath = path.Length == 0 ? name : path + "/" + name;

                    if (isDir)
                    {
                        // 지워진 폴더(또는 지워진 폴더 안의 폴더)는 폴더 항목으로도 내보낸다. 고르면 안의 것까지 함께 복구한다.
                        if (deleted || !live)
                            results.Add(new DeletedFile(name, path, 0, Valid(start) ? OffsetOf(start) : -1, Timestamp(e),
                                Valid(start), IsFolder: true));
                        if (e[0] != (byte)'.') queue.Enqueue((start, childPath, live && !deleted));
                        continue;
                    }
                    if (!deleted && live) continue; // 멀쩡한 파일은 대상이 아니다
                    if (size == 0) continue;

                    long clusters = (size + clusterSize - 1L) / clusterSize;
                    bool ok = Valid(start) && Valid(start + clusters - 1) && fat.AllFree(start, clusters);
                    results.Add(new DeletedFile(name, path, size, Valid(start) ? OffsetOf(start) : -1,
                        Timestamp(e), ok));
                    if (results.Count >= MaxResults) break;
                }
                if (!live) break;
                uint next = fat.Entry(cluster);
                cluster = next >= 0x0FFFFFF8 ? 0 : next;
            }
        }
        return results;
    }

    private static string ShortName(ReadOnlySpan<byte> e, bool deleted)
    {
        var enc = Encoding.Latin1;
        string stem = enc.GetString(e[..8]).TrimEnd();
        string ext = enc.GetString(e.Slice(8, 3)).TrimEnd();
        if (deleted && stem.Length > 0) stem = "_" + stem[1..]; // 첫 글자는 삭제 표식으로 덮여 알 수 없다
        return ext.Length == 0 ? stem : stem + "." + ext;
    }

    /// <summary>긴 이름 조각(13글자). 디렉터리에는 뒷조각이 먼저 나온다.</summary>
    private static string LfnPart(ReadOnlySpan<byte> e)
    {
        Span<byte> chars = stackalloc byte[26];
        e.Slice(1, 10).CopyTo(chars);
        e.Slice(14, 12).CopyTo(chars[10..]);
        e.Slice(28, 4).CopyTo(chars[22..]);
        string s = Encoding.Unicode.GetString(chars);
        int end = s.IndexOf('\0');
        if (end >= 0) s = s[..end];
        return s.TrimEnd('￿');
    }

    private static string JoinLfn(List<string> parts)
    {
        var sb = new StringBuilder();
        for (int i = parts.Count - 1; i >= 0; i--) sb.Append(parts[i]);
        return sb.ToString();
    }

    private static DateTime? Timestamp(ReadOnlySpan<byte> e) =>
        DosDateTime(BinaryPrimitives.ReadUInt16LittleEndian(e[24..]), BinaryPrimitives.ReadUInt16LittleEndian(e[22..]));

    internal static DateTime? DosDateTime(int date, int time)
    {
        int year = 1980 + (date >> 9), month = (date >> 5) & 15, day = date & 31;
        int hour = time >> 11, minute = (time >> 5) & 63, second = (time & 31) * 2;
        if (month is < 1 or > 12 || day < 1 || day > DateTime.DaysInMonth(year, month) || hour > 23 || minute > 59 ||
            second > 59) return null;
        return new DateTime(year, month, day, hour, minute, second);
    }

    /// <summary>FAT 표를 64KB씩 읽어 두고 엔트리를 꺼낸다.</summary>
    private sealed class FatReader(IBlockDevice dev, long start, long length)
    {
        private const int Window = 1 << 16;
        private readonly byte[] _buf = new byte[Window];
        private long _at = -1;

        public uint Entry(long cluster)
        {
            long pos = cluster * 4;
            if (pos < 0 || pos + 4 > length) return 0x0FFFFFFF;
            long window = pos - pos % Window;
            if (window != _at)
            {
                try { dev.ReadFull(start + window, _buf); _at = window; }
                catch (IOException ex) when (!IoErrors.IsDeviceGone(ex)) { _at = -1; return 0x0FFFFFFF; }
            }
            return BinaryPrimitives.ReadUInt32LittleEndian(_buf.AsSpan((int)(pos - window))) & 0x0FFFFFFF;
        }

        /// <summary>해당 클러스터들이 모두 비어 있는지(= 다른 파일이 덮어쓰지 않았는지).</summary>
        public bool AllFree(long first, long count)
        {
            for (long c = first; c < first + count; c++)
                if (Entry(c) != 0) return false;
            return true;
        }
    }
}
