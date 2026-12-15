using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using SdCardCheck.Core.Recovery.Carving;
using SdCardCheck.Tests.Helpers;

namespace SdCardCheck.Tests;

/// <summary>형식별 최소 유효 파일을 만든다.</summary>
internal static class Samples
{
    public static byte[] Rnd(int n, int seed)
    {
        var b = new byte[n];
        new Random(seed).NextBytes(b);
        return b;
    }

    private static byte[] Cat(params byte[][] parts) => parts.SelectMany(p => p).ToArray();
    private static byte[] BE16(int v) => [(byte)(v >> 8), (byte)v];
    private static byte[] BE32(uint v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
    private static byte[] LE32(uint v) => BitConverter.GetBytes(v);
    private static byte[] LE16(int v) => BitConverter.GetBytes((ushort)v);
    private static byte[] A(string s) => Encoding.ASCII.GetBytes(s);

    /// <param name="thumbnail">APP1 안에 넣을 내장 JPEG(썸네일).</param>
    public static byte[] Jpeg(int scanBytes = 3000, byte[]? thumbnail = null, bool eoi = true)
    {
        // 스캔 데이터: FF는 FF00으로, 중간에 RST 마커를 넣어 실제 파일처럼 만든다
        var scan = new List<byte>();
        var rnd = new Random(scanBytes);
        for (int i = 0; i < scanBytes; i++)
        {
            byte b = (byte)rnd.Next(256);
            scan.Add(b);
            if (b == 0xFF) scan.Add(0x00);
            if (i % 500 == 499) { scan.Add(0xFF); scan.Add((byte)(0xD0 + i / 500 % 8)); }
        }
        var app1 = thumbnail is null ? [] : Cat([0xFF, 0xE1], BE16(thumbnail.Length + 2), thumbnail);
        return Cat([0xFF, 0xD8],
            [0xFF, 0xE0], BE16(16), A("JFIF\0"), new byte[9],
            app1,
            [0xFF, 0xDB], BE16(67), new byte[65],
            [0xFF, 0xDA], BE16(8), new byte[6],
            scan.ToArray(),
            eoi ? [0xFF, 0xD9] : []);
    }

    private static byte[] PngChunk(string type, byte[] data) => Cat(BE32((uint)data.Length), A(type), data, new byte[4]);

    public static byte[] Png(uint? fakeIdatLength = null)
    {
        var idat = PngChunk("IDAT", Rnd(2000, 9));
        if (fakeIdatLength is { } fake) BE32(fake).CopyTo(idat, 0);
        return Cat([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], PngChunk("IHDR", new byte[13]), idat, PngChunk("IEND", []));
    }

    public static byte[] Gif()
    {
        var blocks = new List<byte>();
        for (int i = 0; i < 5; i++) { blocks.Add(200); blocks.AddRange(Rnd(200, i)); }
        blocks.Add(0);
        return Cat(A("GIF89a"), LE16(10), LE16(10), [0x80, 0, 0], new byte[6],   // 전역 색상표 2색
            [0x21, 0xF9, 4, 0, 0, 0, 0, 0],                                          // 그래픽 제어 확장
            [0x2C], new byte[8], [0x00], [0x08], blocks.ToArray(), [0x3B]);
    }

    public static byte[] Bmp(int size = 3000)
    {
        var b = Rnd(size, 11);
        A("BM").CopyTo(b, 0);
        LE32((uint)size).CopyTo(b, 2);
        new byte[4].CopyTo(b, 6);
        LE32(54).CopyTo(b, 10);
        LE32(40).CopyTo(b, 14);
        return b;
    }

    private static byte[] Box(string type, byte[] data) => Cat(BE32((uint)data.Length + 8), A(type), data);

    public static byte[] Mp4(string brand = "isom", bool truncated = false)
    {
        var mdat = Box("mdat", Rnd(5000, 12));
        if (truncated) BE32(50_000_000).CopyTo(mdat, 0);
        return Cat(Box("ftyp", Cat(A(brand), new byte[4], A("isomiso2"))), Box("moov", Rnd(800, 13)), Box("free", new byte[8]), mdat);
    }

    public static byte[] Riff(string type, int payload = 4000) =>
        Cat(A("RIFF"), LE32((uint)payload + 4), A(type), Rnd(payload, 14));

    public static byte[] Mp3(int frames = 20)
    {
        // MPEG1 Layer III, 128kbps, 44.1kHz → 프레임 417바이트
        var list = new List<byte>(Cat(A("ID3"), [3, 0, 0, 0, 0, 0, 100], new byte[100]));
        for (int i = 0; i < frames; i++)
        {
            var frame = new byte[417];   // 0으로 채워 뒤에 가짜 프레임 헤더가 이어지지 않게 한다
            frame[0] = 0xFF; frame[1] = 0xFB; frame[2] = 0x90; frame[3] = 0x00;
            list.AddRange(frame);
        }
        return list.ToArray();
    }

    public static byte[] Pdf(bool incremental = false)
    {
        string body = "%PDF-1.7\n1 0 obj\n<< /Type /Catalog >>\nendobj\n" + new string('x', 3000) + "\nstartxref\n9\n%%EOF\n";
        if (incremental) body += "2 0 obj\n<< /Extra true >>\nendobj\nstartxref\n3100\n%%EOF\n";
        return A(body);
    }

    public static byte[] Zip(params (string name, int size)[] entries)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            foreach (var (name, size) in entries)
            {
                // CompressionLevel.NoCompression + 탐색 가능한 스트림 → 크기가 로컬 헤더에 적힌다
                var e = zip.CreateEntry(name, CompressionLevel.NoCompression);
                using var s = e.Open();
                s.Write(Rnd(size, size));
            }
        }
        return ms.ToArray();
    }

    /// <summary>스트리밍으로 만든 ZIP: 크기가 데이터 뒤(data descriptor)에 적힌다.</summary>
    public static byte[] ZipStreamed()
    {
        using var ms = new MemoryStream();
        using (var forwardOnly = new ForwardOnlyStream(ms))
        using (var zip = new ZipArchive(forwardOnly, ZipArchiveMode.Create, true))
        {
            using var s = zip.CreateEntry("data.bin", CompressionLevel.NoCompression).Open();
            s.Write(Rnd(3000, 21));
        }
        return ms.ToArray();
    }

    private sealed class ForwardOnlyStream(Stream inner) : Stream
    {
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => inner.Position; set => throw new NotSupportedException(); }
        public override void Flush() => inner.Flush();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => inner.Write(buffer, offset, count);
    }

    public static byte[] Tiff(string? make = null, bool dng = false)
    {
        // II*\0, IFD는 8에, 픽셀 스트립은 1000에 3000바이트
        var entries = new List<byte[]>();
        byte[] Entry(int tag, int type, uint count, uint value) => Cat(LE16(tag), LE16(type), LE32(count), LE32(value));
        entries.Add(Entry(256, 4, 1, 100));
        entries.Add(Entry(257, 4, 1, 30));
        if (make is not null) entries.Add(Entry(271, 2, 12, 500));
        entries.Add(Entry(273, 4, 1, 1000));
        entries.Add(Entry(279, 4, 1, 3000));
        if (dng) entries.Add(Entry(50706, 1, 4, 0x00000401));
        var file = new byte[4000];
        Cat(A("II"), LE16(42), LE32(8)).CopyTo(file, 0);
        Cat(LE16(entries.Count), Cat(entries.ToArray()), LE32(0)).CopyTo(file, 8);
        if (make is not null) A(make.PadRight(12, '\0')).CopyTo(file, 500);
        Rnd(3000, 15).CopyTo(file, 1000);
        return file;
    }
}

