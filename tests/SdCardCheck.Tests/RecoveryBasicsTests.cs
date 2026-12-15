using System.Buffers.Binary;
using SdCardCheck.Core.IO;
using SdCardCheck.Core.Manage;
using SdCardCheck.Core.Recovery;
using SdCardCheck.Tests.Helpers;

namespace SdCardCheck.Tests;

public class ImageBackupTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sdcheck_img_").FullName;
    public void Dispose() => Directory.Delete(_dir, true);
    private string Img => Path.Combine(_dir, "card.img");

    private static SparseMemoryDevice RandomDevice(long size, int seed = 1)
    {
        var dev = new SparseMemoryDevice(size);
        var data = new byte[size];
        new Random(seed).NextBytes(data);
        dev.Write(0, data);
        return dev;
    }

    [Fact]
    public async Task 백업_이미지는_원본과_바이트까지_같다()
    {
        using var src = RandomDevice((3 << 20) + 512);
        src.ReadOnly = true;
        var r = await ImageBackup.BackupAsync(src, Img, null, CancellationToken.None);
        Assert.Equal(src.Length, r.Bytes);
        Assert.Equal(0, r.BadBlocks);
        Assert.Equal(src.Snapshot(0, (int)src.Length), File.ReadAllBytes(Img));
    }

    private sealed class BadSpotDevice(IBlockDevice inner, long badStart, long badEnd) : IBlockDevice
    {
        public long Length => inner.Length;
        public int SectorSize => 512;
        public int Read(long offset, Span<byte> buffer) =>
            offset < badEnd && offset + buffer.Length > badStart
                ? throw new IOException("CRC", unchecked((int)0x80070017))
                : inner.Read(offset, buffer);
        public void Write(long offset, ReadOnlySpan<byte> buffer) => throw new NotSupportedException();
        public void Dispose() { }
    }

    [Fact]
    public async Task 읽지_못한_부분만_0으로_채우고_나머지는_살린다()
    {
        using var good = RandomDevice(2 << 20);
        using var src = new BadSpotDevice(good, 0x80000, 0x80000 + 512);
        var r = await ImageBackup.BackupAsync(src, Img, null, CancellationToken.None);
        var img = File.ReadAllBytes(Img);
        var expected = good.Snapshot(0, 2 << 20);

        Assert.Equal(1, r.BadBlocks);
        Assert.All(img[0x80000..(0x80000 + 4096)], b => Assert.Equal(0, b));       // 불량 4KB 조각은 0
        Assert.Equal(expected[..0x80000], img[..0x80000]);                          // 같은 1MB 블록의 앞부분은 살아 있다
        Assert.Equal(expected[(0x80000 + 4096)..], img[(0x80000 + 4096)..]);
    }

    [Fact]
    public async Task 취소하면_만들다_만_이미지를_지운다()
    {
        using var src = RandomDevice(4 << 20);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ImageBackup.BackupAsync(src, Img, null, cts.Token));
        Assert.False(File.Exists(Img));
    }

    [Fact]
    public async Task 복원하면_장치_내용이_이미지와_같아진다()
    {
        var data = new byte[(1 << 20) + 300];   // 섹터 배수가 아닌 이미지
        new Random(3).NextBytes(data);
        File.WriteAllBytes(Img, data);
        using var dst = new SparseMemoryDevice(2 << 20);
        await ImageBackup.RestoreAsync(Img, dst, null, CancellationToken.None);
        Assert.Equal(data, dst.Snapshot(0, data.Length));
    }

    [Fact]
    public async Task 이미지가_장치보다_크면_복원을_거부한다()
    {
        File.WriteAllBytes(Img, new byte[2 << 20]);
        using var dst = new SparseMemoryDevice(1 << 20);
        await Assert.ThrowsAsync<ArgumentException>(() => ImageBackup.RestoreAsync(Img, dst, null, CancellationToken.None));
        Assert.Equal(0, dst.BytesWritten);
    }
}

public class BootSectorRepairTests
{
    private const long Size = 64L << 20;

