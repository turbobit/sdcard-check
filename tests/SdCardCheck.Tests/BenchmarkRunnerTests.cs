using SdCardCheck.Core.Benchmark;

namespace SdCardCheck.Tests;

public class BenchmarkRunnerTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("sdcheck_bench_").FullName;
    private static readonly BenchmarkOptions Small = new(TestFileBytes: 16 << 20, RandSeconds: 0.3);
    private string TempFile => Path.Combine(_dir, BenchmarkRunner.TempFileName);

    public void Dispose() => Directory.Delete(_dir, true);

    [Fact]
    public async Task 측정값이_나오고_임시파일은_지워진다()
    {
        var stages = new List<string>();
        var progress = new SyncProgress<OpProgress>(p => { if (!stages.Contains(p.Stage)) stages.Add(p.Stage); });

        var r = await BenchmarkRunner.RunAsync(_dir, Small, progress, CancellationToken.None);

        Assert.True(r.SeqWriteMBps > 0);
        Assert.True(r.SeqWriteMinMBps > 0 && r.SeqWriteMinMBps <= r.SeqWriteMBps * 1.001);
        Assert.True(r.SeqReadMBps > 0);
        Assert.True(r.RandWriteIops > 0);
        Assert.True(r.RandReadIops > 0);
        Assert.Equal(16 << 20, r.TestBytes);
        Assert.Equal(["순차 쓰기", "순차 읽기", "랜덤 쓰기", "랜덤 읽기"], stages);
        Assert.False(File.Exists(TempFile));
    }

    [Fact]
    public async Task 취소하면_임시파일을_지우고_취소_예외를_던진다()
    {
        using var cts = new CancellationTokenSource();
        var progress = new SyncProgress<OpProgress>(p => { if (p.Stage == "순차 읽기") cts.Cancel(); });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            BenchmarkRunner.RunAsync(_dir, Small, progress, cts.Token));

        Assert.False(File.Exists(TempFile));
    }

    [Fact]
    public async Task 이전_실행의_잔여_임시파일이_있어도_동작한다()
    {
        File.WriteAllBytes(TempFile, new byte[123]);
        var r = await BenchmarkRunner.RunAsync(_dir, Small, null, CancellationToken.None);
        Assert.True(r.SeqWriteMBps > 0);
        Assert.False(File.Exists(TempFile));
    }

    [Fact]
    public void 빈공간이_충분하면_요청_크기_그대로()
    {
        Assert.Equal(1L << 30, BenchmarkRunner.FitTestSize(10L << 30, 1L << 30, 1 << 20));
    }

    [Fact]
    public void 빈공간이_모자라면_90퍼센트_이하_블록배수로_줄인다()
    {
        long size = BenchmarkRunner.FitTestSize(100L << 20, 1L << 30, 1 << 20);
        Assert.Equal(90L << 20, size);
    }

    [Fact]
    public void 빈공간이_16MB_미만이면_공간부족_오류()
    {
        var ex = Assert.Throws<IOException>(() => BenchmarkRunner.FitTestSize(17L << 20, 1L << 30, 1 << 20));
        Assert.Contains("공간 부족", ex.Message);
    }
}

/// <summary>콜백을 호출 스레드에서 바로 실행하는 IProgress (테스트용).</summary>
public sealed class SyncProgress<T>(Action<T> onReport) : IProgress<T>
{
    public void Report(T value) => onReport(value);
}