public class FileCarverTests
{
    /// <summary>잡음 속 섹터 경계에 파일들을 심은 장치를 만든다.</summary>
    private static (SparseMemoryDevice dev, List<long> offsets) Plant(params byte[][] files)
    {
        long size = 2 << 20;
        foreach (var f in files) size += f.Length + 8192;
        size = (size + 511) / 512 * 512;
        var noise = new byte[size];
        new Random(777).NextBytes(noise);
        // 잡음에 우연히 생긴 섹터 첫머리 시그니처를 없앤다
        for (int s = 0; s < noise.Length; s += 512) noise.AsSpan(s, 16).Fill(0xA5);

        var offsets = new List<long>();
        long pos = 512 * 7;
        foreach (var f in files)
        {
            f.CopyTo(noise, pos);
            offsets.Add(pos);
            pos = (pos + f.Length + 4096 + 511) / 512 * 512;
        }
        var dev = new SparseMemoryDevice(size);
        dev.Write(0, noise);
        dev.ReadOnly = true;
        return (dev, offsets);
    }

    private static List<CarvedFile> Carve(SparseMemoryDevice dev) =>
        FileCarver.Scan(dev, CarveFormats.All, null, CancellationToken.None).ToList();

    private static void AssertExact(byte[] file, string ext)
    {
        var (dev, offsets) = Plant(file);
        using (dev)
        {
            var hit = Assert.Single(Carve(dev));
            Assert.Equal(new CarvedFile(offsets[0], file.Length, ext), hit);
        }
    }

