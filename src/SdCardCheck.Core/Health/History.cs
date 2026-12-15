using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SdCardCheck.Core.Health;

[JsonConverter(typeof(JsonStringEnumConverter<HistoryKind>))]
public enum HistoryKind { Speed, Verify, Scan }

/// <param name="ErrorBytes">용량 검증에서 어긋난 바이트 수.</param>
/// <param name="ErrorBlocks">읽기 스캔에서 읽지 못한 블록 수.</param>
public record HistoryEntry(DateTime Time, string CardId, string Label, HistoryKind Kind,
    double SeqWriteMBps, double SeqReadMBps, double RandWriteIops, double RandReadIops,
    long ErrorBytes, int ErrorBlocks, string Note, long CheckedBytes = 0)
{
    [JsonIgnore]
    public string KindName => Kind switch
    {
        HistoryKind.Speed => "속도 측정", HistoryKind.Verify => "용량 검증", _ => "읽기 스캔"
    };
}

/// <summary>카드별 측정 이력을 JSON 파일에 누적한다.</summary>
public sealed class HistoryStore(string path)
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };
    private static readonly object Gate = new();

    public string FilePath => path;

    public IReadOnlyList<HistoryEntry> All()
    {
        lock (Gate) return Load();
    }

    public IReadOnlyList<HistoryEntry> For(string cardId) =>
        All().Where(e => e.CardId == cardId).OrderBy(e => e.Time).ToList();

    public void Add(HistoryEntry entry)
    {
        lock (Gate)
        {
            var list = Load();
            list.Add(entry);
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            string tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list, Json));
            File.Move(tmp, path, overwrite: true);
        }
    }

    private List<HistoryEntry> Load()
    {
        if (!File.Exists(path)) return [];
        try
        {
            return JsonSerializer.Deserialize<List<HistoryEntry>>(File.ReadAllText(path), Json) ?? [];
        }
        catch (JsonException)
        {
            // 깨진 파일은 보관해 두고 새로 시작한다
            try { File.Move(path, path + ".bad", overwrite: true); } catch (IOException) { }
            return [];
        }
    }
}

public enum HealthGrade { 정보없음, 양호, 주의, 교체 }

public record HealthVerdict(HealthGrade Grade, string Reason);

/// <summary>
/// SD카드는 SSD처럼 수명 수치를 알려주지 않으므로, 오류 검사 결과와 속도 변화로 간접 판정한다.
/// </summary>
public static class HealthGrader
{
    public const double SlowdownThreshold = 0.30;

    public static HealthVerdict Grade(IReadOnlyList<HistoryEntry> entries)
    {
        if (entries.Count == 0) return new(HealthGrade.정보없음, "측정 이력이 없습니다.");
        var ordered = entries.OrderBy(e => e.Time).ToList();

        // 실패한 검증은 그 뒤에 같거나 더 넓은 범위를 오류 없이 통과해야만 지워진다.
        // (전체 검증에서 걸린 가짜 용량 카드가 1GB짜리 빠른 점검 통과로 '양호'가 되면 안 된다.)
        var verifies = ordered.Where(e => e.Kind == HistoryKind.Verify).ToList();
        var failed = verifies.LastOrDefault(e => e.ErrorBytes > 0);
        var verify = failed is not null && !verifies.Any(e =>
            e.Time > failed.Time && e.ErrorBytes == 0 && e.CheckedBytes > 0 && e.CheckedBytes >= failed.CheckedBytes)
            ? failed
            : verifies.LastOrDefault();
        if (verify is { ErrorBytes: > 0 })
            return new(HealthGrade.교체, $"용량 검증에서 {Drives.Format.Bytes(verify.ErrorBytes)}가 어긋났습니다(가짜 용량 또는 불량 영역).");

        var scan = ordered.LastOrDefault(e => e.Kind == HistoryKind.Scan);
        if (scan is { ErrorBlocks: > 0 })
            return new(HealthGrade.교체, $"읽기 스캔에서 읽지 못한 블록이 {scan.ErrorBlocks}개 있습니다.");

        var speeds = ordered.Where(e => e.Kind == HistoryKind.Speed && e.SeqWriteMBps > 0).ToList();
        if (speeds.Count >= 2)
        {
            double first = speeds[0].SeqWriteMBps, last = speeds[^1].SeqWriteMBps;
            double drop = (first - last) / first;
            if (drop >= SlowdownThreshold - 1e-9)
                return new(HealthGrade.주의,
                    $"쓰기 속도가 처음({first:0.0} MB/s)보다 {drop * 100:0}% 느려졌습니다({last:0.0} MB/s).");
        }

        if (verify is null && scan is null)
            return new(HealthGrade.양호, "속도 저하 없음. 오류 검사(용량 검증·읽기 스캔)는 아직 하지 않았습니다.");
        string range = verify is { CheckedBytes: > 0 }
            ? $" 용량 검증은 {Drives.Format.Bytes(verify.CheckedBytes)} 범위만 확인했습니다(가짜 용량 여부는 '빈 공간 전체' 검증으로 확인)."
            : "";
        return new(HealthGrade.양호, "오류 검사에서 문제가 없고 속도 저하도 없습니다." + range);
    }
}
