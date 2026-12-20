using System.Collections.ObjectModel;
using SdCardCheck.App.Mvvm;
using SdCardCheck.Core.Benchmark;
using SdCardCheck.Core.Drives;
using SdCardCheck.Core.Health;
using SdCardCheck.Core.IO;

namespace SdCardCheck.App.ViewModels;

public sealed partial class MainViewModel
{
    private HistoryStore _history = null!;
    private SizeOption _verifySize = null!;
    private string _selectedVerdict = "";

    public IReadOnlyList<SizeOption> VerifySizes { get; } =
    [
        new("1 GB (빠른 점검)", 1L << 30),
        new("8 GB", 8L << 30),
        new("빈 공간 전체 (가짜 용량 판별)", 0),
    ];

    public SizeOption VerifySize { get => _verifySize; set => Set(ref _verifySize, value); }

    /// <summary>선택한 카드의 이력(이력 탭).</summary>
    public ObservableCollection<HistoryEntry> HistoryRows { get; } = [];
    public string SelectedVerdict { get => _selectedVerdict; private set => Set(ref _selectedVerdict, value); }
    // 데모 화면(설명서 스크린샷)에는 이 PC의 경로를 보이지 않는다.
    public string HistoryLocation => Demo ? "(데모용 임시 파일)" : _history.FilePath;

    public RelayCommand StartVerifyCommand { get; private set; } = null!;
    public RelayCommand StartScanCommand { get; private set; } = null!;

    private void InitHealth()
    {
        _history = new HistoryStore(AppPaths.HistoryFile);
        _verifySize = VerifySizes[0];
        StartVerifyCommand = new RelayCommand(async () => await StartVerifyAsync());
        StartScanCommand = new RelayCommand(async () => await StartScanAsync());
    }

    private void AddHistory(DriveItemViewModel t, HistoryEntry entry)
    {
        try { _history.Add(entry); }
        catch (Exception ex) { Log("이력 저장 실패: " + Friendly(ex)); }
        UpdateHealth(t);
        if (ReferenceEquals(t, Selected)) LoadHistoryRows();
    }

    private void RecordSpeed(DriveItemViewModel t, BenchmarkResult r) =>
        AddHistory(t, new HistoryEntry(DateTime.Now, t.Drive.CardId, t.Drive.Label, HistoryKind.Speed,
            r.SeqWriteMBps, r.SeqReadMBps, r.RandWriteIops, r.RandReadIops, 0, 0, SpeedClass.Summary(r)));

    /// <summary>이력으로 건강 등급을 다시 계산해 표시한다.</summary>
    private void UpdateHealth(DriveItemViewModel t)
    {
        try
        {
            var verdict = HealthGrader.Grade(_history.For(t.Drive.CardId));
            t.Health = verdict.Grade == HealthGrade.정보없음 ? "" : verdict.Grade.ToString();
            t.HealthDetail = verdict.Reason;
        }
        catch (Exception ex)
        {
            Log("이력 읽기 실패: " + Friendly(ex));
        }
    }

    private void LoadHistoryRows()
    {
        HistoryRows.Clear();
        if (Selected is null) { SelectedVerdict = ""; return; }
        try
        {
            var entries = _history.For(Selected.Drive.CardId);
            foreach (var e in entries.Reverse()) HistoryRows.Add(e);
            var v = HealthGrader.Grade(entries);
            SelectedVerdict = $"{Selected.Title} — {v.Grade}: {v.Reason}";
        }
        catch (Exception ex)
        {
            SelectedVerdict = "이력을 읽을 수 없습니다: " + Friendly(ex);
        }
    }

    private Task StartVerifyAsync()
    {
        long max = VerifySize.Bytes;
        return RunOnDrivesAsync("용량 검증", CheckedDrives(), async (t, progress, ct) =>
        {
            var r = await CapacityVerifier.RunAsync(t.Drive.Root, max, false, progress, ct);
            string note = r.Ok
                ? $"{Format.Bytes(r.BytesVerified)} 검증, 오류 없음"
                : $"{Format.Bytes(r.BytesVerified)} 중 {Format.Bytes(r.MismatchBytes)} 불일치" +
                  (r.FirstErrorOffset >= 0 ? $", 첫 오류 위치 {Format.Bytes(r.FirstErrorOffset)}" : "") +
                  (r.WriteError is null ? "" : $", 쓰기 오류: {r.WriteError}");
            // 쓰기 오류로 중단됐는데 불일치가 0이어도 카드 문제로 기록한다
            long errorBytes = r.MismatchBytes > 0 ? r.MismatchBytes : (r.WriteError is null ? 0 : 1);
            Ui(() => AddHistory(t, new HistoryEntry(DateTime.Now, t.Drive.CardId, t.Drive.Label, HistoryKind.Verify,
                r.WriteMBps, r.ReadMBps, 0, 0, errorBytes, 0, note, r.BytesVerified)));
            return note;
        });
    }

    private Task StartScanAsync()
    {
        return RunOnDrivesAsync("읽기 스캔", CheckedDrives(), async (t, progress, ct) =>
        {
            using var dev = RawDevice.OpenVolume(t.Drive.Letter, write: false);
            var r = await SurfaceScanner.RunAsync(dev, progress, ct);
            string note = $"{Format.Bytes(r.BytesScanned)} 스캔, 읽기 오류 {r.ErrorBlocks}블록, 느린 구간 {r.SlowBlocks}블록, 평균 {r.AvgMBps:0.0} MB/s";
            Ui(() => AddHistory(t, new HistoryEntry(DateTime.Now, t.Drive.CardId, t.Drive.Label, HistoryKind.Scan,
                0, r.AvgMBps, 0, 0, 0, r.ErrorBlocks, note)));
            return note;
        });
    }
}