    private static SparseMemoryDevice Fat32Device(long partOffset = 0)
    {
        var dev = new SparseMemoryDevice(partOffset + Size);
        Fat32Formatter.Format(dev, partOffset, Size, "CARD");
        return dev;
    }

    [Fact]
    public void 정상_FAT32는_정상으로_판정()
    {
        using var dev = Fat32Device();
        var r = BootSectorRepair.Inspect(dev, 0);
        Assert.Equal(BootState.정상, r.State);
        Assert.Equal("FAT32", r.FileSystem);
    }

    [Fact]
    public void 부트섹터가_지워진_FAT32를_백업으로_되살린다()
    {
        using var dev = Fat32Device(1 << 20);
        var original = dev.Snapshot(1 << 20, 3 * 512);
        dev.Write(1 << 20, new byte[3 * 512].Select((_, i) => (byte)(i * 7)).ToArray());

        Assert.Equal(BootState.손상_백업있음, BootSectorRepair.Inspect(dev, 1 << 20).State);
        BootSectorRepair.Repair(dev, 1 << 20);

        Assert.Equal(original, dev.Snapshot(1 << 20, 3 * 512));
        Assert.Equal(BootState.정상, BootSectorRepair.Inspect(dev, 1 << 20).State);
    }

    [Fact]
    public void 백업까지_깨졌으면_복구불가이고_아무것도_쓰지_않는다()
    {
        using var dev = Fat32Device();
        dev.Write(0, new byte[16 * 512]);
        long before = dev.BytesWritten;
        Assert.Equal(BootState.손상_복구불가, BootSectorRepair.Inspect(dev, 0).State);
        Assert.Throws<InvalidOperationException>(() => BootSectorRepair.Repair(dev, 0));
        Assert.Equal(before, dev.BytesWritten);
    }

    [Fact]
    public void 정상인_부트섹터는_복구하지_않는다()
    {
        using var dev = Fat32Device();
        long before = dev.BytesWritten;
        Assert.Throws<InvalidOperationException>(() => BootSectorRepair.Repair(dev, 0));
        Assert.Equal(before, dev.BytesWritten);
    }

    [Fact]
    public void exFAT_정상_판정과_백업_복구()
    {
        using var dev = new SparseMemoryDevice(Size);
        _ = new ExFatImageBuilder(dev, 0, Size);
        Assert.Equal(BootState.정상, BootSectorRepair.Inspect(dev, 0).State);
        Assert.Equal("exFAT", BootSectorRepair.Inspect(dev, 0).FileSystem);

        var original = dev.Snapshot(0, 12 * 512);
        dev.Write(0, new byte[512]);                                   // 주 부트섹터만 날아감
        Assert.Equal(BootState.손상_백업있음, BootSectorRepair.Inspect(dev, 0).State);
        BootSectorRepair.Repair(dev, 0);
        Assert.Equal(original, dev.Snapshot(0, 12 * 512));
    }

    [Fact]
    public void exFAT_체크섬이_틀린_백업은_믿지_않는다()
    {
        using var dev = new SparseMemoryDevice(Size);
        _ = new ExFatImageBuilder(dev, 0, Size);
        dev.Write(0, new byte[512]);
        var b = dev.Snapshot(13 * 512, 512);
        b[100] ^= 0xFF;                                                // 백업 영역의 확장 부트섹터 변조
        dev.Write(13 * 512, b);
        Assert.Equal(BootState.손상_복구불가, BootSectorRepair.Inspect(dev, 0).State);
    }

    [Fact]
    public void 장치_범위_밖이나_빈_장치도_예외없이_판정한다()
    {
        using var empty = new SparseMemoryDevice(0);
        Assert.Equal(BootState.알수없음, BootSectorRepair.Inspect(empty, 0).State);
        using var tiny = new SparseMemoryDevice(1024);
        Assert.Equal(BootState.손상_복구불가, BootSectorRepair.Inspect(tiny, 0).State);
        using var dev = Fat32Device();
        Assert.Equal(BootState.알수없음, BootSectorRepair.Inspect(dev, Size * 2).State);
    }
}

