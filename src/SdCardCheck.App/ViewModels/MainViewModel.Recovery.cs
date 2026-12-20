using System.Collections.ObjectModel;
using System.Windows;
using Microsoft.Win32;
using SdCardCheck.App.Mvvm;
using SdCardCheck.App.Views;
using SdCardCheck.Core.Benchmark;
using SdCardCheck.Core.Drives;
using SdCardCheck.Core.IO;
using SdCardCheck.Core.Recovery;
using SdCardCheck.Core.Recovery.Carving;
using SdCardCheck.Core.Safety;

namespace SdCardCheck.App.ViewModels;

/// <summary>복구 결과 목록의 한 줄(삭제된 파일 또는 시그니처로 찾은 파일).</summary>
public sealed class RecoveryItem : ObservableObject
{
    private bool _isChecked;
    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }
    public required string Name { get; init; }
    public required string Folder { get; init; }
    public required long Size { get; init; }
    public required string Chance { get; init; }
    public string Modified { get; init; } = "";
    public DeletedFile? Deleted { get; init; }
    public CarvedFile? Carved { get; init; }
    /// <summary>지워진 폴더. 저장하면 안의 파일·하위 폴더까지 함께 저장한다.</summary>
    public bool IsFolder => Deleted?.IsFolder == true;
    public int FilesInside { get; init; }
    public string SizeText => IsFolder ? $"폴더 · 파일 {FilesInside:N0}개" : Format.Bytes(Size);
}

public sealed partial class MainViewModel
{
    /// <summary>
    /// 복구 작업의 대상. 명령을 누른 순간(확인창을 띄우기 전)에 한 번 정하고 끝까지 그 값만 쓴다.
    /// 확인창이 떠 있는 동안 목록의 선택이 바뀌어도 작업 대상은 바뀌지 않는다.
    /// </summary>
    private sealed record Source(string? Image, CardDrive? Card)
    {
        public string Key => Image ?? $"{Card!.Letter}|{Card.CardId}";
        public string Title => Image ?? Card!.DisplayName;
    }

    private bool _useImage, _recoveryBusy;
    private string _imagePath = "", _recoveryStatus = "대기", _recoverySummary = "";
    private double _recoveryProgress;
    private CancellationTokenSource? _recoveryCts;
    private IReadOnlyList<FoundPartition> _foundPartitions = [];
    private string _resultsKey = ""; // 목록·찾은 파티션이 어느 원본에서 나왔는지
    private IReadOnlyList<DeletedFile> _deletedAll = []; // 화면 목록이 잘려도 폴더를 펼칠 때는 전체에서 찾는다

    /// <summary>true면 카드 대신 이미지 파일에서 복구한다.</summary>
    public bool UseImage
    {
        get => _useImage;
        set { if (Set(ref _useImage, value)) { Raise(nameof(UseCard)); OnRecoverySourceChanged(); } }
    }
    public bool UseCard { get => !_useImage; set => UseImage = !value; }
    public string ImagePath { get => _imagePath; set { if (Set(ref _imagePath, value)) OnRecoverySourceChanged(); } }
    public string RecoverySource => UseImage
        ? (ImagePath.Length == 0 ? "이미지 파일을 고르세요." : ImagePath)
        : Selected?.Title ?? "왼쪽 목록에서 카드를 클릭해 고르세요.";

    public bool RecoveryBusy { get => _recoveryBusy; private set => Set(ref _recoveryBusy, value); }
    public string RecoveryStatus { get => _recoveryStatus; private set => Set(ref _recoveryStatus, value); }
    public string RecoverySummary { get => _recoverySummary; private set => Set(ref _recoverySummary, value); }
    public double RecoveryProgress { get => _recoveryProgress; private set => Set(ref _recoveryProgress, value); }
    public ObservableCollection<RecoveryItem> RecoveryItems { get; } = [];

