namespace SdCardCheck.Core.Benchmark;

/// <param name="TestFileBytes">테스트 파일 크기(빈 공간이 모자라면 자동 축소).</param>
/// <param name="RandSeconds">랜덤 쓰기·읽기 각각의 측정 시간(초).</param>
public record BenchmarkOptions(
    long TestFileBytes = 1L << 30,
    int SeqBlockBytes = 1 << 20,
    int RandBlockBytes = 4096,
    double RandSeconds = 5);

/// <param name="SeqWriteMinMBps">구간별 순차 쓰기 속도 중 최저값(속도 등급 판정 기준).</param>
public record BenchmarkResult(
    double SeqWriteMBps,
    double SeqWriteMinMBps,
    double SeqReadMBps,
    double RandWriteIops,
    double RandReadIops,
    long TestBytes);

/// <summary>장시간 작업의 진행 상황.</summary>
/// <param name="Fraction">0~1.</param>
public record OpProgress(string Stage, double Fraction, double CurrentMBps);