public class PartitionFinderTests
{
    [Fact]
    public void 파티션_테이블이_지워져도_부트섹터로_파티션을_찾는다()
    {
        const long size = 64L << 20;
        using var dev = new SparseMemoryDevice(200L << 20);
        Fat32Formatter.Format(dev, 1 << 20, size, "A");
        _ = new ExFatImageBuilder(dev, 80L << 20, size);

        var found = PartitionFinder.Scan(dev, 0, null, CancellationToken.None);

        Assert.Equal(2, found.Count);   // 백업 부트섹터(6·12섹터 뒤)는 중복으로 세지 않는다
        Assert.Equal(new FoundPartition(1 << 20, size, "FAT32"), found[0]);
        Assert.Equal(new FoundPartition(80L << 20, size, "exFAT"), found[1]);
    }

    [Fact]
    public void 장치보다_큰_크기를_주장하는_부트섹터는_무시한다()
    {
        using var big = new SparseMemoryDevice(64L << 20);
        Fat32Formatter.Format(big, 0, 64L << 20, "A");
        using var small = new SparseMemoryDevice(8L << 20);
        small.Write(1 << 20, big.Snapshot(0, 512));   // 예전 포맷의 잔해
        Assert.Empty(PartitionFinder.Scan(small, 0, null, CancellationToken.None));
    }

    [Fact]
    public void 빈_장치와_쓰레기_데이터에서_예외없이_빈_결과()
    {
        using var empty = new SparseMemoryDevice(0);
        Assert.Empty(PartitionFinder.Scan(empty, 0, null, CancellationToken.None));
        using var junk = new SparseMemoryDevice(3 << 20);
        var data = new byte[3 << 20];
        new Random(5).NextBytes(data);
        junk.Write(0, data);
        Assert.Empty(PartitionFinder.Scan(junk, 0, null, CancellationToken.None));
    }

    [Fact]
    public void MBR을_만들고_다시_읽는다()
    {
        var parts = new[]
        {
            new FoundPartition(1 << 20, 64L << 20, "FAT32"),
            new FoundPartition(80L << 20, 64L << 20, "exFAT"),
        };
        var mbr = MbrWriter.Build(parts, 200L << 20);

        Assert.Equal(512, mbr.Length);
        Assert.Equal(0xAA55, BinaryPrimitives.ReadUInt16LittleEndian(mbr.AsSpan(510)));
        Assert.Equal(0x0C, mbr[446 + 4]);                                                       // FAT32 LBA
        Assert.Equal(2048u, BinaryPrimitives.ReadUInt32LittleEndian(mbr.AsSpan(446 + 8)));
        Assert.Equal((uint)((64L << 20) / 512), BinaryPrimitives.ReadUInt32LittleEndian(mbr.AsSpan(446 + 12)));
        Assert.Equal(0x07, mbr[462 + 4]);                                                       // exFAT
        Assert.NotEqual(0u, BinaryPrimitives.ReadUInt32LittleEndian(mbr.AsSpan(440)));          // 디스크 서명

        using var dev = new SparseMemoryDevice(200L << 20);
        dev.Write(0, mbr);
        var table = MbrWriter.Read(dev);
        Assert.Equal([(1L << 20, 64L << 20), (80L << 20, 64L << 20)], table.Select(p => (p.OffsetBytes, p.SizeBytes)));
    }

    [Fact]
    public void MBR은_잘못된_입력을_거부한다()
    {
        var p = new FoundPartition(1 << 20, 64L << 20, "FAT32");
        Assert.Throws<ArgumentException>(() => MbrWriter.Build([], 200L << 20));
        Assert.Throws<ArgumentException>(() => MbrWriter.Build([p, p, p, p, p], 1L << 40));
        Assert.Throws<ArgumentException>(() => MbrWriter.Build([p], 32L << 20));                 // 디스크보다 큼
        Assert.Throws<ArgumentException>(() => MbrWriter.Build([p, p], 200L << 20));             // 겹침
    }

    [Fact]
    public void 서명이_없는_MBR은_빈_테이블로_읽는다()
    {
        using var dev = new SparseMemoryDevice(1 << 20);
        Assert.Empty(MbrWriter.Read(dev));
    }
}
