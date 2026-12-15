using SdCardCheck.Core.Benchmark;
using SdCardCheck.Core.Health;
using SdCardCheck.Core.IO;

namespace SdCardCheck.Tests;

public class PatternGeneratorTests
{
    [Fact]
    public void 같은_시드와_오프셋이면_같은_패턴()
    {
        var a = new byte[4096];
        var b = new byte[4096];
        PatternGenerator.Fill(a, 42, 1 << 20);
        PatternGenerator.Fill(b, 42, 1 << 20);
        Assert.Equal(a, b);
    }

    [Fact]
    public void 오프셋이나_시드가_다르면_다른_패턴()
    {
        var a = new byte[4096];
        var b = new byte[4096];
        var c = new byte[4096];
        PatternGenerator.Fill(a, 42, 0);
        PatternGenerator.Fill(b, 42, 4096);
        PatternGenerator.Fill(c, 43, 0);
        Assert.NotEqual(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void 블록을_나눠_채워도_한번에_채운_것과_같다()
    {
        var whole = new byte[8192];
        var parts = new byte[8192];
        PatternGenerator.Fill(whole, 7, 512);
        PatternGenerator.Fill(parts.AsSpan(0, 4096), 7, 512);
        PatternGenerator.Fill(parts.AsSpan(4096), 7, 512 + 4096);
        Assert.Equal(whole, parts);
    }

    [Fact]
    public void 불일치는_섹터_단위로_세고_첫_위치를_알려준다()
    {
        var buf = new byte[4096];
        PatternGenerator.Fill(buf, 9, 0);
        Assert.Equal((0, -1), PatternGenerator.CountMismatch(buf, 9, 0));
        buf[1030] ^= 0xFF;
        buf[3000] ^= 0x01;
        Assert.Equal((1024, 1024), PatternGenerator.CountMismatch(buf, 9, 0));
    }
}

public class CapacityVerifierTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sdcheck_verify_").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task 정상_저장소는_불일치_0이고_파일을_지운다()
    {
        var r = await CapacityVerifier.RunAsync(_dir, 8 << 20, false, null, CancellationToken.None);
        Assert.Equal(8 << 20, r.BytesWritten);
        Assert.Equal(8 << 20, r.BytesVerified);
        Assert.Equal(0, r.MismatchBytes);
        Assert.Equal(-1, r.FirstErrorOffset);
        Assert.Null(r.WriteError);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task 여러_파일로_나눠_쓴다()
    {
        var r = await CapacityVerifier.RunAsync(_dir, 5 << 20, true, null, CancellationToken.None, fileBytes: 2 << 20);
        Assert.Equal(5 << 20, r.BytesWritten);
        Assert.Equal(3, Directory.GetFiles(_dir, "sdcheck_*.h2w").Length);
    }

    [Fact]
    public async Task 쓴_뒤_내용이_바뀌면_불일치와_위치를_보고한다()
    {
        // 쓰기와 검증 사이에 파일을 변조한다(가짜 용량 카드가 데이터를 잃는 상황).
        var progress = new SyncProgress<OpProgress>(p =>
        {
            if (p.Stage == "검증(읽기)" && p.Fraction <= 0.5)
            {
                var file = Path.Combine(_dir, "sdcheck_0002.h2w");
                var bytes = File.ReadAllBytes(file);
                if (bytes[5000] == (bytes[5000] ^ 0) && !_tampered)
                {
                    _tampered = true;
                    bytes[5000] ^= 0xFF;
                    File.WriteAllBytes(file, bytes);
                }
            }
        });
        var r = await CapacityVerifier.RunAsync(_dir, 4 << 20, false, progress, CancellationToken.None, fileBytes: 2 << 20);
        Assert.True(_tampered);
        Assert.Equal(512, r.MismatchBytes);
        Assert.Equal((2 << 20) + 4608, r.FirstErrorOffset);
    }
    private bool _tampered;

    [Fact]
    public async Task 취소하면_파일을_지운다()
    {
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress<OpProgress>(p => { if (p.Stage == "검증(읽기)") cts.Cancel(); });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            CapacityVerifier.RunAsync(_dir, 4 << 20, false, progress, cts.Token));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task 이전_실행의_잔여_파일을_정리한다()
    {
        File.WriteAllBytes(Path.Combine(_dir, "sdcheck_0009.h2w"), new byte[10]);
        await CapacityVerifier.RunAsync(_dir, 1 << 20, false, null, CancellationToken.None);
        Assert.Empty(Directory.GetFiles(_dir));
    }
}

public class SurfaceScannerTests
{
    /// <summary>지정한 범위를 읽으면 오류를 내는 가짜 장치.</summary>
    private sealed class FaultyDevice(long length, long badStart, long badEnd, int hresult = unchecked((int)0x80070017)) : IBlockDevice
    {
        public long Length => length;
        public int SectorSize => 512;
        public int Read(long offset, Span<byte> buffer)
        {
            if (offset < badEnd && offset + buffer.Length > badStart) throw new IOException("CRC", hresult);
            int n = (int)Math.Min(buffer.Length, length - offset);
            buffer[..n].Clear();
            return n;
        }
        public void Write(long offset, ReadOnlySpan<byte> buffer) => throw new NotSupportedException();
        public void Dispose() { }
    }

    [Fact]
    public async Task 오류_블록을_건너뛰고_끝까지_읽는다()
    {
        using var dev = new FaultyDevice(8 << 20, 3 << 20, (3 << 20) + 512);
        var r = await SurfaceScanner.RunAsync(dev, null, CancellationToken.None);
        Assert.Equal(8 << 20, r.BytesScanned);
        Assert.Equal(1, r.ErrorBlocks);
        Assert.Equal([3L << 20], r.ErrorOffsets);
    }

    [Fact]
    public async Task 정상_장치는_오류_0()
    {
        using var dev = new FaultyDevice(5 << 20, -2, -1);
        var r = await SurfaceScanner.RunAsync(dev, null, CancellationToken.None);
        Assert.Equal(5 << 20, r.BytesScanned);
        Assert.Equal(0, r.ErrorBlocks);
    }

    [Fact]
    public async Task 장치가_뽑히면_스캔을_중단하고_예외를_던진다()
    {
        using var dev = new FaultyDevice(8 << 20, 2 << 20, 8 << 20, unchecked((int)0x8007048F));
        await Assert.ThrowsAsync<IOException>(() => SurfaceScanner.RunAsync(dev, null, CancellationToken.None));
    }

    [Fact]
    public async Task 길이가_블록_배수가_아니어도_끝까지_읽는다()
    {
        using var dev = new FaultyDevice((2 << 20) + 1536, -2, -1);
        var r = await SurfaceScanner.RunAsync(dev, null, CancellationToken.None);
        Assert.Equal((2 << 20) + 1536, r.BytesScanned);
    }
}

public class HistoryTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"sdcheck_hist_{Guid.NewGuid():N}.json");
    public void Dispose() { foreach (var f in Directory.GetFiles(Path.GetTempPath(), Path.GetFileName(_path) + "*")) File.Delete(f); }

