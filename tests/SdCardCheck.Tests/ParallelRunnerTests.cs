using SdCardCheck.Core.Jobs;

namespace SdCardCheck.Tests;

public class ParallelRunnerTests
{
    [Fact]
    public async Task 서로_다른_그룹은_동시에_실행된다()
    {
        // 두 작업이 서로를 기다린다: 병렬이 아니면 끝나지 않는다.
        var a = new TaskCompletionSource();
        var b = new TaskCompletionSource();
        var run = ParallelRunner.RunAsync([1, 2], i => i, async (i, ct) =>
        {
            if (i == 1) { a.SetResult(); await b.Task; }
            else { b.SetResult(); await a.Task; }
        }, CancellationToken.None);

        var done = await Task.WhenAny(run, Task.Delay(5000));
        Assert.Same(run, done);
        Assert.All(await run, r => Assert.Null(r.Error));
    }

    [Fact]
    public async Task 같은_그룹은_겹치지_않고_순서대로_실행된다()
    {
        int active = 0, maxActive = 0;
        var order = new List<int>();
        await ParallelRunner.RunAsync([1, 2, 3], _ => 0, async (i, ct) =>
        {
            int now = Interlocked.Increment(ref active);
            maxActive = Math.Max(maxActive, now);
            lock (order) order.Add(i);
            await Task.Delay(30, ct);
            Interlocked.Decrement(ref active);
        }, CancellationToken.None);

        Assert.Equal(1, maxActive);
        Assert.Equal([1, 2, 3], order);
    }

    [Fact]
    public async Task 한_작업이_실패해도_나머지는_끝까지_실행된다()
    {
        var results = await ParallelRunner.RunAsync([1, 2, 3], i => i, (i, ct) =>
            i == 2 ? throw new IOException("장치 제거됨") : Task.CompletedTask, CancellationToken.None);

        Assert.Equal(3, results.Count);
        Assert.IsType<IOException>(results.Single(r => r.Item == 2).Error);
        Assert.Null(results.Single(r => r.Item == 1).Error);
        Assert.Null(results.Single(r => r.Item == 3).Error);
    }

    [Fact]
    public async Task 같은_그룹에서_앞_작업이_실패해도_뒤_작업은_실행된다()
    {
        var ran = new List<int>();
        var results = await ParallelRunner.RunAsync([1, 2], _ => 0, (i, ct) =>
        {
            ran.Add(i);
            return i == 1 ? Task.FromException(new IOException("x")) : Task.CompletedTask;
        }, CancellationToken.None);

        Assert.Equal([1, 2], ran);
        Assert.NotNull(results.Single(r => r.Item == 1).Error);
    }

    [Fact]
    public async Task 취소되면_남은_작업은_취소로_기록된다()
    {
        using var cts = new CancellationTokenSource();
        var results = await ParallelRunner.RunAsync([1, 2], _ => 0, (i, ct) =>
        {
            cts.Cancel();
            ct.ThrowIfCancellationRequested();
            return Task.CompletedTask;
        }, cts.Token);

        Assert.All(results, r => Assert.IsAssignableFrom<OperationCanceledException>(r.Error));
    }
}
