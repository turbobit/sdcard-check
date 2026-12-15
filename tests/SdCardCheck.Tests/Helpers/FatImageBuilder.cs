using System.Buffers.Binary;
using System.Text;
using SdCardCheck.Core.IO;
using SdCardCheck.Core.Manage;

namespace SdCardCheck.Tests.Helpers;

/// <summary>테스트용 FAT32 볼륨에 파일·폴더를 만들고 지운 흔적을 남긴다.</summary>
public sealed class FatImageBuilder
{
    public const uint Root = 2;
    private readonly IBlockDevice _dev;
    private readonly long _fatStart, _dataStart;
    private readonly int _clusterSize;
    private readonly Dictionary<uint, List<byte>> _dirs = new() { [Root] = [] };
    private uint _next = 3;
    private int _shortSeq;

    public FatImageBuilder(IBlockDevice dev, long partOffset, long partBytes)
    {
        _dev = dev;
        Fat32Formatter.Format(dev, partOffset, partBytes, "");
        var bs = new byte[512];
        dev.Read(partOffset, bs);
        int reserved = BinaryPrimitives.ReadUInt16LittleEndian(bs.AsSpan(14));
        uint fatSize = BinaryPrimitives.ReadUInt32LittleEndian(bs.AsSpan(36));
        _clusterSize = bs[13] * 512;
        _fatStart = partOffset + reserved * 512L;
        _dataStart = _fatStart + 2L * fatSize * 512;
    }

    public int ClusterSize => _clusterSize;
    public long ClusterOffset(uint c) => _dataStart + (c - 2L) * _clusterSize;

    public void SetFat(uint cluster, uint value)
    {
        var b = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(b, value);
        // 섹터 단위로 읽고 써서 실제 장치 제약과 같게 한다
        long pos = _fatStart + cluster * 4L, sector = pos - pos % 512;
        var s = new byte[512];
        _dev.Read(sector, s);
        b.CopyTo(s, (int)(pos - sector));
        _dev.Write(sector, s);
    }

    private uint Allocate(int clusters, bool linkChain)
    {
        uint first = _next;
        _next += (uint)clusters;
        if (linkChain)
            for (uint c = first; c < first + clusters; c++)
                SetFat(c, c == first + clusters - 1 ? 0x0FFFFFFF : c + 1);
        return first;
    }

    public uint AddDirectory(uint parent, string name, bool deleted = false)
    {
        uint cluster = Allocate(1, !deleted);
        _dirs[cluster] = [];
        _dirs[cluster].AddRange(ShortEntry(".          ", 0x10, cluster, 0));
        _dirs[cluster].AddRange(ShortEntry("..         ", 0x10, parent == Root ? 0 : parent, 0));
        AddEntry(parent, name, 0x10, cluster, 0, deleted, true);
        Flush(cluster);
        return cluster;
    }

    /// <param name="deleted">삭제 흔적만 남긴다(항목 첫 바이트 0xE5, FAT 체인 해제, 데이터는 그대로).</param>
    /// <param name="overwritten">삭제 후 그 자리를 다른 파일이 차지한 상황(FAT가 사용 중으로 표시).</param>
    public uint AddFile(uint parent, string name, byte[] content, bool deleted = false, bool longName = true,
        bool overwritten = false)
    {
        int clusters = Math.Max(1, (content.Length + _clusterSize - 1) / _clusterSize);
        uint first = Allocate(clusters, !deleted || overwritten);
        var data = new byte[clusters * _clusterSize];
        content.CopyTo(data, 0);
        _dev.Write(ClusterOffset(first), data);
        AddEntry(parent, name, 0x20, first, (uint)content.Length, deleted, longName);
        return first;
    }

    private void AddEntry(uint parent, string name, byte attr, uint cluster, uint size, bool deleted, bool longName)
    {
        string ext = Path.GetExtension(name).TrimStart('.').ToUpperInvariant();
        ext = new string(ext.Where(c => c < 128).Take(3).ToArray()).PadRight(3);
        string shortName = $"F{++_shortSeq:0000000}{ext}";
        var entries = new List<byte>();
        if (longName)
        {
            int parts = (name.Length + 12) / 13;
            for (int p = parts; p >= 1; p--)
            {
                var e = new byte[32];
                e[0] = (byte)(p | (p == parts ? 0x40 : 0));
                e[11] = 0x0F;
                var chars = new byte[26];
                Array.Fill(chars, (byte)0xFF);
                string piece = name.Substring((p - 1) * 13, Math.Min(13, name.Length - (p - 1) * 13));
                var bytes = Encoding.Unicode.GetBytes(piece.Length < 13 ? piece + "\0" : piece);
                bytes.CopyTo(chars, 0);
                chars.AsSpan(0, 10).CopyTo(e.AsSpan(1));
                chars.AsSpan(10, 12).CopyTo(e.AsSpan(14));
                chars.AsSpan(22, 4).CopyTo(e.AsSpan(28));
                entries.AddRange(e);
            }
        }
        entries.AddRange(ShortEntry(shortName, attr, cluster, size));
        if (deleted)
            for (int i = 0; i < entries.Count; i += 32) entries[i] = 0xE5;
        _dirs[parent].AddRange(entries);
        Flush(parent);
    }

    private static byte[] ShortEntry(string name11, byte attr, uint cluster, uint size)
    {
        var e = new byte[32];
        Encoding.ASCII.GetBytes(name11).CopyTo(e, 0);
        e[11] = attr;
        BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(20), (ushort)(cluster >> 16));
        BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(22), (10 << 11) | (30 << 5));               // 10:30:00
        BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(24), ((2026 - 1980) << 9) | (12 << 5) | 1); // 2026-12-01
        BinaryPrimitives.WriteUInt16LittleEndian(e.AsSpan(26), (ushort)cluster);
        BinaryPrimitives.WriteUInt32LittleEndian(e.AsSpan(28), size);
        return e;
    }

    private void Flush(uint dirCluster)
    {
        var buf = new byte[_clusterSize];
        _dirs[dirCluster].CopyTo(buf);
        _dev.Write(ClusterOffset(dirCluster), buf);
    }
}
