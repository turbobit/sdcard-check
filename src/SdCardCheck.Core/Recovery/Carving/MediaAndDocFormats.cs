using System.Text;

namespace SdCardCheck.Core.Recovery.Carving;

/// <summary>MP4·MOV 등 ISO 미디어 파일: 최상위 박스를 차례로 건너뛰며 끝을 찾는다.</summary>
public sealed class Mp4Format : ICarveFormat
{
    private static readonly HashSet<string> Known =
    [
        "ftyp", "moov", "mdat", "free", "skip", "wide", "uuid", "meta", "moof", "mfra", "sidx", "styp", "pnot",
        "udta", "prfl", "pdin", "ssix", "emsg", "junk", "PICT", "thm ", "prvw"
    ];
    public string Name => "MP4·MOV 동영상";

    public bool Match(ReadOnlySpan<byte> h)
    {
        if (!h.Slice(4, 4).SequenceEqual("ftyp"u8)) return false;
        uint size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(h);
        return size is >= 12 and <= 4096;
    }

    public CarveHit? Measure(DeviceReader r, long start)
    {
        long pos = start;
        bool sawMedia = false;
        Span<byte> type = stackalloc byte[4];
        Span<byte> brand = stackalloc byte[4];
        string ext = r.TryRead(start + 8, brand) && brand.SequenceEqual("qt  "u8) ? "mov" : "mp4";

        for (int boxes = 0; boxes < 100_000 && pos + 8 <= r.Length; boxes++)
        {
            long size = r.U32BE(pos);
            if (size < 0 || !r.TryRead(pos + 4, type)) break;
            string name = Encoding.ASCII.GetString(type);
            if (!Known.Contains(name)) break;
            if (size == 1)
            {
                long hi = r.U32BE(pos + 8), lo = r.U32BE(pos + 12);
                if (hi < 0 || lo < 0 || hi > 0xFFFF) break;
                size = (hi << 32) | lo;
                if (size < 16) break;
            }
            else if (size == 0) break;   // "파일 끝까지"라는 뜻: 끝을 알 수 없으므로 여기서 멈춘다
            else if (size < 8) break;

            if (pos + size > r.Length) return null;   // 잘린 파일
            sawMedia |= name is "moov" or "mdat" or "moof";
            pos += size;
        }
        return sawMedia ? new CarveHit(pos - start, ext) : null;
    }
}

/// <summary>RIFF 컨테이너(AVI, WAV, WEBP): 헤더에 전체 길이가 적혀 있다.</summary>
public sealed class RiffFormat(string formType, string ext, string name) : ICarveFormat
{
    private readonly byte[] _type = Encoding.ASCII.GetBytes(formType);
    public string Name => name;

    public bool Match(ReadOnlySpan<byte> h) => h[..4].SequenceEqual("RIFF"u8) && h.Slice(8, 4).SequenceEqual(_type);

    public CarveHit? Measure(DeviceReader r, long start)
    {
        long size = r.U32LE(start + 4);
        if (size < 12) return null;
        long total = size + 8;
        return start + total <= r.Length ? new CarveHit(total, ext) : null;
    }
}

/// <summary>MP3: ID3v2 태그 뒤의 MPEG 오디오 프레임을 하나씩 따라간다.</summary>
public sealed class Mp3Format : ICarveFormat
{
    private const long Max = 512L << 20;
    private const int MinFrames = 8;
    private static readonly int[] BitratesV1L3 = [0, 32, 40, 48, 56, 64, 80, 96, 112, 128, 160, 192, 224, 256, 320, 0];
    private static readonly int[] BitratesV2L3 = [0, 8, 16, 24, 32, 40, 48, 56, 64, 80, 96, 112, 128, 144, 160, 0];
    private static readonly int[] RatesV1 = [44100, 48000, 32000, 0];
    public string Name => "MP3 음악";

    public bool Match(ReadOnlySpan<byte> h) =>
        h[..3].SequenceEqual("ID3"u8) && h[3] is 2 or 3 or 4 && h[4] != 0xFF
        && (h[6] | h[7] | h[8] | h[9]) < 0x80;

    public CarveHit? Measure(DeviceReader r, long start)
    {
        Span<byte> s = stackalloc byte[4];
        if (!r.TryRead(start + 6, s)) return null;
        long pos = start + 10 + ((long)s[0] << 21 | (long)s[1] << 14 | (long)s[2] << 7 | s[3]);
        long limit = Math.Min(r.Length, start + Max);
        int frames = 0;
        Span<byte> h = stackalloc byte[4];
        while (pos + 4 <= limit && r.TryRead(pos, h))
        {
            int len = FrameLength(h);
            if (len <= 0) break;
            pos += len;
            frames++;
        }
        if (frames < MinFrames) return null;
        return new CarveHit(Math.Min(pos, limit) - start, "mp3");
    }

    /// <summary>MPEG 오디오 Layer III 프레임 길이(바이트). 프레임 헤더가 아니면 0.</summary>
    internal static int FrameLength(ReadOnlySpan<byte> h)
    {
        if (h[0] != 0xFF || (h[1] & 0xE0) != 0xE0) return 0;
        int version = (h[1] >> 3) & 3;      // 3 = MPEG1, 2 = MPEG2, 0 = MPEG2.5
        int layer = (h[1] >> 1) & 3;        // 1 = Layer III
        if (version == 1 || layer != 1) return 0;
        int bitrateIndex = h[2] >> 4, rateIndex = (h[2] >> 2) & 3, padding = (h[2] >> 1) & 1;
        int bitrate = (version == 3 ? BitratesV1L3 : BitratesV2L3)[bitrateIndex] * 1000;
        int rate = RatesV1[rateIndex] >> (version == 3 ? 0 : version == 2 ? 1 : 2);
        if (bitrate == 0 || rate == 0) return 0;
        return (version == 3 ? 144 : 72) * bitrate / rate + padding;
    }
}

