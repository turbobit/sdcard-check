using System.Buffers.Binary;
using System.Text;
using SdCardCheck.Core.Drives;
using SdCardCheck.Core.Manage;
using SdCardCheck.Tests.Helpers;

namespace SdCardCheck.Tests;

public class Fat32FormatterTests
{
    private static ushort U16(byte[] b, int o) => BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(o));
    private static uint U32(byte[] b, int o) => BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(o));

    [Fact]
    public void 부트섹터_필드가_FAT32_규격에_맞는다()
    {
        const long size = 64L << 20;
        using var dev = new SparseMemoryDevice(size);
        Fat32Formatter.Format(dev, 0, size, "TESTCARD");
        var bs = dev.Snapshot(0, 512);

        Assert.Equal(0xEB, bs[0]);
        Assert.Equal(512, U16(bs, 11));              // bytes per sector
        Assert.Equal(1, bs[13]);                      // 64MB → 512바이트 클러스터
        Assert.Equal(32, U16(bs, 14));               // reserved sectors
        Assert.Equal(2, bs[16]);                      // FAT 개수
        Assert.Equal(0, U16(bs, 17));                // root entries (FAT32는 0)
        Assert.Equal(0xF8, bs[21]);
        Assert.Equal((uint)(size / 512), U32(bs, 32));
        Assert.Equal(2u, U32(bs, 44));               // root cluster
        Assert.Equal(1, U16(bs, 48));                // FSInfo 섹터
        Assert.Equal(6, U16(bs, 50));                // 백업 부트섹터
        Assert.Equal(0x29, bs[66]);
        Assert.Equal("TESTCARD   ", Encoding.ASCII.GetString(bs, 71, 11));
        Assert.Equal("FAT32   ", Encoding.ASCII.GetString(bs, 82, 8));
        Assert.Equal(0xAA55, U16(bs, 510));

        uint fatSize = U32(bs, 36);
        long dataSectors = size / 512 - 32 - 2 * fatSize;
        long clusters = dataSectors / bs[13];
        Assert.True(clusters >= 65525, "FAT32는 클러스터가 65525개 이상이어야 한다");
        Assert.True(fatSize * 512L / 4 >= clusters + 2, "FAT가 모든 클러스터를 담아야 한다");
    }

    [Fact]
    public void 백업_부트섹터와_FSInfo와_FAT_첫_엔트리를_쓴다()
    {
        const long size = 64L << 20;
        using var dev = new SparseMemoryDevice(size);
        Fat32Formatter.Format(dev, 0, size, "");

        Assert.Equal(dev.Snapshot(0, 512), dev.Snapshot(6 * 512, 512));
        var fsinfo = dev.Snapshot(512, 512);
        Assert.Equal(0x41615252u, U32(fsinfo, 0));
        Assert.Equal(0x61417272u, U32(fsinfo, 484));
        Assert.Equal(0xAA550000u, U32(fsinfo, 508));
        Assert.Equal(fsinfo, dev.Snapshot(7 * 512, 512));

        var bs = dev.Snapshot(0, 512);
        uint fatSize = U32(bs, 36);
        foreach (long fatStart in new[] { 32L * 512, (32L + fatSize) * 512 })
        {
            var fat = dev.Snapshot(fatStart, 12);
            Assert.Equal(0x0FFFFFF8u, U32(fat, 0));
            Assert.Equal(0x0FFFFFFFu, U32(fat, 4));
            Assert.Equal(0x0FFFFFFFu, U32(fat, 8));   // 루트 디렉터리 = 클러스터 2, 체인 끝
        }
        Assert.Equal("NO NAME    ", Encoding.ASCII.GetString(bs, 71, 11));
    }

    [Fact]
    public void 볼륨_이름을_루트_디렉터리에_기록한다()
    {
        const long size = 64L << 20;
        using var dev = new SparseMemoryDevice(size);
        Fat32Formatter.Format(dev, 0, size, "my card");
        var bs = dev.Snapshot(0, 512);
        long root = (32 + 2L * U32(bs, 36)) * 512;
        var entry = dev.Snapshot(root, 32);
        Assert.Equal("MY CARD    ", Encoding.ASCII.GetString(entry, 0, 11));
        Assert.Equal(0x08, entry[11]);
    }

    [Theory]
    [InlineData(4L << 30, 8)]      // 4GB → 4K
    [InlineData(16L << 30, 16)]    // 16GB → 8K
    [InlineData(32L << 30, 32)]    // 32GB → 16K
    [InlineData(40L << 30, 64)]    // 32GB 초과 → 32K (Windows 기본 포맷이 거부하는 크기)
    [InlineData(128L << 30, 64)]
    public void 큰_카드도_FAT32로_포맷한다(long size, int sectorsPerCluster)
    {
        using var dev = new SparseMemoryDevice(size);
        Fat32Formatter.Format(dev, 0, size, "BIG");
        var bs = dev.Snapshot(0, 512);
        Assert.Equal(sectorsPerCluster, bs[13]);
        Assert.Equal((uint)(size / 512), U32(bs, 32));
        uint fatSize = U32(bs, 36);
        long clusters = (size / 512 - 32 - 2L * fatSize) / bs[13];
        Assert.True(fatSize * 512L / 4 >= clusters + 2);
        Assert.True(clusters < 0x0FFFFFF5);
    }

    [Fact]
    public void 파티션_오프셋을_반영한다()
    {
        const long off = 1L << 20, size = 64L << 20;
        using var dev = new SparseMemoryDevice(off + size);
        Fat32Formatter.Format(dev, off, size, "P");
        Assert.All(dev.Snapshot(0, 512), b => Assert.Equal(0, b));     // 파티션 밖은 건드리지 않는다
        var bs = dev.Snapshot(off, 512);
        Assert.Equal(0xAA55, U16(bs, 510));
        Assert.Equal((uint)(off / 512), U32(bs, 28));                  // hidden sectors
    }

    [Fact]
    public void 너무_작거나_너무_크면_거부한다()
    {
        using var small = new SparseMemoryDevice(16L << 20);
        Assert.Throws<ArgumentException>(() => Fat32Formatter.Format(small, 0, 16L << 20, ""));
        using var dev = new SparseMemoryDevice(64L << 20);
        Assert.Throws<ArgumentException>(() => Fat32Formatter.Format(dev, 0, 3L << 40, ""));
        Assert.Throws<ArgumentException>(() => Fat32Formatter.Format(dev, 32L << 20, 64L << 20, "")); // 장치 범위 초과
    }
}

