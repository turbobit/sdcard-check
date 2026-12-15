using System.Buffers.Binary;
using SdCardCheck.Core.Benchmark;
using SdCardCheck.Core.IO;

namespace SdCardCheck.Core.Recovery;

public record FoundPartition(long OffsetBytes, long SizeBytes, string FileSystem);

/// <summary>파티션 테이블(MBR)이 지워진 카드에서 부트섹터 흔적으로 파티션 위치를 찾는다. 읽기만 한다.</summary>
public static class PartitionFinder
{
    private const int Sector = 512;
    private const int Chunk = 1 << 20;

    /// <param name="maxScanBytes">앞에서부터 살펴볼 범위. 0이면 장치 전체.</param>
    public static IReadOnlyList<FoundPartition> Scan(IBlockDevice dev, long maxScanBytes,
        IProgress<OpProgress>? progress, CancellationToken ct)
    {
        var found = new List<FoundPartition>();
        long limit = maxScanBytes > 0 ? Math.Min(maxScanBytes, dev.Length) : dev.Length;
        var buf = new byte[Chunk];
        long pos = 0;

        while (pos < limit)
        {
            ct.ThrowIfCancellationRequested();
            int n;
            try { n = dev.ReadFull(pos, buf.AsSpan(0, (int)Math.Min(Chunk, dev.Length - pos))); }
            catch (IOException ex) when (!IoErrors.IsDeviceGone(ex)) { pos += Chunk; continue; }
            if (n < Sector) break;

            long next = pos + n - n % Sector;
            for (int off = 0; off + Sector <= n; off += Sector)
            {
                if (buf[off + 510] != 0x55 || buf[off + 511] != 0xAA) continue;
                var id = BootSectors.Identify(buf.AsSpan(off, Sector));
                if (id is null) continue;
                long start = MainStart(buf.AsSpan(off, Sector), id.Value.FileSystem, pos + off);
                long size = id.Value.SizeBytes;
                if (size < Chunk || start + size > dev.Length) continue; // 예전 포맷의 잔해
                found.Add(new FoundPartition(start, size, id.Value.FileSystem));
                next = start + size; // 파티션 안쪽(백업 부트섹터, 파일 속 이미지)은 건너뛴다
                break;
            }
            pos = next;
            progress?.Report(new OpProgress("파티션 찾는 중", Math.Min(1.0, (double)pos / limit), 0));
        }
        return found;
    }

    /// <summary>
    /// 찾은 부트섹터가 백업 사본(FAT32는 6섹터 뒤, exFAT는 12섹터 뒤)이면 파티션의 실제 시작 위치를 돌려준다.
    /// 주 부트섹터가 깨진 카드에서 백업 위치를 파티션 시작으로 잘못 등록하지 않기 위한 것이다.
    /// 부트섹터에 적힌 '파티션 시작 섹터'가 정확히 그만큼 앞을 가리킬 때만 백업으로 본다.
    /// </summary>
    private static long MainStart(ReadOnlySpan<byte> boot, string fs, long hitOffset)
    {
        var (recorded, backupAt) = fs switch
        {
            "FAT32" => ((long)BinaryPrimitives.ReadUInt32LittleEndian(boot[28..]), 6L),
            "exFAT" => ((long)Math.Min(BinaryPrimitives.ReadUInt64LittleEndian(boot[64..]), long.MaxValue / Sector), 12L),
            _ => (0L, 0L)
        };
        return backupAt > 0 && recorded > 0 && hitOffset / Sector - recorded == backupAt ? recorded * Sector : hitOffset;
    }
}

public static class MbrWriter
{
    private const int Sector = 512;

