using SdCardCheck.App.Mvvm;
using SdCardCheck.App.Views;
using SdCardCheck.Core.Manage;

namespace SdCardCheck.App.ViewModels;

public sealed partial class MainViewModel
{
    private string _formatFs = "exFAT", _volumeLabel = "";
    private bool _quickFormat = true;

    public IReadOnlyList<string> FileSystems { get; } = FormatService.FileSystems;
    public string FormatFs { get => _formatFs; set => Set(ref _formatFs, value); }
    public string VolumeLabel { get => _volumeLabel; set => Set(ref _volumeLabel, value); }
    public bool QuickFormat { get => _quickFormat; set => Set(ref _quickFormat, value); }

    public string SelectedInfo => Selected is null
        ? "왼쪽 목록에서 카드를 클릭해 고르세요."
        : $"{Selected.Title}  —  {Selected.Sub.Replace("\n", " · ")}";

    public RelayCommand FormatCommand { get; private set; } = null!;
    public RelayCommand CheckFsCommand { get; private set; } = null!;
    public RelayCommand RepairFsCommand { get; private set; } = null!;
    public RelayCommand RecreateCommand { get; private set; } = null!;

    private bool CanManage() => Selected is { IsBusy: false };

    private void InitManage()
    {
        FormatCommand = new RelayCommand(async () => await FormatAsync(), CanManage);
        CheckFsCommand = new RelayCommand(async () => await ChkdskAsync(false), CanManage);
        RepairFsCommand = new RelayCommand(async () => await ChkdskAsync(true), CanManage);
        RecreateCommand = new RelayCommand(async () => await RecreateAsync(), CanManage);
    }

    private void OnSelectedChanged()
    {
        Raise(nameof(SelectedInfo));
        LoadHistoryRows();
        OnRecoverySourceChanged();
    }

    private IProgress<string> LogProgress(string letter) => new Progress<string>(line => Log($"{letter} {line}"));

    private async Task FormatAsync()
    {
        var t = Selected!;
        var confirmed = t.Drive; // 확인창에 보여 준 카드. 쓰기 직전에 SafetyGuard가 같은 카드인지 다시 확인한다
        string fs = FormatFs, label = VolumeLabel;
        bool quick = QuickFormat;
        if (!ConfirmDangerWindow.Ask("포맷", $"이 카드의 모든 파일이 지워집니다. ({fs}{(quick ? ", 빠른 포맷" : ", 전체 포맷")})", confirmed))
            return;
        var log = LogProgress(t.Letter);
        await RunOnDrivesAsync("포맷", [t], async (d, progress, ct) =>
        {
            progress.Report(new("포맷 중", 0.5, 0));
            await FormatService.FormatAsync(confirmed, fs, label, quick, log, ct);
            return fs;
        });
    }

    private async Task ChkdskAsync(bool fix)
    {
        var t = Selected!;
        var confirmed = t.Drive;
        var log = LogProgress(t.Letter);
        await RunOnDrivesAsync(fix ? "오류 복구" : "오류 검사", [t], async (d, progress, ct) =>
        {
            progress.Report(new(fix ? "오류 복구 중" : "오류 검사 중", 0.5, 0));
            return await ChkdskService.RunAsync(confirmed, fix, log, ct);
        });
    }

    private async Task RecreateAsync()
    {
        var t = Selected!;
        var confirmed = t.Drive;
        string fs = FormatFs, label = VolumeLabel;
        if (!ConfirmDangerWindow.Ask("파티션 초기화",
                $"카드의 파티션을 모두 지우고 하나로 다시 만든 뒤 {fs}로 포맷합니다. 모든 파일이 지워집니다.", confirmed))
            return;
        var log = LogProgress(t.Letter);
        await RunOnDrivesAsync("파티션 초기화", [t], async (d, progress, ct) =>
        {
            progress.Report(new("파티션 다시 만드는 중", 0.5, 0));
            await PartitionService.RecreateAsync(confirmed, fs, label, log, ct);
            return fs;
        });
    }
}