    public RelayCommand BrowseImageCommand { get; private set; } = null!;
    public RelayCommand BackupImageCommand { get; private set; } = null!;
    public RelayCommand RestoreImageCommand { get; private set; } = null!;
    public RelayCommand FindDeletedCommand { get; private set; } = null!;
    public RelayCommand CarveCommand { get; private set; } = null!;
    public RelayCommand SaveRecoveredCommand { get; private set; } = null!;
    public RelayCommand CheckAllRecoveryCommand { get; private set; } = null!;
    public RelayCommand InspectBootCommand { get; private set; } = null!;
    public RelayCommand RepairBootCommand { get; private set; } = null!;
    public RelayCommand FindPartitionsCommand { get; private set; } = null!;
    public RelayCommand WriteMbrCommand { get; private set; } = null!;
    public RelayCommand CancelRecoveryCommand { get; private set; } = null!;

    private bool HasSource() => !RecoveryBusy && (UseImage ? File.Exists(ImagePath) : Selected is { IsBusy: false });
    private bool HasCard() => !RecoveryBusy && Selected is { IsBusy: false };

    private Source? CurrentSource() => UseImage
        ? (ImagePath.Length > 0 ? new Source(ImagePath, null) : null)
        : CardSource();
    private Source? CardSource() => Selected is { } s ? new Source(null, s.Drive) : null;

    /// <summary>화면의 결과가 지금 고른 원본에서 나온 것인지.</summary>
    private bool ResultsMatchSource() => _resultsKey.Length > 0 && CurrentSource()?.Key == _resultsKey;

    private void InitRecovery()
    {
        BrowseImageCommand = new RelayCommand(() =>
        {
            var dlg = new OpenFileDialog { Filter = "디스크 이미지|*.img;*.bin;*.dd;*.raw|모든 파일|*.*" };
            if (dlg.ShowDialog() == true) { ImagePath = dlg.FileName; UseImage = true; }
        });
        BackupImageCommand = new RelayCommand(async () => await BackupImageAsync(), HasCard);
        RestoreImageCommand = new RelayCommand(async () => await RestoreImageAsync(), HasCard);
        FindDeletedCommand = new RelayCommand(async () => await FindDeletedAsync(), HasSource);
        CarveCommand = new RelayCommand(async () => await CarveAsync(), HasSource);
        SaveRecoveredCommand = new RelayCommand(async () => await SaveRecoveredAsync(),
            () => HasSource() && ResultsMatchSource() && RecoveryItems.Any(i => i.IsChecked));
        CheckAllRecoveryCommand = new RelayCommand(() =>
        {
            bool all = RecoveryItems.All(i => i.IsChecked);
            foreach (var i in RecoveryItems) i.IsChecked = !all;
        }, () => RecoveryItems.Count > 0);
        InspectBootCommand = new RelayCommand(async () => await InspectBootAsync(), HasSource);
        RepairBootCommand = new RelayCommand(async () => await RepairBootAsync(), HasSource);
        FindPartitionsCommand = new RelayCommand(async () => await FindPartitionsAsync(), HasSource);
        WriteMbrCommand = new RelayCommand(async () => await WriteMbrAsync(),
            () => HasSource() && ResultsMatchSource() && _foundPartitions.Count > 0);
        CancelRecoveryCommand = new RelayCommand(() => _recoveryCts?.Cancel(), () => RecoveryBusy);
    }

    private void OnRecoverySourceChanged()
    {
        Raise(nameof(RecoverySource));
        // 작업 중에는 건드리지 않는다. 작업이 끝날 때 원본이 달라져 있으면 그때 지운다(RunRecoveryAsync).
        if (!RecoveryBusy) ClearRecoveryResults();
    }

    private void ClearRecoveryResults()
    {
        RecoveryItems.Clear();
        _deletedAll = [];
        _foundPartitions = [];
        _resultsKey = "";
        RecoverySummary = "";
    }

