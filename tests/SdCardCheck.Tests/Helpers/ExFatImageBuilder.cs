using System.Buffers.Binary;
using System.Text;
using SdCardCheck.Core.IO;
using SdCardCheck.Core.Recovery;

namespace SdCardCheck.Tests.Helpers;

/// <summary>테스트용 최소 exFAT 볼륨을 만든다(512바이트 섹터, 4KB 클러스터).</summary>
public sealed class ExFatImageBuilder
{
    public const int Sector = 512;
    public const int ClusterSize = 4096;
    public const uint FatOffsetSectors = 128;
    public const uint ClusterHeapOffsetSectors = 256;
    public const uint RootCluster = 4;

    private readonly IBlockDevice _dev;
    private readonly long _partOffset;
    private readonly Dictionary<uint, List<byte>> _dirs = new() { [RootCluster] = [] };
    private uint _nextCluster = 5;

    public ExFatImageBuilder(IBlockDevice dev, long partOffset, long partBytes)
    {
        _dev = dev;
        _partOffset = partOffset;
        uint clusterCount = (uint)((partBytes / Sector - ClusterHeapOffsetSectors) / (ClusterSize / Sector));

        var region = new byte[12 * Sector];
        var bs = region.AsSpan(0, Sector);
        bs[0] = 0xEB; bs[1] = 0x76; bs[2] = 0x90;
        Encoding.ASCII.GetBytes("EXFAT   ").CopyTo(bs[3..]);
        BinaryPrimitives.WriteUInt64LittleEndian(bs[64..], (ulong)(partOffset / Sector));
        BinaryPrimitives.WriteUInt64LittleEndian(bs[72..], (ulong)(partBytes / Sector));
        BinaryPrimitives.WriteUInt32LittleEndian(bs[80..], FatOffsetSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(bs[84..], 64);
        BinaryPrimitives.WriteUInt32LittleEndian(bs[88..], ClusterHeapOffsetSectors);
        BinaryPrimitives.WriteUInt32LittleEndian(bs[92..], clusterCount);
        BinaryPrimitives.WriteUInt32LittleEndian(bs[96..], RootCluster);
        BinaryPrimitives.WriteUInt32LittleEndian(bs[100..], 0x12345678);
        BinaryPrimitives.WriteUInt16LittleEndian(bs[104..], 0x0100);
        bs[108] = 9;  // 2^9 = 512
        bs[109] = 3;  // 2^3 섹터 = 4KB
        bs[110] = 1;
        bs[111] = 0x80;
        for (int s = 0; s <= 8; s++) { region[s * Sector + 510] = 0x55; region[s * Sector + 511] = 0xAA; }
        uint checksum = BootSectors.ExFatChecksum(region.AsSpan(0, 11 * Sector));
        for (int i = 0; i < Sector; i += 4)
            BinaryPrimitives.WriteUInt32LittleEndian(region.AsSpan(11 * Sector + i), checksum);

        dev.Write(partOffset, region);
        dev.Write(partOffset + 12 * Sector, region);

        // FAT: 미디어 표식 + 루트 디렉터리 체인 끝
        var fat = new byte[Sector];
        BinaryPrimitives.WriteUInt32LittleEndian(fat.AsSpan(0), 0xFFFFFFF8);
        BinaryPrimitives.WriteUInt32LittleEndian(fat.AsSpan(4), 0xFFFFFFFF);
        BinaryPrimitives.WriteUInt32LittleEndian(fat.AsSpan((int)RootCluster * 4), 0xFFFFFFFF);
        dev.Write(partOffset + FatOffsetSectors * Sector, fat);
    }

    public long ClusterOffset(uint cluster) =>
        _partOffset + ClusterHeapOffsetSectors * Sector + (long)(cluster - 2) * ClusterSize;

    /// <summary>폴더(클러스터 1개)를 추가하고 그 클러스터 번호를 돌려준다. deleted면 '사용 중' 비트를 끈다.</summary>
    public uint AddDirectory(string name, bool deleted = false, uint parent = RootCluster)
    {
        uint first = _nextCluster++;
        _dirs[first] = [];
        AddEntry(parent, name, first, ClusterSize, 0x10, deleted);
        return first;
    }

    /// <summary>파일을 추가한다(기본은 루트). deleted면 디렉터리 항목의 '사용 중' 비트를 끈다(데이터는 남는다).</summary>
    public void AddFile(string name, byte[] content, bool deleted = false, uint parent = RootCluster)
    {
        uint first = _nextCluster;
        int clusters = Math.Max(1, (content.Length + ClusterSize - 1) / ClusterSize);
        _nextCluster += (uint)clusters;
        var data = new byte[clusters * ClusterSize];
        content.CopyTo(data, 0);
        _dev.Write(ClusterOffset(first), data);
        AddEntry(parent, name, first, content.Length, 0x20, deleted);
    }

    private void AddEntry(uint parent, string name, uint first, long length, ushort attr, bool deleted)
    {

        int nameEntries = (name.Length + 14) / 15;
        var set = new byte[32 * (2 + nameEntries)];
        set[0] = 0x85;                               // File
        set[1] = (byte)(1 + nameEntries);            // SecondaryCount
        BinaryPrimitives.WriteUInt16LittleEndian(set.AsSpan(4), attr);          // Archive(0x20) 또는 Directory(0x10)
        BinaryPrimitives.WriteUInt32LittleEndian(set.AsSpan(12), DosTime(new DateTime(2026, 12, 1, 10, 30, 0)));
        set[32] = 0xC0;                              // Stream Extension
        set[33] = 0x03;                              // AllocationPossible | NoFatChain (연속 할당)
        set[35] = (byte)name.Length;
        BinaryPrimitives.WriteUInt64LittleEndian(set.AsSpan(32 + 8), (ulong)length);   // ValidDataLength
        BinaryPrimitives.WriteUInt32LittleEndian(set.AsSpan(32 + 20), first);
        BinaryPrimitives.WriteUInt64LittleEndian(set.AsSpan(32 + 24), (ulong)length);  // DataLength
        for (int e = 0; e < nameEntries; e++)
        {
            int o = 64 + e * 32;
            set[o] = 0xC1;                           // File Name
            string part = name.Substring(e * 15, Math.Min(15, name.Length - e * 15));
            Encoding.Unicode.GetBytes(part).CopyTo(set, o + 2);
        }
        if (deleted)
            for (int o = 0; o < set.Length; o += 32) set[o] &= 0x7F;
        _dirs[parent].AddRange(set);
        var dir = new byte[ClusterSize];
        _dirs[parent].CopyTo(dir);
        _dev.Write(ClusterOffset(parent), dir);
    }

    private static uint DosTime(DateTime t) =>
        (uint)(((t.Year - 1980) << 25) | (t.Month << 21) | (t.Day << 16) | (t.Hour << 11) | (t.Minute << 5) | (t.Second / 2));
}
