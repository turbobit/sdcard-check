using System.Buffers.Binary;
using SdCardCheck.Core.IO;

namespace SdCardCheck.Core.Recovery.Carving;

public record struct CarveHit(long Length, string Ext);

public record CarvedFile(long Offset, long Length, string Ext);

/// <summary>파일 형식 하나를 헤더로 알아보고, 내부 구조를 따라가 파일 끝을 찾는다.</summary>
public interface ICarveFormat
{
    string Name { get; }

    /// <summary>섹터 첫머리(16바이트 이상)가 이 형식의 시작인지.</summary>
    bool Match(ReadOnlySpan<byte> head);

    /// <summary>start에서 시작하는 파일의 길이. 구조가 깨졌거나 끝을 못 찾으면 null.</summary>
    CarveHit? Measure(DeviceReader r, long start);
}

/// <summary>장치를 작은 조각으로 자주 읽을 때 쓰는 버퍼 리더. 범위를 넘거나 읽기 오류가 나면 "없음"으로 답한다.</summary>
public sealed class DeviceReader(IBlockDevice dev)
{
    private const int BufSize = 1 << 16;
    private readonly byte[] _buf = new byte[BufSize];
    private long _start = -1;
    private int _len;

    public long Length => dev.Length;

    private bool Fill(long pos)
    {
        if (pos < 0 || pos >= dev.Length) return false;
        if (_start >= 0 && pos >= _start && pos < _start + _len) return true;
        long start = pos - pos % 4096;
        try
        {
            _len = dev.ReadFull(start, _buf.AsSpan(0, (int)Math.Min(BufSize, dev.Length - start)));
            _start = start;
        }
        catch (IOException ex) when (!IoErrors.IsDeviceGone(ex))
        {
            _start = -1;
            return false;
        }
        return pos < _start + _len;
    }

    /// <summary>pos의 바이트. 장치 끝을 넘었으면 -1.</summary>
    public int ByteAt(long pos) => Fill(pos) ? _buf[pos - _start] : -1;

    public bool TryRead(long pos, Span<byte> dst)
    {
        for (int i = 0; i < dst.Length;)
        {
            if (!Fill(pos + i)) return false;
            int at = (int)(pos + i - _start);
            int n = Math.Min(dst.Length - i, _len - at);
            _buf.AsSpan(at, n).CopyTo(dst[i..]);
            i += n;
        }
        return true;
    }

    public long U16BE(long pos) { Span<byte> b = stackalloc byte[2]; return TryRead(pos, b) ? BinaryPrimitives.ReadUInt16BigEndian(b) : -1; }
    public long U16LE(long pos) { Span<byte> b = stackalloc byte[2]; return TryRead(pos, b) ? BinaryPrimitives.ReadUInt16LittleEndian(b) : -1; }
    public long U32BE(long pos) { Span<byte> b = stackalloc byte[4]; return TryRead(pos, b) ? BinaryPrimitives.ReadUInt32BigEndian(b) : -1; }
    public long U32LE(long pos) { Span<byte> b = stackalloc byte[4]; return TryRead(pos, b) ? BinaryPrimitives.ReadUInt32LittleEndian(b) : -1; }

    /// <summary>from부터 최대 maxDistance 안에서 pattern이 처음 나오는 위치. 없으면 -1.</summary>
    public long IndexOf(ReadOnlySpan<byte> pattern, long from, long maxDistance)
    {
        long end = Math.Min(dev.Length, from + maxDistance);
        Span<byte> probe = stackalloc byte[pattern.Length];
        for (long pos = from; pos + pattern.Length <= end;)
        {
            if (!Fill(pos)) return -1;
            int at = (int)(pos - _start);
            int avail = _len - at;
            int idx = _buf.AsSpan(at, avail).IndexOf(pattern[0]);
            if (idx < 0) { pos += avail; continue; }
            pos += idx;
            if (pos + pattern.Length > end) return -1;
            if (TryRead(pos, probe) && probe.SequenceEqual(pattern)) return pos;
            pos++;
        }
        return -1;
    }
}