    /// <summary>복구 원본을 연다. 카드는 물리 디스크 전체를 열고, 권한이 없으면 볼륨으로 대신한다.</summary>
    private static (IBlockDevice dev, bool wholeDisk) OpenSource(Source src, bool write)
    {
        if (src.Image is not null) return (new ImageFileDevice(src.Image, write), true);
        var d = src.Card!;
        // 사용자가 확인한 카드가 지금도 그 자리에 그대로 있는지 실제 장치에 다시 묻는다
        if (write) SafetyGuard.EnsureWritable(d);
        else SafetyGuard.EnsureSameCard(d, DriveEnumerator.Find(d.Letter));
        var letters = DriveEnumerator.GetCardDrives().Where(v => v.DiskNumber == d.DiskNumber)
            .Select(v => v.Letter).ToList();
        try
        {
            return (RawDevice.OpenDisk(d.DiskNumber, write, letters), true);
        }
        catch (UnauthorizedAccessException) when (!write)
        {
            return (RawDevice.OpenVolume(d.Letter, false), false);
        }
    }

    /// <summary>파일시스템이 시작하는 위치들. 파티션 표가 없으면 부트섹터 흔적으로 찾는다.</summary>
    private static List<long> PartitionOffsets(IBlockDevice dev, CancellationToken ct)
    {
        if (dev.Length >= 512 && BootSectors.Identify(dev.ReadBytes(0, 512)) is not null) return [0];
        var fromTable = MbrWriter.Read(dev).Where(p => p.FileSystem != "GPT").Select(p => p.OffsetBytes).ToList();
        if (fromTable.Count > 0) return fromTable;
        var found = PartitionFinder.Scan(dev, 512L << 20, null, ct).Select(p => p.OffsetBytes).ToList();
        return found.Count > 0 ? found : [0];
    }

    /// <summary>복구 작업 하나를 실행하면서 상태 줄·진행률·취소·오류 표시를 맡는다.</summary>
    private async Task RunRecoveryAsync(string name, Source src,
        Func<IProgress<OpProgress>, CancellationToken, Task<string>> work)
    {
        if (RecoveryBusy || BlockInDemo()) return;
        var card = src.Card is null ? null : Drives.FirstOrDefault(v => v.Letter == src.Card.Letter);
        if (card is { IsBusy: true }) return;
        RecoveryBusy = true;
        if (card is not null) { card.IsBusy = true; card.Status = name; }
        RecoveryProgress = 0;
        RecoveryStatus = name + " 중…";
        _recoveryCts = new CancellationTokenSource();
        var progress = new Progress<OpProgress>(p =>
        {
            if (!RecoveryBusy) return;
            RecoveryStatus = p.CurrentMBps > 0 ? $"{p.Stage} · {p.CurrentMBps:0.0} MB/s" : p.Stage;
            RecoveryProgress = Math.Clamp(p.Fraction * 100, 0, 100);
        });
        Log($"{name} 시작: {src.Title}");
        string result;
        try
        {
            result = await work(progress, _recoveryCts.Token);
            RecoveryProgress = 100;
        }
        catch (OperationCanceledException) { result = "취소됨"; }
        catch (Exception ex) { result = "오류: " + Friendly(ex); }

        RecoveryBusy = false;
        RecoveryStatus = $"{name}: {result}";
        Log($"{name}: {result}");
        _recoveryCts.Dispose();
        _recoveryCts = null;
        if (card is not null) { card.IsBusy = false; card.Status = "대기"; }
        // 작업하는 동안 다른 카드를 골랐다면, 화면의 결과는 지금 원본의 것이 아니다
        if (_resultsKey.Length > 0 && !ResultsMatchSource()) ClearRecoveryResults();
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        RefreshDrives();
    }

