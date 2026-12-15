namespace SdCardCheck.Core.Jobs;

/// <summary>
/// 카드 여러 장을 동시에 처리한다. 같은 물리 디스크(같은 그룹 키)의 작업은 서로 속도를 깎으므로 직렬로,
/// 다른 디스크는 병렬로 실행한다. 한 작업의 실패는 다른 작업에 영향을 주지 않는다.
/// </summary>
public static class ParallelRunner
{
    public static async Task<IReadOnlyList<(T Item, Exception? Error)>> RunAsync<T, TKey>(
        IEnumerable<T> items, Func<T, TKey> groupKey, Func<T, CancellationToken, Task> work, CancellationToken ct)
        where TKey : notnull
    {
        var results = new List<(T, Exception?)>();
        var groups = items.GroupBy(groupKey).Select(g => g.ToList()).ToList();

        await Task.WhenAll(groups.Select(group => Task.Run(async () =>
        {
            foreach (var item in group)
            {
                Exception? error = null;
                try
                {
                    ct.ThrowIfCancellationRequested();
                    await work(item, ct).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    error = ex;
                }
                lock (results) results.Add((item, error));
            }
        })));
        return results;
    }
}