    /// <summary>찾은 파티션들로 새 MBR 섹터를 만든다(장치에 쓰지는 않는다).</summary>
    public static byte[] Build(IReadOnlyList<FoundPartition> parts, long diskBytes)
    {
        if (parts.Count is 0 or > 4) throw new ArgumentException("MBR에는 파티션을 1~4개 넣을 수 있습니다.");
        var ordered = parts.OrderBy(p => p.OffsetBytes).ToList();
        long prevEnd = Sector;
        foreach (var p in ordered)
        {
            if (p.OffsetBytes % Sector != 0 || p.OffsetBytes < prevEnd)
                throw new ArgumentException("파티션이 겹치거나 시작 위치가 올바르지 않습니다.");
            if (p.SizeBytes <= 0 || p.OffsetBytes + p.SizeBytes > diskBytes)
                throw new ArgumentException("파티션이 디스크 범위를 벗어납니다.");
            if ((p.OffsetBytes + p.SizeBytes) / Sector > uint.MaxValue)
                throw new ArgumentException("MBR은 2TB를 넘는 위치를 표현할 수 없습니다.");
            prevEnd = p.OffsetBytes + p.SizeBytes;
        }

        var mbr = new byte[Sector];
        BinaryPrimitives.WriteUInt32LittleEndian(mbr.AsSpan(440), (uint)Random.Shared.Next(1, int.MaxValue));
        for (int i = 0; i < ordered.Count; i++)
        {
            var e = mbr.AsSpan(446 + i * 16, 16);
            e[1] = 0xFE; e[2] = 0xFF; e[3] = 0xFF;                     // CHS는 LBA 사용 표식
            e[4] = ordered[i].FileSystem == "FAT32" ? (byte)0x0C : (byte)0x07;
            e[5] = 0xFE; e[6] = 0xFF; e[7] = 0xFF;
            BinaryPrimitives.WriteUInt32LittleEndian(e[8..], (uint)(ordered[i].OffsetBytes / Sector));
            BinaryPrimitives.WriteUInt32LittleEndian(e[12..], (uint)(ordered[i].SizeBytes / Sector));
        }
        mbr[510] = 0x55; mbr[511] = 0xAA;
        return mbr;
    }

    /// <summary>
    /// 찾은 파티션으로 파티션 표를 새로 써도 되는지. 표가 비어 있을 때만 허용한다:
    /// 표에 항목이 있으면 이 프로그램이 알아보지 못하는 파티션(ext4 등)이나 GPT일 수 있고, 덮어쓰면 그 정보를 잃는다.
    /// </summary>
    public static bool SafeToRewrite(IReadOnlyList<FoundPartition> currentTable, IReadOnlyList<FoundPartition> found) =>
        currentTable.Count == 0 && found.Count is >= 1 and <= 4 && found.All(p => p.OffsetBytes >= Sector);

    /// <summary>현재 MBR의 파티션 목록. 서명이 없거나 비어 있으면 빈 목록.</summary>
    public static IReadOnlyList<FoundPartition> Read(IBlockDevice dev)
    {
        var list = new List<FoundPartition>();
        if (dev.Length < Sector) return list;
        byte[] mbr = dev.ReadBytes(0, Sector);
        if (mbr[510] != 0x55 || mbr[511] != 0xAA) return list;
        if (BootSectors.Identify(mbr) is not null) return list; // 파티션 없이 바로 파일시스템인 카드(슈퍼플로피)

        for (int i = 0; i < 4; i++)
        {
            var e = mbr.AsSpan(446 + i * 16, 16);
            byte type = e[4];
            long start = (long)BinaryPrimitives.ReadUInt32LittleEndian(e[8..]) * Sector;
            long size = (long)BinaryPrimitives.ReadUInt32LittleEndian(e[12..]) * Sector;
            if (type == 0 || size == 0) continue;
            string fs = type switch
            {
                0x0B or 0x0C => "FAT32", 0x07 => "exFAT/NTFS", 0xEE => "GPT", 0x06 or 0x0E => "FAT16",
                _ => $"종류 0x{type:X2}"
            };
            list.Add(new FoundPartition(start, size, fs));
        }
        return list;
    }
}