/// <summary>PDF: 마지막 %%EOF 표식까지를 파일로 본다(수정 저장된 PDF는 %%EOF가 여러 개다).</summary>
public sealed class PdfFormat : ICarveFormat
{
    private const long Max = 512L << 20;
    private const long Gap = 2L << 20;   // 마지막 %%EOF 뒤로 이만큼 더 찾아보고 없으면 끝으로 본다
    public string Name => "PDF 문서";

    public bool Match(ReadOnlySpan<byte> h) => h[..5].SequenceEqual("%PDF-"u8) && h[5] is >= (byte)'1' and <= (byte)'9';

    public CarveHit? Measure(DeviceReader r, long start)
    {
        long limit = Math.Min(r.Length, start + Max);
        long end = -1;
        long pos = start + 8;
        while (pos < limit)
        {
            long window = end < 0 ? limit - pos : Math.Min(Gap, limit - pos);
            long eof = r.IndexOf("%%EOF"u8, pos, window);
            if (eof < 0) break;
            // 그 사이에 다른 PDF가 시작됐다면 그 앞에서 멈춘다
            if (end >= 0 && r.IndexOf("%PDF-"u8, end, eof - end) >= 0) break;
            end = eof + 5;
            for (int i = 0; i < 2; i++)
                if (r.ByteAt(end) is '\r' or '\n') end++;
            pos = end;
        }
        return end > 0 ? new CarveHit(end - start, "pdf") : null;
    }
}

/// <summary>ZIP과 ZIP 기반 문서(DOCX, XLSX, PPTX 등): 끝 표식(EOCD)을 찾아 그 내용으로 검증한다.</summary>
public sealed class ZipFormat : ICarveFormat
{
    private const long Max = 4L << 30;
    public string Name => "ZIP·오피스 문서";

    public bool Match(ReadOnlySpan<byte> h) =>
        h[0] == 0x50 && h[1] == 0x4B && h[2] == 0x03 && h[3] == 0x04 && h[4] <= 63 && h[5] == 0;

    public CarveHit? Measure(DeviceReader r, long start)
    {
        long limit = Math.Min(r.Length, start + Max);
        string ext = "zip";

        // 로컬 헤더를 따라갈 수 있는 데까지 건너뛴다(크기가 헤더에 적혀 있을 때)
        long pos = start;
        Span<byte> nameBuf = stackalloc byte[32];
        for (int n = 0; n < 1_000_000; n++)
        {
            if (r.U32LE(pos) != 0x04034B50) break;
            long flags = r.U16LE(pos + 6), compSize = r.U32LE(pos + 18);
            long nameLen = r.U16LE(pos + 26), extraLen = r.U16LE(pos + 28);
            if (flags < 0 || compSize < 0 || nameLen < 0 || extraLen < 0) return null;

            var name = nameBuf[..(int)Math.Min(nameLen, nameBuf.Length)];
            if (ext == "zip" && r.TryRead(pos + 30, name))
            {
                string s = Encoding.ASCII.GetString(name);
                if (s.StartsWith("word/")) ext = "docx";
                else if (s.StartsWith("xl/")) ext = "xlsx";
                else if (s.StartsWith("ppt/")) ext = "pptx";
            }
            if ((flags & 8) != 0 || compSize == 0xFFFFFFFF) break;   // 크기가 뒤에 적히는 항목: 여기서부터는 검색
            pos += 30 + nameLen + extraLen + compSize;
            if (pos >= limit) return null;
        }

        // 끝 표식을 찾고, 그 안에 적힌 "중앙 디렉터리 위치 + 크기"가 실제 위치와 맞는지 확인한다
        while (pos < limit)
        {
            long eocd = r.IndexOf([0x50, 0x4B, 0x05, 0x06], pos, limit - pos);
            if (eocd < 0) return null;
            long cdSize = r.U32LE(eocd + 12), cdOffset = r.U32LE(eocd + 16), comment = r.U16LE(eocd + 20);
            if (cdSize >= 0 && cdOffset >= 0 && comment >= 0)
            {
                bool zip64 = cdOffset == 0xFFFFFFFF || cdSize == 0xFFFFFFFF;
                if (zip64 || cdOffset + cdSize == eocd - start)
                {
                    long end = eocd + 22 + comment;
                    return end <= r.Length ? new CarveHit(end - start, ext) : null;
                }
            }
            pos = eocd + 4;
        }
        return null;
    }
}

public static class CarveFormats
{
    /// <summary>지원하는 모든 형식.</summary>
    public static IReadOnlyList<ICarveFormat> All { get; } =
    [
        new JpegFormat(), new PngFormat(), new GifFormat(), new BmpFormat(), new TiffFormat(),
        new Mp4Format(),
        new RiffFormat("AVI ", "avi", "AVI 동영상"), new RiffFormat("WAVE", "wav", "WAV 음성"),
        new RiffFormat("WEBP", "webp", "WEBP 이미지"),
        new Mp3Format(), new PdfFormat(), new ZipFormat(),
    ];
}
