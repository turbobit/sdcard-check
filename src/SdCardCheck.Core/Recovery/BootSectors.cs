using System.Buffers.Binary;
using System.Text;

namespace SdCardCheck.Core.Recovery;

/// <summary>부트섹터 판별과 필드 해석(FAT32, exFAT, NTFS).</summary>
public static class BootSectors
{
    private static bool HasSignature(ReadOnlySpan<byte> s) => s.Length >= 512 && s[510] == 0x55 && s[511] == 0xAA;
    private static bool Tag(ReadOnlySpan<byte> s, int at, string text) =>
        s.Length >= at + text.Length && s.Slice(at, text.Length).SequenceEqual(Encoding.ASCII.GetBytes(text));
    private static bool IsPowerOfTwo(int v) => v > 0 && (v & (v - 1)) == 0;

    public static bool IsFat32(ReadOnlySpan<byte> s)
    {
        if (!HasSignature(s) || !Tag(s, 82, "FAT32   ")) return false;
        int bps = BinaryPrimitives.ReadUInt16LittleEndian(s[11..]);
        return bps is 512 or 1024 or 2048 or 4096
               && IsPowerOfTwo(s[13])
               && BinaryPrimitives.ReadUInt16LittleEndian(s[14..]) >= 1
               && s[16] is 1 or 2
               && BinaryPrimitives.ReadUInt32LittleEndian(s[32..]) > 0
               && BinaryPrimitives.ReadUInt32LittleEndian(s[36..]) > 0
               && BinaryPrimitives.ReadUInt32LittleEndian(s[44..]) >= 2;
    }

    public static bool IsExFat(ReadOnlySpan<byte> s)
    {
        if (!HasSignature(s) || !Tag(s, 3, "EXFAT   ")) return false;
        if (s.Slice(11, 53).IndexOfAnyExcept((byte)0) >= 0) return false;
        int sectorShift = s[108], clusterShift = s[109];
        return sectorShift is >= 9 and <= 12 && clusterShift <= 25 - sectorShift
               && BinaryPrimitives.ReadUInt64LittleEndian(s[72..]) > 0
               && BinaryPrimitives.ReadUInt32LittleEndian(s[96..]) >= 2;
    }

    public static bool IsNtfs(ReadOnlySpan<byte> s) =>
        HasSignature(s) && Tag(s, 3, "NTFS    ")
        && BinaryPrimitives.ReadUInt16LittleEndian(s[11..]) is 512 or 1024 or 2048 or 4096;

    /// <summary>부트섹터가 말하는 파일시스템 종류와 볼륨 크기(바이트). 알 수 없으면 null.</summary>
    public static (string FileSystem, long SizeBytes)? Identify(ReadOnlySpan<byte> s)
    {
        if (IsFat32(s))
            return ("FAT32", (long)BinaryPrimitives.ReadUInt32LittleEndian(s[32..]) *
                             BinaryPrimitives.ReadUInt16LittleEndian(s[11..]));
        if (IsExFat(s))
        {
            ulong sectors = BinaryPrimitives.ReadUInt64LittleEndian(s[72..]);
            if (sectors > (ulong)(long.MaxValue >> 12)) return null;
            return ("exFAT", (long)sectors << s[108]);
        }
        if (IsNtfs(s))
        {
            ulong sectors = BinaryPrimitives.ReadUInt64LittleEndian(s[40..]);
            if (sectors > (ulong)(long.MaxValue >> 12)) return null;
            return ("NTFS", ((long)sectors + 1) * BinaryPrimitives.ReadUInt16LittleEndian(s[11..]));
        }
        return null;
    }

    /// <summary>exFAT 부트 영역(섹터 0~10) 체크섬. VolumeFlags(106,107)와 PercentInUse(112)는 제외한다.</summary>
    public static uint ExFatChecksum(ReadOnlySpan<byte> elevenSectors)
    {
        uint sum = 0;
        for (int i = 0; i < elevenSectors.Length; i++)
        {
            if (i is 106 or 107 or 112) continue;
            sum = ((sum & 1) != 0 ? 0x80000000u : 0u) + (sum >> 1) + elevenSectors[i];
        }
        return sum;
    }

    /// <summary>exFAT 부트 영역 12섹터가 온전한지(부트섹터 형식 + 체크섬 섹터 일치).</summary>
    public static bool IsValidExFatRegion(ReadOnlySpan<byte> region, int sectorSize)
    {
        if (region.Length < 12 * sectorSize || !IsExFat(region) || (1 << region[108]) != sectorSize) return false;
        uint expected = ExFatChecksum(region[..(11 * sectorSize)]);
        var checksumSector = region.Slice(11 * sectorSize, sectorSize);
        for (int i = 0; i < sectorSize; i += 4)
            if (BinaryPrimitives.ReadUInt32LittleEndian(checksumSector[i..]) != expected) return false;
        return true;
    }
}