    [Fact] public void JPEG() => AssertExact(Samples.Jpeg(), "jpg");
    [Fact] public void PNG() => AssertExact(Samples.Png(), "png");
    [Fact] public void GIF() => AssertExact(Samples.Gif(), "gif");
    [Fact] public void BMP() => AssertExact(Samples.Bmp(), "bmp");
    [Fact] public void MP4() => AssertExact(Samples.Mp4(), "mp4");
    [Fact] public void MOV() => AssertExact(Samples.Mp4("qt  "), "mov");
    [Fact] public void AVI() => AssertExact(Samples.Riff("AVI "), "avi");
    [Fact] public void WAV() => AssertExact(Samples.Riff("WAVE"), "wav");
    [Fact] public void WEBP() => AssertExact(Samples.Riff("WEBP"), "webp");
    [Fact] public void MP3() => AssertExact(Samples.Mp3(), "mp3");
    [Fact] public void PDF() => AssertExact(Samples.Pdf(), "pdf");
    [Fact] public void PDF_수정_저장본은_마지막_EOF까지() => AssertExact(Samples.Pdf(incremental: true), "pdf");
    [Fact] public void ZIP() => AssertExact(Samples.Zip(("a.txt", 1000), ("b/c.bin", 3000)), "zip");
    [Fact] public void ZIP_스트리밍_생성본() => AssertExact(Samples.ZipStreamed(), "zip");
    [Fact] public void DOCX() => AssertExact(Samples.Zip(("[Content_Types].xml", 300), ("word/document.xml", 2000)), "docx");
    [Fact] public void XLSX() => AssertExact(Samples.Zip(("[Content_Types].xml", 300), ("xl/workbook.xml", 2000)), "xlsx");
    [Fact] public void TIFF() => AssertExact(Samples.Tiff(), "tif");
    [Fact] public void NEF() => AssertExact(Samples.Tiff("NIKON CORP"), "nef");
    [Fact] public void ARW() => AssertExact(Samples.Tiff("SONY"), "arw");
    [Fact] public void DNG() => AssertExact(Samples.Tiff(dng: true), "dng");

    [Fact]
    public void 여러_파일을_순서대로_찾는다()
    {
        byte[][] files = [Samples.Jpeg(), Samples.Mp4(), Samples.Png(), Samples.Pdf(), Samples.Jpeg(1200)];
        var (dev, offsets) = Plant(files);
        using (dev)
        {
            var hits = Carve(dev);
            Assert.Equal(offsets, hits.Select(h => h.Offset));
            Assert.Equal(files.Select(f => (long)f.Length), hits.Select(h => h.Length));
            Assert.Equal(["jpg", "mp4", "png", "pdf", "jpg"], hits.Select(h => h.Ext));
        }
    }

