namespace SdCardCheck.Core.Recovery.Carving;

public sealed class JpegFormat : ICarveFormat
{
    private const long Max = 100L << 20;
    public string Name => "JPEG 사진";

    public bool Match(ReadOnlySpan<byte> h) => h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF;

    public CarveHit? Measure(DeviceReader r, long start)
    {
        long pos = start + 2;
        long limit = Math.Min(r.Length, start + Max);
        bool sawScan = false;
        while (pos < limit)
        {
            if (r.ByteAt(pos) != 0xFF) return null;
            int marker = r.ByteAt(pos + 1);
            if (marker < 0) return null;
            if (marker == 0xFF) { pos++; continue; }                       // 채움 바이트
            if (marker == 0xD9) return sawScan ? new CarveHit(pos + 2 - start, "jpg") : null;
            if (marker is 0x00 or 0xD8 or 0x01 || marker is >= 0xD0 and <= 0xD7) return null;

            long len = r.U16BE(pos + 2);
            if (len < 2) return null;
            pos += 2 + len;
            if (marker != 0xDA) continue;

            // 스캔 데이터: 다음 마커(FF 뒤에 00·RSTn이 아닌 값)가 나올 때까지 건너뛴다
            sawScan = true;
            while (true)
            {
                long ff = r.IndexOf([0xFF], pos, limit - pos);
                if (ff < 0) return null;
                int next = r.ByteAt(ff + 1);
                if (next < 0) return null;
                if (next == 0x00 || next is >= 0xD0 and <= 0xD7) { pos = ff + 2; continue; }
                if (next == 0xFF) { pos = ff + 1; continue; }
                pos = ff;
                break;
            }
        }
        return null;
    }
}

public sealed class PngFormat : ICarveFormat
{
    private const long Max = 256L << 20;
    private static readonly byte[] Sig = [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A];
    public string Name => "PNG 이미지";

    public bool Match(ReadOnlySpan<byte> h) => h[..8].SequenceEqual(Sig);

    public CarveHit? Measure(DeviceReader r, long start)
    {
        long pos = start + 8;
        long limit = Math.Min(r.Length, start + Max);
        Span<byte> type = stackalloc byte[4];
        bool first = true;
        while (pos + 12 <= limit)
        {
            long len = r.U32BE(pos);
            if (len < 0 || len > int.MaxValue || !r.TryRead(pos + 4, type)) return null;
            foreach (byte c in type)
                if (!(c is >= (byte)'A' and <= (byte)'Z' or >= (byte)'a' and <= (byte)'z')) return null;
            if (first && !type.SequenceEqual("IHDR"u8)) return null;
            first = false;
            pos += 12 + len;
            if (type.SequenceEqual("IEND"u8)) return pos <= limit ? new CarveHit(pos - start, "png") : null;
        }
        return null;
    }
}

public sealed class GifFormat : ICarveFormat
{
    private const long Max = 100L << 20;
    public string Name => "GIF 이미지";

    public bool Match(ReadOnlySpan<byte> h) => h[..6].SequenceEqual("GIF89a"u8) || h[..6].SequenceEqual("GIF87a"u8);

    public CarveHit? Measure(DeviceReader r, long start)
    {
        long limit = Math.Min(r.Length, start + Max);
        int flags = r.ByteAt(start + 10);
        if (flags < 0) return null;
        long pos = start + 13 + ColorTableBytes(flags);
        bool sawImage = false;

        while (pos < limit)
        {
            int b = r.ByteAt(pos);
            switch (b)
            {
                case 0x3B:
                    return sawImage ? new CarveHit(pos + 1 - start, "gif") : null;
                case 0x21:                                   // 확장 블록: 레이블 + 하위 블록들
                    pos = SkipSubBlocks(r, pos + 2, limit);
                    break;
                case 0x2C:                                   // 이미지: 기술자 9바이트 + 색상표 + LZW 코드 크기 + 하위 블록들
                    int lf = r.ByteAt(pos + 9);
                    if (lf < 0) return null;
                    sawImage = true;
                    pos = SkipSubBlocks(r, pos + 10 + ColorTableBytes(lf) + 1, limit);
                    break;
                default:
                    return null;
            }
            if (pos < 0) return null;
        }
        return null;
    }

    private static int ColorTableBytes(int flags) => (flags & 0x80) != 0 ? 3 << ((flags & 7) + 1) : 0;

    private static long SkipSubBlocks(DeviceReader r, long pos, long limit)
    {
        while (pos < limit)
        {
            int size = r.ByteAt(pos);
            if (size < 0) return -1;
            pos += 1 + size;
            if (size == 0) return pos;
        }
        return -1;
    }
}

public sealed class BmpFormat : ICarveFormat
{
    public string Name => "BMP 이미지";

    public bool Match(ReadOnlySpan<byte> h)
    {
        if (h[0] != (byte)'B' || h[1] != (byte)'M') return false;
        uint size = BitConverter.ToUInt32(h[2..]);
        uint reserved = BitConverter.ToUInt32(h[6..]);
        uint dataOffset = BitConverter.ToUInt32(h[10..]);
        ushort dib = BitConverter.ToUInt16(h[14..]);
        return reserved == 0 && size is >= 58 and <= 512 << 20 && dataOffset >= 26 && dataOffset < size
               && dib is 12 or 40 or 52 or 56 or 108 or 124;
    }