    private async Task BackupImageAsync()
    {
        if (CardSource() is not { } src) return;
        var d = src.Card!;
        var dlg = new SaveFileDialog
        {
            Filter = "디스크 이미지|*.img", FileName = $"SD카드_{d.Letter.TrimEnd(':')}_{DateTime.Now:yyyyMMdd_HHmm}.img",
            Title = $"이미지 저장 위치 (필요 공간: {Format.Bytes(d.TotalBytes)})"
        };
        if (dlg.ShowDialog() != true) return;
        string path = dlg.FileName;
        await RunRecoveryAsync("이미지 백업", src, async (progress, ct) =>
        {
            var (dev, whole) = await Task.Run(() =>
            {
                SafetyGuard.EnsureOutputNotOnSource(Path.GetDirectoryName(path)!, d);
                return OpenSource(src, false);
            }, ct);
            using (dev)
            {
                var r = await ImageBackup.BackupAsync(dev, path, progress, ct);
                return $"{Format.Bytes(r.Bytes)} 저장 ({(whole ? "카드 전체" : "볼륨만 — 관리자 권한이 없어 파티션 표는 빠짐")})" +
                       (r.BadBlocks > 0 ? $", 읽지 못해 0으로 채운 조각 {r.BadBlocks}개(4KB 단위)" : "") + $" → {path}";
            }
        });
    }

    private async Task RestoreImageAsync()
    {
        if (CardSource() is not { } src) return;
        var d = src.Card!;
        var dlg = new OpenFileDialog { Filter = "디스크 이미지|*.img;*.bin;*.dd;*.raw|모든 파일|*.*", Title = "카드에 복원할 이미지" };
        if (dlg.ShowDialog() != true) return;
        string path = dlg.FileName;
        if (!ConfirmDangerWindow.Ask("이미지 복원",
                $"카드 전체를 이미지 내용으로 덮어씁니다. 카드의 현재 파일은 모두 사라집니다.\n이미지: {Path.GetFileName(path)}", d))
            return;
        await RunRecoveryAsync("이미지 복원", src, async (progress, ct) =>
        {
            var (dev, _) = await Task.Run(() =>
            {
                SafetyGuard.EnsureOutputNotOnSource(Path.GetDirectoryName(path)!, d);
                return OpenSource(src, true);
            }, ct);
            using (dev)
            {
                await ImageBackup.RestoreAsync(path, dev, progress, ct);
                (dev as RawDevice)?.UpdateProperties();
            }
            return "완료. 카드를 뽑았다가 다시 꽂으세요.";
        });
    }

    private Task FindDeletedAsync()
    {
        if (CurrentSource() is not { } src) return Task.CompletedTask;
        ClearRecoveryResults();
        _resultsKey = src.Key;
        return RunRecoveryAsync("삭제 파일 찾기", src, async (progress, ct) =>
        {
            var found = await Task.Run(() =>
            {
                var (dev, _) = OpenSource(src, false);
                using (dev)
                {
                    var list = new List<DeletedFile>();
                    foreach (long part in PartitionOffsets(dev, ct))
                    {
                        list.AddRange(FatDeletedScanner.Scan(dev, part, ct));
                        list.AddRange(ExFatDeletedScanner.Scan(dev, part, ct));
                    }
                    return list;
                }
            }, ct);
            _deletedAll = found;
            var inside = RecoveryWriter.CountFiles(found);
            foreach (var f in found.OrderByDescending(f => f.IsFolder).ThenByDescending(f => f.LikelyRecoverable)
                         .ThenBy(f => f.Path).Take(50_000))
                RecoveryItems.Add(new RecoveryItem
                {
                    Name = f.IsFolder ? f.Name + "\\" : f.Name, Folder = f.Path, Size = f.Size, Deleted = f,
                    FilesInside = f.IsFolder ? inside.GetValueOrDefault(f.FullPath) : 0,
                    Chance = f.IsFolder ? "안의 파일까지 함께 복구" : f.LikelyRecoverable ? "높음" : "낮음(덮어쓰였을 수 있음)",
                    Modified = f.Modified?.ToString("yyyy-MM-dd HH:mm") ?? ""
                });
            int files = found.Count(f => !f.IsFolder), dirs = found.Count - files;
            int good = found.Count(f => !f.IsFolder && f.LikelyRecoverable);
            RecoverySummary = found.Count == 0
                ? "지워진 파일 흔적을 찾지 못했습니다. FAT32·exFAT가 아니거나 포맷된 카드라면 [시그니처 검색]을 써 보세요."
                : $"지워진 파일 {files:N0}개 (복구 가능성 높음 {good:N0}개)" + (dirs > 0 ? $", 지워진 폴더 {dirs:N0}개" : "") +
                  ". 복구할 항목을 체크한 뒤 [선택 항목 저장]을 누르세요. 폴더를 체크하면 안의 파일·하위 폴더까지 원래 구조대로 다른 드라이브에 저장합니다.";
            return $"{found.Count:N0}개 발견";
        });
    }

