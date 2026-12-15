using SdCardCheck.Core.Benchmark;
using SdCardCheck.Core.Drives;
using SdCardCheck.Core.Health;
using SdCardCheck.Core.Manage;
using SdCardCheck.Core.Recovery;
using SdCardCheck.Core.Safety;
using SdCardCheck.Tests.Helpers;

namespace SdCardCheck.Tests;

/// <summary>브랜치 리뷰에서 나온 지적을 재현하는 테스트.</summary>
public class ReviewFixTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sdcheck_fix_").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    private static CardDrive Drive(string letter = "X:", int disk = 3, uint serial = 0x1234ABCD,
        long total = 8_000_000_000, string model = "Test Reader") =>
        new(letter, "CARD", "exFAT", total, 7_000_000_000, true, model, "USB", disk, serial);

    // --- 확인한 카드와 실제로 쓰는 카드가 같은지 (지적 1, 2) ---

    [Fact]
    public void 쓰기_직전에_같은_카드가_그대로_있으면_통과()
    {
        var confirmed = Drive();
        SafetyGuard.EnsureWritable(confirmed, 0, _ => confirmed with { FreeBytes = 1 });
    }

    [Fact]
    public void 확인한_뒤_카드가_뽑혔으면_쓰기를_거부한다()
    {
        Assert.Throws<InvalidOperationException>(() => SafetyGuard.EnsureWritable(Drive(), 0, _ => null));
    }

    [Theory]
    [InlineData(4, 0x1234ABCDu, 8_000_000_000, "Test Reader")]   // 같은 문자가 다른 디스크를 가리킴
    [InlineData(3, 0x99999999u, 8_000_000_000, "Test Reader")]   // 슬롯의 카드가 바뀜
    [InlineData(3, 0x1234ABCDu, 500_000_000_000, "Test Reader")] // 용량이 다름
    [InlineData(3, 0x1234ABCDu, 8_000_000_000, "USB HDD")]       // 다른 장치
    public void 확인한_뒤_다른_장치로_바뀌었으면_쓰기를_거부한다(int disk, uint serial, long total, string model)
    {
        var now = Drive(disk: disk, serial: serial, total: total, model: model);
        var ex = Assert.Throws<InvalidOperationException>(() => SafetyGuard.EnsureWritable(Drive(), 0, _ => now));
        Assert.Contains("바뀌", ex.Message);
    }

    [Fact]
    public void 출력폴더가_원본_카드의_다른_파티션이면_거부한다()
    {
        Assert.Throws<InvalidOperationException>(() =>
            SafetyGuard.EnsureOutputNotOnSource(@"Y:\out", Drive("X:", disk: 3), _ => 3));
        SafetyGuard.EnsureOutputNotOnSource(@"Y:\out", Drive("X:", disk: 3), _ => 5);
    }

    // --- 파티션 표 (지적 4, 5) ---

    [Fact]
    public void 주_부트섹터가_깨져도_백업_위치가_아니라_파티션_시작을_돌려준다()
    {
        const long start = 1 << 20, size = 64L << 20;
        using var dev = new SparseMemoryDevice(200L << 20);
        Fat32Formatter.Format(dev, start, size, "A", hiddenSectors: start / 512);
        dev.Write(start, new byte[512]);

        var found = PartitionFinder.Scan(dev, 0, null, CancellationToken.None);

        Assert.Equal([new FoundPartition(start, size, "FAT32")], found);
    }

    [Fact]
    public void 파티션_표가_비어_있을_때만_다시_쓰기를_허용한다()
    {
        FoundPartition fat = new(1 << 20, 64L << 20, "FAT32");
        Assert.True(MbrWriter.SafeToRewrite([], [fat]));
        // 표에 우리가 알아보지 못하는 파티션(ext4 등)이나 GPT가 있으면 덮어쓰지 않는다
        Assert.False(MbrWriter.SafeToRewrite([fat, new(100L << 20, 1L << 30, "종류 0x83")], [fat]));
        Assert.False(MbrWriter.SafeToRewrite([new(512, 1L << 30, "GPT")], [fat]));
        Assert.False(MbrWriter.SafeToRewrite([], []));
        Assert.False(MbrWriter.SafeToRewrite([], [new(0, 64L << 20, "FAT32")]));
    }

    // --- 용량 검증·건강 등급 (지적 6, 7) ---

    [Fact]
    public async Task 검증_파일이_사라졌으면_장치_제거가_아니라_불일치로_센다()
    {
        const long total = 4L << 20;
        var progress = new SyncProgress<OpProgress>(p =>
        {
            if (p.Stage.StartsWith("검증(읽기)"))
                foreach (var f in Directory.GetFiles(_dir, CapacityVerifier.FilePattern)) File.Delete(f);
        });

        var r = await CapacityVerifier.RunAsync(_dir, total, false, progress, CancellationToken.None);

        Assert.False(r.Ok);
        Assert.Equal(total, r.MismatchBytes);
        Assert.Equal(0, r.FirstErrorOffset);
    }

    private static HistoryEntry Verify(int day, long errorBytes, long checkedBytes) =>
        new(new DateTime(2026, 12, day), "A", "", HistoryKind.Verify, 0, 0, 0, 0, errorBytes, 0, "", checkedBytes);

    [Fact]
    public void 전체_검증의_실패를_더_작은_범위의_통과가_지우지_못한다()
    {
        var verdict = HealthGrader.Grade([Verify(1, 512, 60L << 30), Verify(2, 0, 1L << 30)]);
        Assert.Equal(HealthGrade.교체, verdict.Grade);
    }

    [Fact]
    public void 같거나_더_넓은_범위를_통과하면_실패가_지워진다()
    {
        var verdict = HealthGrader.Grade([Verify(1, 512, 60L << 30), Verify(2, 0, 60L << 30)]);
        Assert.Equal(HealthGrade.양호, verdict.Grade);
    }

    [Fact]
    public void 양호_판정은_검증한_범위를_밝힌다()
    {
        var verdict = HealthGrader.Grade([Verify(1, 0, 1L << 30)]);
        Assert.Equal(HealthGrade.양호, verdict.Grade);
        Assert.Contains(Format.Bytes(1L << 30), verdict.Reason);
    }

    // --- 그 밖 (지적 12, 13) ---

    [Fact]
    public void FAT32에서는_파일_크기_한도_아래로_테스트_크기를_줄인다()
    {
        const int block = 1 << 20;
        long size = BenchmarkRunner.FitTestSize(10L << 30, 4L << 30, block, maxFileBytes: uint.MaxValue);
        Assert.Equal((4L << 30) - block, size);
    }

    [Fact]
    public void 자체_FAT32_포맷을_위한_스크립트는_파티션_종류를_지정한다()
    {
        string script = DiskpartScript.BuildRecreate(3, null, "", "E:", mbrType: "0c");
        var lines = script.Split("\r\n");
        int create = Array.IndexOf(lines, "create partition primary");
        Assert.Equal("set id=0c override noerr", lines[create + 1]);
        Assert.Throws<ArgumentException>(() => DiskpartScript.BuildRecreate(3, null, "", "E:", mbrType: "0c\r\nclean"));
    }
}
