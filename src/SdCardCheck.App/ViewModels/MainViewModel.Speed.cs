using Microsoft.Win32;
using SdCardCheck.App.Mvvm;
using SdCardCheck.Core.Benchmark;
using SdCardCheck.Core.Report;

namespace SdCardCheck.App.ViewModels;

public sealed partial class MainViewModel
{
    public record SizeOption(string Name, long Bytes);

    public IReadOnlyList<SizeOption> TestSizes { get; } =
    [
        new("256 MB (빠름)", 256L << 20),
        new("1 GB (권장)", 1L << 30),
        new("4 GB (정밀)", 4L << 30),
    ];

    private SizeOption _testSize = null!;
    public SizeOption TestSize { get => _testSize; set => Set(ref _testSize, value); }

    public RelayCommand StartSpeedCommand { get; private set; } = null!;
    public RelayCommand ExportCsvCommand { get; private set; } = null!;

    private void InitSpeed()
    {
        _testSize = TestSizes[1];
        StartSpeedCommand = new RelayCommand(async () => await StartSpeedAsync());
        ExportCsvCommand = new RelayCommand(ExportCsv, () => Drives.Any(d => d.SeqWrite is not null));
    }

    private Task StartSpeedAsync()
    {
        var options = new BenchmarkOptions(TestFileBytes: TestSize.Bytes);
        return RunOnDrivesAsync("속도 측정", CheckedDrives(), async (t, progress, ct) =>
        {
            var r = await BenchmarkRunner.RunAsync(t.Drive.Root, options, progress, ct);
            string classes = SpeedClass.Summary(r);
            Ui(() =>
            {
                t.SeqWrite = r.SeqWriteMBps;
                t.SeqWriteMin = r.SeqWriteMinMBps;
                t.SeqRead = r.SeqReadMBps;
                t.RandWrite = r.RandWriteIops;
                t.RandRead = r.RandReadIops;
                t.Classes = classes;
                t.MeasuredAt = DateTime.Now;
                RecordSpeed(t, r);
            });
            return $"쓰기 {r.SeqWriteMBps:0.0} / 읽기 {r.SeqReadMBps:0.0} MB/s, {classes}";
        });
    }

    private void ExportCsv()
    {
        var dlg = new SaveFileDialog
        {
            Filter = "CSV 파일|*.csv",
            FileName = $"SD카드_측정결과_{DateTime.Now:yyyyMMdd_HHmm}.csv"
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var rows = Drives.Where(d => d.SeqWrite is not null).Select(d => new ResultRow(
                d.MeasuredAt ?? DateTime.Now, d.Letter, d.Drive.Model, d.Drive.TotalBytes,
                d.SeqWrite ?? 0, d.SeqWriteMin ?? 0, d.SeqRead ?? 0, d.RandWrite ?? 0, d.RandRead ?? 0,
                d.Classes, d.Health));
            CsvExporter.Save(dlg.FileName, rows);
            Log("CSV 저장: " + dlg.FileName);
        }
        catch (Exception ex)
        {
            Log("CSV 저장 실패: " + Friendly(ex));
        }
    }
}
