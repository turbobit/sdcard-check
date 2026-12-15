namespace SdCardCheck.Core.Benchmark;

/// <summary>측정값을 SD 협회 속도 등급으로 환산한다(측정 기반 추정치).</summary>
public static class SpeedClass
{
    public static IReadOnlyList<string> Classify(BenchmarkResult r)
    {
        var list = new List<string>();
        double w = r.SeqWriteMinMBps;

        if (w >= 10) list.Add("C10");
        else if (w >= 6) list.Add("C6");
        else if (w >= 4) list.Add("C4");
        else if (w >= 2) list.Add("C2");

        if (w >= 30) list.Add("U3");
        else if (w >= 10) list.Add("U1");

        if (w >= 90) list.Add("V90");
        else if (w >= 60) list.Add("V60");
        else if (w >= 30) list.Add("V30");
        else if (w >= 10) list.Add("V10");
        else if (w >= 6) list.Add("V6");

        if (w >= 10)
        {
            if (r.RandReadIops >= 4000 && r.RandWriteIops >= 2000) list.Add("A2");
            else if (r.RandReadIops >= 1500 && r.RandWriteIops >= 500) list.Add("A1");
        }
        return list;
    }

    public static string Summary(BenchmarkResult r)
    {
        var c = Classify(r);
        return c.Count == 0 ? "등급 미달" : string.Join(" · ", c);
    }
}