public class ManageServiceTests
{
    private static CardDrive Drive(bool removable = true, int disk = 3, long total = 8_000_000_000) =>
        new("X:", "CARD", "exFAT", total, 7_000_000_000, removable, "Reader", "USB", disk, 1);

    [Fact]
    public void diskpart_스크립트를_만든다()
    {
        var s = DiskpartScript.BuildRecreate(3, "exfat", "MY CARD", "X:");
        Assert.Equal(
            "select disk 3\r\nclean\r\nconvert mbr noerr\r\ncreate partition primary\r\n" +
            "format fs=exfat label=\"MY CARD\" quick\r\nassign letter=X noerr\r\nexit\r\n", s);
    }

    [Fact]
    public void diskpart_포맷_없이_파티션만_만들_수_있다()
    {
        var s = DiskpartScript.BuildRecreate(3, null, "", "X:");
        Assert.DoesNotContain("format", s);
        Assert.Contains("create partition primary", s);
    }

    [Theory]
    [InlineData(0)]     // 0번 디스크는 대부분 시스템 디스크
    [InlineData(-1)]
    public void diskpart_스크립트는_0번_이하_디스크를_거부한다(int disk)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => DiskpartScript.BuildRecreate(disk, "exfat", "", "X:"));
    }

    [Fact]
    public void diskpart_스크립트에_명령을_끼워넣을_수_없다()
    {
        Assert.Throws<ArgumentException>(() => DiskpartScript.BuildRecreate(3, "exfat\r\nselect disk 0", "", "X:"));
        var s = DiskpartScript.BuildRecreate(3, "exfat", "A\"\r\nselect disk 0\r\nclean", "X:");
        Assert.Equal(1, s.Split("select disk").Length - 1);
        Assert.Throws<ArgumentException>(() => DiskpartScript.BuildRecreate(3, "exfat", "", "X: noerr\r\nclean"));
    }

    [Theory]
    [InlineData("exFAT", "label", true, "X: /FS:exFAT /V:label /Q /Y")]
    [InlineData("NTFS", "", false, "X: /FS:NTFS /Y")]
    [InlineData("FAT32", "A B", true, "X: /FS:FAT32 /V:\"A B\" /Q /Y")]
    public void format_명령_인자를_만든다(string fs, string label, bool quick, string expected)
    {
        Assert.Equal(expected, FormatService.BuildFormatArgs("X:", fs, label, quick));
    }

    [Fact]
    public void 볼륨_이름은_위험한_문자를_뺀다()
    {
        Assert.Equal("ABC DEF", FormatService.SanitizeLabel("AB\"C\r\n D/E*F", "exFAT"));
        Assert.Equal("ABCDEFGHIJK", FormatService.SanitizeLabel("abcdefghijklmnop", "FAT32"));
        Assert.Equal("한글 이름", FormatService.SanitizeLabel("한글 이름", "exFAT"));
    }

    [Fact]
    public void 큰_카드의_FAT32는_자체_포맷터를_쓴다()
    {
        Assert.True(FormatService.NeedsCustomFat32("FAT32", 64L << 30));
        Assert.False(FormatService.NeedsCustomFat32("FAT32", 16L << 30));
        Assert.False(FormatService.NeedsCustomFat32("exFAT", 64L << 30));
    }

    [Fact]
    public async Task 고정_디스크는_포맷_검사_파티션_작업을_모두_거부한다()
    {
        var fixedDisk = Drive(removable: false);
        var log = new SyncProgress<string>(_ => { });
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            FormatService.FormatAsync(fixedDisk, "exFAT", "", true, log, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            ChkdskService.RunAsync(fixedDisk, true, log, CancellationToken.None));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            PartitionService.RecreateAsync(fixedDisk, "exFAT", "", log, CancellationToken.None));
    }

    [Fact]
    public async Task 프로세스_출력을_줄_단위로_전달하고_종료코드를_돌려준다()
    {
        var lines = new List<string>();
        int code = await ProcessRunner.RunAsync("cmd.exe", "/c echo hello& echo world& exit 3", null,
            new SyncProgress<string>(lines.Add), CancellationToken.None);
        Assert.Equal(3, code);
        Assert.Equal(["hello", "world"], lines);
    }

    [Fact]
    public async Task 프로세스를_취소하면_종료시킨다()
    {
        using var cts = new CancellationTokenSource(300);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            ProcessRunner.RunAsync("cmd.exe", "/c ping -n 30 127.0.0.1 >nul", null, null, cts.Token));
        Assert.True(sw.Elapsed.TotalSeconds < 10);
    }
}
