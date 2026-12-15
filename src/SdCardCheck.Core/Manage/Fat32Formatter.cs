using System.Buffers.Binary;
using System.Text;
using SdCardCheck.Core.IO;

namespace SdCardCheck.Core.Manage;

/// <summary>
/// FAT32 파일시스템을 직접 만든다. Windows 기본 포맷은 32GB가 넘는 볼륨의 FAT32를 거부하므로,
/// 큰 카드를 FAT32로 써야 하는 기기(블랙박스, 구형 카메라 등)를 위해 필요하다.
/// </summary>
public static class Fat32Formatter
{
    private const int Sector = 512;
    private const int ReservedSectors = 32;
    private const long MaxBytes = 2L << 40; // 섹터 수가 32비트에 담기는 한계(2TB)

    /// <param name="partitionOffset">장치 안에서 파티션이 시작하는 위치(바이트).</param>
    /// <param name="hiddenSectors">디스크 처음부터 파티션까지의 섹터 수. -1이면 partitionOffset으로 계산.</param>
    public static void Format(IBlockDevice dev, long partitionOffset, long partitionBytes, string label,
        long hiddenSectors = -1)
    {
        if (partitionOffset < 0 || partitionOffset % Sector != 0)
            throw new ArgumentException("파티션 시작 위치가 올바르지 않습니다.");
        if (partitionOffset + partitionBytes > dev.Length)
            throw new ArgumentException("파티션이 장치 범위를 벗어납니다.");
        if (partitionBytes >= MaxBytes)
            throw new ArgumentException("FAT32는 2TB 이상을 지원하지 않습니다.");

        long totalSectors = partitionBytes / Sector;
        int spc = SectorsPerCluster(partitionBytes);

        // Microsoft FAT 규격의 FAT 크기 계산식
        long tmp1 = totalSectors - ReservedSectors;
        long tmp2 = (256L * spc + 2) / 2;
        long fatSectors = (tmp1 + tmp2 - 1) / tmp2;
        long dataSectors = totalSectors - ReservedSectors - 2 * fatSectors;
        long clusters = dataSectors / spc;
        if (clusters < 65525)
            throw new ArgumentException("FAT32로 포맷하기에는 너무 작습니다(약 33MB 이상 필요).");

        string vol = NormalizeLabel(label);
        uint volumeId = (uint)Random.Shared.Next();

        // 부트섹터
        var bs = new byte[Sector];
        bs[0] = 0xEB; bs[1] = 0x58; bs[2] = 0x90;
        Encoding.ASCII.GetBytes("MSDOS5.0").CopyTo(bs, 3);
        BinaryPrimitives.WriteUInt16LittleEndian(bs.AsSpan(11), Sector);
        bs[13] = (byte)spc;
        BinaryPrimitives.WriteUInt16LittleEndian(bs.AsSpan(14), ReservedSectors);
        bs[16] = 2;
        bs[21] = 0xF8;
        BinaryPrimitives.WriteUInt16LittleEndian(bs.AsSpan(24), 63);
        BinaryPrimitives.WriteUInt16LittleEndian(bs.AsSpan(26), 255);
        BinaryPrimitives.WriteUInt32LittleEndian(bs.AsSpan(28),
            (uint)(hiddenSectors >= 0 ? hiddenSectors : partitionOffset / Sector));
        BinaryPrimitives.WriteUInt32LittleEndian(bs.AsSpan(32), (uint)totalSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(bs.AsSpan(36), (uint)fatSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(bs.AsSpan(44), 2);  // 루트 디렉터리 클러스터
        BinaryPrimitives.WriteUInt16LittleEndian(bs.AsSpan(48), 1);  // FSInfo
        BinaryPrimitives.WriteUInt16LittleEndian(bs.AsSpan(50), 6);  // 백업 부트섹터
        bs[64] = 0x80;
        bs[66] = 0x29;
        BinaryPrimitives.WriteUInt32LittleEndian(bs.AsSpan(67), volumeId);
        Encoding.ASCII.GetBytes(vol).CopyTo(bs, 71);
        Encoding.ASCII.GetBytes("FAT32   ").CopyTo(bs, 82);
        bs[510] = 0x55; bs[511] = 0xAA;

        var fsinfo = new byte[Sector];
        BinaryPrimitives.WriteUInt32LittleEndian(fsinfo.AsSpan(0), 0x41615252);
        BinaryPrimitives.WriteUInt32LittleEndian(fsinfo.AsSpan(484), 0x61417272);
        BinaryPrimitives.WriteUInt32LittleEndian(fsinfo.AsSpan(488), (uint)(clusters - 1)); // 빈 클러스터
        BinaryPrimitives.WriteUInt32LittleEndian(fsinfo.AsSpan(492), 3);                    // 다음 빈 클러스터
        BinaryPrimitives.WriteUInt32LittleEndian(fsinfo.AsSpan(508), 0xAA550000);

        var third = new byte[Sector];
        third[510] = 0x55; third[511] = 0xAA;

        // 예약 영역 전체를 비우고 부트섹터 3개와 백업을 쓴다
        var reserved = new byte[ReservedSectors * Sector];
        bs.CopyTo(reserved, 0);
        fsinfo.CopyTo(reserved, Sector);
        third.CopyTo(reserved, 2 * Sector);
        bs.CopyTo(reserved, 6 * Sector);
        fsinfo.CopyTo(reserved, 7 * Sector);
        third.CopyTo(reserved, 8 * Sector);

        // FAT 두 벌(0으로 채우고 첫 엔트리 3개만 설정) → 루트 디렉터리 → 마지막에 부트섹터.
        // 부트섹터를 마지막에 써서, 도중에 실패하면 반쯤 만들어진 파일시스템이 마운트되지 않게 한다.
        long fat1 = partitionOffset + (long)ReservedSectors * Sector;
        long fatBytes = fatSectors * Sector;
        var zero = new byte[1 << 20];
        for (int copy = 0; copy < 2; copy++)
        {
            long start = fat1 + copy * fatBytes;
            for (long off = 0; off < fatBytes; off += zero.Length)
                dev.Write(start + off, zero.AsSpan(0, (int)Math.Min(zero.Length, fatBytes - off)));
            var head = new byte[Sector];
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(0), 0x0FFFFFF8);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(4), 0x0FFFFFFF);
            BinaryPrimitives.WriteUInt32LittleEndian(head.AsSpan(8), 0x0FFFFFFF);
            dev.Write(start, head);
        }

        long root = fat1 + 2 * fatBytes;
        var rootCluster = new byte[spc * Sector];
        if (vol != "NO NAME    ")
        {
            Encoding.ASCII.GetBytes(vol).CopyTo(rootCluster, 0);
            rootCluster[11] = 0x08; // 볼륨 레이블 속성
        }
        dev.Write(root, rootCluster);
        dev.Write(partitionOffset, reserved);
    }

    internal static int SectorsPerCluster(long bytes) => bytes switch
    {
        <= 260L << 20 => 1,
        <= 8L << 30 => 8,
        <= 16L << 30 => 16,
        <= 32L << 30 => 32,
        _ => 64
    };

    /// <summary>FAT 볼륨 레이블 규칙(대문자 ASCII 11자)에 맞춘다.</summary>
    internal static string NormalizeLabel(string label)
    {
        string s = CleanLabel(label);
        return (s.Length == 0 ? "NO NAME" : s).PadRight(11);
    }

    /// <summary>레이블에 쓸 수 있는 글자만 남긴다(없으면 빈 문자열).</summary>
    internal static string CleanLabel(string label)
    {
        var sb = new StringBuilder();
        foreach (char c in label.ToUpperInvariant())
        {
            if (sb.Length == 11) break;
            if (c is >= 'A' and <= 'Z' or >= '0' and <= '9' or ' ' or '_' or '-') sb.Append(c);
        }
        return sb.ToString().Trim();
    }
}