    public CarveHit? Measure(DeviceReader r, long start)
    {
        long size = r.U32LE(start + 2);
        return size > 0 && start + size <= r.Length ? new CarveHit(size, "bmp") : null;
    }
}

/// <summary>TIFF와 TIFF 구조를 쓰는 카메라 RAW(CR2, NEF, ARW, DNG).</summary>
public sealed class TiffFormat : ICarveFormat
{
    private const long Max = 512L << 20;
    private const int MaxIfds = 64, MaxEntries = 2000, MaxArray = 200_000;
    public string Name => "TIFF·카메라 RAW";

    public bool Match(ReadOnlySpan<byte> h) =>
        h[0] == 0x49 && h[1] == 0x49 && h[2] == 0x2A && h[3] == 0x00 ||
        h[0] == 0x4D && h[1] == 0x4D && h[2] == 0x00 && h[3] == 0x2A;

    public CarveHit? Measure(DeviceReader r, long start)
    {
        bool le = r.ByteAt(start) == 0x49;
        long limit = Math.Min(Max, r.Length - start);
        long U16(long p) => le ? r.U16LE(start + p) : r.U16BE(start + p);
        long U32(long p) => le ? r.U32LE(start + p) : r.U32BE(start + p);

        long end = 8;
        string ext = "tif";
        bool sawPixels = false;
        var pending = new Queue<long>();
        var seen = new HashSet<long>();
        long firstIfd = U32(4);
        if (firstIfd < 8) return null;
        pending.Enqueue(firstIfd);
        if (r.ByteAt(start + 8) == 'C' && r.ByteAt(start + 9) == 'R') ext = "cr2";

        while (pending.Count > 0 && seen.Count < MaxIfds)
        {
            long ifd = pending.Dequeue();
            if (ifd <= 0 || ifd >= limit || !seen.Add(ifd)) continue;
            long count = U16(ifd);
            if (count is <= 0 or > MaxEntries)
            {
                if (seen.Count == 1) return null; // 첫 IFD부터 깨졌으면 TIFF가 아니다
                continue;
            }
            end = Math.Max(end, ifd + 2 + count * 12 + 4);

            long[]? offsets = null, sizes = null;
            for (int i = 0; i < count; i++)
            {
                long e = ifd + 2 + i * 12L;
                long tag = U16(e), type = U16(e + 2), n = U32(e + 4);
                if (tag < 0 || n < 0) return null;
                int unit = type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 or 13 => 4, 5 or 10 or 12 => 8, _ => 0 };
                if (unit == 0) continue;
                long bytes = unit * n;
                long dataAt = bytes <= 4 ? e + 8 : U32(e + 8);
                if (dataAt < 0) return null;
                if (bytes > 4) { if (dataAt + bytes > limit) return null; end = Math.Max(end, dataAt + bytes); }

                long[] Values()
                {
                    int take = (int)Math.Min(n, MaxArray);
                    var v = new long[take];
                    for (int k = 0; k < take; k++)
                        v[k] = unit == 2 ? U16(dataAt + k * 2L) : U32(dataAt + k * 4L);
                    return v;
                }

                switch (tag)
                {
                    case 273 or 324 when unit is 2 or 4: offsets = Values(); break;   // Strip/Tile offsets
                    case 279 or 325 when unit is 2 or 4: sizes = Values(); break;     // Strip/Tile byte counts
                    case 513 when unit == 4:                                           // 내장 JPEG
                        offsets = [.. offsets ?? [], U32(e + 8)]; break;
                    case 514 when unit == 4:
                        sizes = [.. sizes ?? [], U32(e + 8)]; break;
                    case 330 or 34665 or 34853 when unit == 4:                         // SubIFD, EXIF, GPS
                        foreach (long sub in Values()) pending.Enqueue(sub);
                        break;
                    case 50706: ext = "dng"; break;                                    // DNGVersion
                    case 271 when type == 2 && ext == "tif":                           // Make
                        var make = new byte[(int)Math.Min(bytes, 16)];
                        if (r.TryRead(start + dataAt, make))
                        {
                            string m = System.Text.Encoding.ASCII.GetString(make).ToUpperInvariant();
                            if (m.StartsWith("NIKON")) ext = "nef";
                            else if (m.StartsWith("SONY")) ext = "arw";
                        }
                        break;
                }
            }
            if (offsets is not null && sizes is not null)
            {
                for (int k = 0; k < Math.Min(offsets.Length, sizes.Length); k++)
                {
                    if (offsets[k] <= 0 || sizes[k] <= 0) continue;
                    if (offsets[k] + sizes[k] > limit) return null;
                    end = Math.Max(end, offsets[k] + sizes[k]);
                    sawPixels = true;
                }
            }
            long next = U32(ifd + 2 + count * 12);
            if (next > 0) pending.Enqueue(next);
        }
        return sawPixels && end > 256 ? new CarveHit(end, ext) : null;
    }
}