    private Task CarveAsync()
    {
        if (CurrentSource() is not { } src) return Task.CompletedTask;
        ClearRecoveryResults();
        _resultsKey = src.Key;
        return RunRecoveryAsync("시그니처 검색", src, async (progress, ct) =>
        {
            int count = 0;
            await Task.Run(() =>
            {
                var (dev, _) = OpenSource(src, false);
                using (dev)
                {
                    var batch = new List<CarvedFile>();
                    void Flush()
                    {
                        if (batch.Count == 0) return;
                        var items = batch.ToList();
                        batch.Clear();
                        Ui(() =>
                        {
                            foreach (var c in items)
                                RecoveryItems.Add(new RecoveryItem
                                {
                                    Name = $"복구_{c.Offset / 512:D10}.{c.Ext}", Folder = c.Ext, Size = c.Length,
                                    Carved = c, Chance = "구조 확인됨"
                                });
                        });
                    }
                    try
                    {
                        foreach (var c in FileCarver.Scan(dev, CarveFormats.All, progress, ct))
                        {
                            batch.Add(c);
                            count++;
                            if (batch.Count >= 50) Flush();
                        }
                    }
                    finally { Flush(); } // 취소해도 그때까지 찾은 파일은 목록에 남긴다
                }
            }, ct);
            RecoverySummary = count == 0
                ? "알려진 형식의 파일을 찾지 못했습니다."
                : $"파일 {count:N0}개를 찾았습니다. 이 방법은 파일 이름을 알 수 없고, 조각난 파일은 일부만 복구될 수 있습니다.";
            return $"{count:N0}개 발견";
        });
    }