    [Fact]
    public void 사진에_내장된_썸네일은_따로_세지_않는다()
    {
        // 썸네일 JPEG가 섹터 경계에 놓이도록 앞부분 길이를 맞춘다: SOI(2)+APP0(18)+APP1 머리(4) = 24
        var thumb = Samples.Jpeg(700);
        var photo = Samples.Jpeg(6000, thumbnail: Samples.Rnd(512 - 24, 1).Concat(thumb).ToArray());
        var (dev, offsets) = Plant(photo);
        using (dev)
        {
            var hit = Assert.Single(Carve(dev));
            Assert.Equal(new CarvedFile(offsets[0], photo.Length, "jpg"), hit);
        }
    }

    [Fact]
    public void 끝이_잘린_파일은_결과에_넣지_않는다()
    {
        var (dev, _) = Plant(Samples.Jpeg(eoi: false)[..2000], Samples.Mp4(truncated: true), Samples.Png(fakeIdatLength: 0x7FFFFFF0));
        using (dev) Assert.Empty(Carve(dev));
    }

    [Fact]
    public void 프레임이_몇_개_없는_MP3_머리글은_무시한다()
    {
        var (dev, _) = Plant(Samples.Mp3(frames: 3));
        using (dev) Assert.Empty(Carve(dev));
    }

    [Fact]
    public void 길이가_0이거나_아주_작은_장치에서도_예외가_없다()
    {
        using var empty = new SparseMemoryDevice(0);
        Assert.Empty(Carve(empty));
        using var tiny = new SparseMemoryDevice(10);
        Assert.Empty(Carve(tiny));
    }

    [Fact]
    public async Task 머리글만_있고_나머지가_0인_장치에서_끝난다()
    {
        // 각 형식의 머리글 뒤가 전부 0일 때 무한 루프에 빠지지 않는지
        using var dev = new SparseMemoryDevice(4 << 20);
        byte[][] heads =
        [
            [0xFF, 0xD8, 0xFF, 0xE0], Samples.Png()[..8], Encoding.ASCII.GetBytes("GIF89a"),
            [0, 0, 0, 0x18, (byte)'f', (byte)'t', (byte)'y', (byte)'p'], Encoding.ASCII.GetBytes("%PDF-1.4"),
            [0x50, 0x4B, 0x03, 0x04, 20, 0], [0x49, 0x49, 0x2A, 0, 8, 0, 0, 0],
            Encoding.ASCII.GetBytes("ID3\u0003\0\0\0\0\0\0"),
        ];
        for (int i = 0; i < heads.Length; i++)
        {
            var sector = new byte[512];
            heads[i].CopyTo(sector, 0);
            dev.Write(512L * 64 * (i + 1), sector);
        }
        var done = Task.Run(() => Carve(dev));
        Assert.Same(done, await Task.WhenAny(done, Task.Delay(TimeSpan.FromSeconds(20))));
        Assert.Empty(await done);
    }

    [Fact]
    public void 취소하면_중단한다()
    {
        var (dev, _) = Plant(Samples.Jpeg());
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        using (dev)
            Assert.Throws<OperationCanceledException>(() =>
                FileCarver.Scan(dev, CarveFormats.All, null, cts.Token).ToList());
    }

    [Fact]
    public void MP3_프레임_길이_계산()
    {
        Assert.Equal(417, Mp3Format.FrameLength([0xFF, 0xFB, 0x90, 0x00]));   // MPEG1 128k 44.1k
        Assert.Equal(418, Mp3Format.FrameLength([0xFF, 0xFB, 0x92, 0x00]));   // 패딩
        Assert.Equal(0, Mp3Format.FrameLength([0xFF, 0xFB, 0xF0, 0x00]));     // 잘못된 비트레이트
        Assert.Equal(0, Mp3Format.FrameLength([0x00, 0x00, 0x00, 0x00]));
    }
}