    private static HistoryEntry Speed(string card, double write, int day = 1) =>
        new(new DateTime(2026, 12, day), card, "CARD", HistoryKind.Speed, write, 80, 500, 1500, 0, 0, "");

    [Fact]
    public void 저장한_이력을_다시_읽는다()
    {
        new HistoryStore(_path).Add(Speed("A", 20));
        new HistoryStore(_path).Add(Speed("B", 30));
        var store = new HistoryStore(_path);
        Assert.Single(store.For("A"));
        Assert.Equal(20, store.For("A")[0].SeqWriteMBps);
        Assert.Equal(2, store.All().Count);
    }

    [Fact]
    public void 파일이_깨져_있어도_새로_시작한다()
    {
        File.WriteAllText(_path, "{ 깨진 json");
        var store = new HistoryStore(_path);
        Assert.Empty(store.All());
        store.Add(Speed("A", 20));
        Assert.Single(new HistoryStore(_path).All());
    }

    [Fact]
    public void 이력이_없으면_정보없음()
    {
        Assert.Equal(HealthGrade.정보없음, HealthGrader.Grade([]).Grade);
    }

    [Fact]
    public void 최근_검증에_오류가_있으면_교체()
    {
        var verify = new HistoryEntry(new DateTime(2026, 12, 2), "A", "", HistoryKind.Verify, 0, 0, 0, 0, 512, 0, "");
        Assert.Equal(HealthGrade.교체, HealthGrader.Grade([Speed("A", 20), verify]).Grade);
    }

    [Fact]
    public void 최근_스캔에_오류_블록이_있으면_교체()
    {
        var scan = new HistoryEntry(new DateTime(2026, 12, 2), "A", "", HistoryKind.Scan, 0, 0, 0, 0, 0, 3, "");
        Assert.Equal(HealthGrade.교체, HealthGrader.Grade([scan]).Grade);
    }

    [Fact]
    public void 예전_검증은_오류였어도_최근_검증이_깨끗하면_교체_아님()
    {
        var bad = new HistoryEntry(new DateTime(2026, 12, 1), "A", "", HistoryKind.Verify, 0, 0, 0, 0, 512, 0, "", 1L << 30);
        var good = bad with { Time = new DateTime(2026, 12, 3), ErrorBytes = 0 };
        Assert.Equal(HealthGrade.양호, HealthGrader.Grade([bad, good]).Grade);
    }

    [Theory]
    [InlineData(20, 14.0, HealthGrade.주의)]   // 정확히 30% 저하
    [InlineData(20, 14.1, HealthGrade.양호)]
    [InlineData(20, 25.0, HealthGrade.양호)]
    public void 최초_대비_쓰기속도가_30퍼센트_이상_떨어지면_주의(double first, double latest, HealthGrade expected)
    {
        Assert.Equal(expected, HealthGrader.Grade([Speed("A", first, 1), Speed("A", latest, 5)]).Grade);
    }
}