    private async Task SaveRecoveredAsync()
    {
        if (CurrentSource() is not { } src || src.Key != _resultsKey) { ClearRecoveryResults(); return; }
        var picked = RecoveryItems.Where(i => i.IsChecked).ToList();
        var all = _deletedAll;
        var dlg = new OpenFolderDialog { Title = "복구한 파일을 저장할 폴더 (원본 카드가 아닌 다른 드라이브)" };
        if (dlg.ShowDialog() != true) return;
        string outDir = dlg.FolderName;
        if (src.Card is not null)
        {
            try { SafetyGuard.EnsureOutputNotOnSource(outDir, src.Card); }
            catch (InvalidOperationException ex)
            {
                MessageBox.Show(ex.Message, "저장 위치", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        await RunRecoveryAsync("파일 저장", src, async (progress, ct) =>
        {
            int ok = 0, failed = 0, dirs = 0;
            var deleted = picked.Where(i => i.Deleted is not null).Select(i => i.Deleted!).ToList();
            var carved = picked.Where(i => i.Carved is not null).Select(i => i.Carved!).ToList();
            await Task.Run(() =>
            {
                var (dev, _) = OpenSource(src, false);
                using (dev)
                {
                    // 지워진 파일·폴더: 폴더는 안의 것까지 펼쳐 원래 구조대로 저장
                    var r = RecoveryWriter.SaveSelection(dev, deleted, all, outDir,
                        (n, total) => progress.Report(new OpProgress($"파일 저장 {n:N0}/{total:N0}", (double)n / total, 0)), ct);
                    ok += r.Files; dirs += r.Folders; failed += r.Failed;
                    for (int i = 0; i < carved.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        try { RecoveryWriter.Save(dev, carved[i], outDir); ok++; }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !IoErrors.IsDeviceGone(ex))
                        {
                            failed++;
                        }
                        progress.Report(new OpProgress($"파일 저장 {i + 1}/{carved.Count}", (i + 1.0) / carved.Count, 0));
                    }
                }
            }, ct);
            return $"파일 {ok:N0}개" + (dirs > 0 ? $", 폴더 {dirs:N0}개" : "") + " 저장" +
                   (failed > 0 ? $", {failed:N0}개 실패" : "") + $" → {outDir}";
        });
    }

    private Task InspectBootAsync()
    {
        if (CurrentSource() is not { } src) return Task.CompletedTask;
        return RunRecoveryAsync("부트섹터 점검", src, async (_, ct) =>
        {
            string text = await Task.Run(() =>
            {
                var (dev, _) = OpenSource(src, false);
                using (dev)
                {
                    var lines = PartitionOffsets(dev, ct).Select(off =>
                    {
                        var r = BootSectorRepair.Inspect(dev, off);
                        return $"위치 {Format.Bytes(off)}: {r.State.ToString().Replace('_', ' ')}" +
                               $"{(r.FileSystem.Length > 0 ? $" ({r.FileSystem})" : "")} — {r.Detail}";
                    });
                    return string.Join("\n", lines);
                }
            }, ct);
            RecoverySummary = text;
            return text.Replace("\n", " / ");
        });
    }

    private async Task RepairBootAsync()
    {
        if (CurrentSource() is not { } src) return;
        if (src.Card is not null && !ConfirmDangerWindow.Ask("부트섹터 복구",
                "카드의 첫 부분(부트섹터)을 백업 사본으로 덮어씁니다. 파일 영역은 건드리지 않지만, 중요한 카드라면 먼저 이미지 백업을 하세요.",
                src.Card))
            return;
        if (src.Card is null && MessageBox.Show("이미지 파일의 부트섹터를 백업 사본으로 덮어씁니다. 계속할까요?", "부트섹터 복구",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;
        await RunRecoveryAsync("부트섹터 복구", src, async (_, ct) =>
        {
            string text = await Task.Run(() =>
            {
                var (dev, _) = OpenSource(src, true);
                using (dev)
                {
                    var results = new List<string>();
                    foreach (long off in PartitionOffsets(dev, ct))
                    {
                        var state = BootSectorRepair.Inspect(dev, off);
                        results.Add(state.State == BootState.손상_백업있음
                            ? $"위치 {Format.Bytes(off)}: {BootSectorRepair.Repair(dev, off)}"
                            : $"위치 {Format.Bytes(off)}: 복구하지 않음 — {state.Detail}");
                    }
                    (dev as RawDevice)?.UpdateProperties();
                    return string.Join("\n", results);
                }
            }, ct);
            RecoverySummary = text;
            return text.Replace("\n", " / ");
        });
    }

    private Task FindPartitionsAsync()
    {
        if (CurrentSource() is not { } src) return Task.CompletedTask;
        ClearRecoveryResults();
        _resultsKey = src.Key;
        return RunRecoveryAsync("파티션 찾기", src, async (progress, ct) =>
        {
            var (table, found) = await Task.Run(() =>
            {
                var (dev, whole) = OpenSource(src, false);
                using (dev)
                {
                    if (!whole) throw new UnauthorizedAccessException();
                    return (MbrWriter.Read(dev), PartitionFinder.Scan(dev, 0, progress, ct));
                }
            }, ct);
            static string Describe(IEnumerable<FoundPartition> ps) => string.Join(", ",
                ps.Select(p => $"{p.FileSystem} {Format.Bytes(p.SizeBytes)} @ {Format.Bytes(p.OffsetBytes)}"));
            bool same = table.Select(p => (p.OffsetBytes, p.SizeBytes))
                .SequenceEqual(found.Select(p => (p.OffsetBytes, p.SizeBytes)));
            bool canRewrite = MbrWriter.SafeToRewrite(table, found);
            _foundPartitions = canRewrite ? found : [];
            RecoverySummary =
                $"현재 파티션 표: {(table.Count == 0 ? "없음" : Describe(table))}\n" +
                $"흔적으로 찾은 파티션: {(found.Count == 0 ? "없음" : Describe(found))}\n" +
                (found.Count == 0 ? "되살릴 파티션을 찾지 못했습니다."
                    : found.Any(p => p.OffsetBytes == 0) ? "파티션 표 없이 바로 파일시스템이 시작하는 카드입니다. 파티션 표를 쓸 필요가 없습니다."
                    : same ? "파티션 표가 실제와 일치합니다. 다시 쓸 필요가 없습니다."
                    : canRewrite ? "파티션 표가 비어 있습니다. [파티션 표 다시 쓰기]로 찾은 파티션을 등록할 수 있습니다."
                    : "파티션 표가 찾은 결과와 다르지만 표에 이미 등록된 파티션이 있어 자동으로 다시 쓰지 않습니다. " +
                      "이 프로그램이 알아보지 못하는 파티션(리눅스용 등)이 지워질 수 있기 때문입니다.");
            return $"{found.Count}개 발견";
        });
    }

    private async Task WriteMbrAsync()
    {
        if (CurrentSource() is not { } src || src.Key != _resultsKey) { ClearRecoveryResults(); return; }
        var parts = _foundPartitions;
        if (src.Card is not null && !ConfirmDangerWindow.Ask("파티션 표 다시 쓰기",
                $"카드의 첫 섹터(파티션 표)를 새로 씁니다. 찾은 파티션 {parts.Count}개를 등록합니다. 파일 영역은 건드리지 않습니다.",
                src.Card))
            return;
        if (src.Card is null && MessageBox.Show("이미지 파일의 첫 섹터(파티션 표)를 새로 씁니다. 계속할까요?", "파티션 표 다시 쓰기",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;
        await RunRecoveryAsync("파티션 표 다시 쓰기", src, async (_, ct) =>
        {
            string backup = await Task.Run(() =>
            {
                var (dev, _) = OpenSource(src, true);
                using (dev)
                {
                    // 찾은 뒤로 표가 달라졌을 수 있으니 쓰기 직전에 다시 확인한다
                    if (!MbrWriter.SafeToRewrite(MbrWriter.Read(dev), parts))
                        throw new InvalidOperationException("파티션 표가 비어 있지 않아 다시 쓰지 않았습니다. [파티션 찾기]를 다시 실행하세요.");
                    byte[] mbr = MbrWriter.Build(parts, dev.Length);
                    // 되돌릴 수 있게 원래 첫 섹터를 보관한다
                    Directory.CreateDirectory(AppPaths.DataDir);
                    string file = Path.Combine(AppPaths.DataDir, $"mbr-backup-{DateTime.Now:yyyyMMdd-HHmmss}.bin");
                    File.WriteAllBytes(file, dev.ReadBytes(0, 512));
                    dev.Write(0, mbr);
                    (dev as RawDevice)?.UpdateProperties();
                    return file;
                }
            }, ct);
            _foundPartitions = [];
            return $"완료. 카드를 뽑았다가 다시 꽂으세요. 원래 첫 섹터는 {backup} 에 보관했습니다.";
        });
    }
}
