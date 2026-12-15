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
    public string SizeText => Format.Bytes(Size);
}

public sealed partial class MainViewModel
{
    private bool _useImage, _recoveryBusy;
    private string _imagePath = "", _recoveryStatus = "대기", _recoverySummary = "";
    private double _recoveryProgress;
    private CancellationTokenSource? _recoveryCts;
    private IReadOnlyList<FoundPartition> _foundPartitions = [];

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
            () => HasSource() && RecoveryItems.Any(i => i.IsChecked));
        CheckAllRecoveryCommand = new RelayCommand(() =>
        {
            bool all = RecoveryItems.All(i => i.IsChecked);
            foreach (var i in RecoveryItems) i.IsChecked = !all;
        }, () => RecoveryItems.Count > 0);
        InspectBootCommand = new RelayCommand(async () => await InspectBootAsync(), HasSource);
        RepairBootCommand = new RelayCommand(async () => await RepairBootAsync(), HasSource);
        FindPartitionsCommand = new RelayCommand(async () => await FindPartitionsAsync(), HasSource);
        WriteMbrCommand = new RelayCommand(async () => await WriteMbrAsync(), () => HasSource() && _foundPartitions.Count > 0);
        CancelRecoveryCommand = new RelayCommand(() => _recoveryCts?.Cancel(), () => RecoveryBusy);
    }

    private void OnRecoverySourceChanged()
    {
        Raise(nameof(RecoverySource));
        if (RecoveryBusy) return;
        RecoveryItems.Clear();
        _foundPartitions = [];
        RecoverySummary = "";
    }

    /// <summary>복구 원본을 연다. 카드는 물리 디스크 전체를 열고, 권한이 없으면 볼륨으로 대신한다.</summary>
    private (IBlockDevice dev, bool wholeDisk) OpenSource(bool write, bool forceCard = false)
    {
        // 백그라운드 스레드에서 불리므로 화면 상태는 UI 스레드에서 한 번에 읽어 온다
        var (image, d, letters) = Ui(() =>
        {
            bool useImage = UseImage && !forceCard;
            var drive = useImage ? null : Selected!.Drive;
            var sameDisk = drive is null
                ? []
                : Drives.Where(v => v.Drive.DiskNumber == drive.DiskNumber).Select(v => v.Letter).ToList();
            return (useImage ? ImagePath : null, drive, sameDisk);
        });
        if (image is not null) return (new ImageFileDevice(image, write), true);
        if (write) SafetyGuard.EnsureWritable(d!);
        try
        {
            return (RawDevice.OpenDisk(d!.DiskNumber, write, letters), true);
        }
        catch (UnauthorizedAccessException) when (!write)
        {
            return (RawDevice.OpenVolume(d!.Letter, false), false);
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
    private async Task RunRecoveryAsync(string name, Func<IProgress<OpProgress>, CancellationToken, Task<string>> work,
        bool forceCard = false)
    {
        if (RecoveryBusy || BlockInDemo()) return;
        var card = UseImage && !forceCard ? null : Selected;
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
        Log($"{name} 시작: {(card is null ? ImagePath : card.Title)}");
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
        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        RefreshDrives();
    }

    private async Task BackupImageAsync()
    {
        var d = Selected!.Drive;
        var dlg = new SaveFileDialog
        {
            Filter = "디스크 이미지|*.img", FileName = $"SD카드_{d.Letter.TrimEnd(':')}_{DateTime.Now:yyyyMMdd_HHmm}.img",
            Title = $"이미지 저장 위치 (필요 공간: {Format.Bytes(d.TotalBytes)})"
        };
        if (dlg.ShowDialog() != true) return;
        string path = dlg.FileName;
        await RunRecoveryAsync("이미지 백업", async (progress, ct) =>
        {
            SafetyGuard.EnsureOutputNotOnSource(Path.GetDirectoryName(path)!, d);
            var (dev, whole) = await Task.Run(() => OpenSource(false, forceCard: true), ct);
            using (dev)
            {
                var r = await ImageBackup.BackupAsync(dev, path, progress, ct);
                return $"{Format.Bytes(r.Bytes)} 저장 ({(whole ? "카드 전체" : "볼륨만 — 관리자 권한이 없어 파티션 표는 빠짐")})" +
                       (r.BadBlocks > 0 ? $", 읽지 못해 0으로 채운 조각 {r.BadBlocks}개(4KB 단위)" : "") + $" → {path}";
            }
        }, forceCard: true);
    }

    private async Task RestoreImageAsync()
    {
        var t = Selected!;
        var dlg = new OpenFileDialog { Filter = "디스크 이미지|*.img;*.bin;*.dd;*.raw|모든 파일|*.*", Title = "카드에 복원할 이미지" };
        if (dlg.ShowDialog() != true) return;
        string path = dlg.FileName;
        if (!ConfirmDangerWindow.Ask("이미지 복원",
                $"카드 전체를 이미지 내용으로 덮어씁니다. 카드의 현재 파일은 모두 사라집니다.\n이미지: {Path.GetFileName(path)}", t.Drive))
            return;
        await RunRecoveryAsync("이미지 복원", async (progress, ct) =>
        {
            SafetyGuard.EnsureOutputNotOnSource(Path.GetDirectoryName(path)!, t.Drive);
            var (dev, _) = await Task.Run(() => OpenSource(true, forceCard: true), ct);
            using (dev)
            {
                await ImageBackup.RestoreAsync(path, dev, progress, ct);
                (dev as RawDevice)?.UpdateProperties();
            }
            return "완료. 카드를 뽑았다가 다시 꽂으세요.";
        }, forceCard: true);
    }

    private Task FindDeletedAsync()
    {
        RecoveryItems.Clear();
        return RunRecoveryAsync("삭제 파일 찾기", async (progress, ct) =>
        {
            var found = await Task.Run(() =>
            {
                var (dev, _) = OpenSource(false);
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
            foreach (var f in found.OrderByDescending(f => f.LikelyRecoverable).ThenBy(f => f.Path).Take(50_000))
                RecoveryItems.Add(new RecoveryItem
                {
                    Name = f.Name, Folder = f.Path, Size = f.Size, Deleted = f,
                    Chance = f.LikelyRecoverable ? "높음" : "낮음(덮어쓰였을 수 있음)",
                    Modified = f.Modified?.ToString("yyyy-MM-dd HH:mm") ?? ""
                });
            int good = found.Count(f => f.LikelyRecoverable);
            RecoverySummary = found.Count == 0
                ? "지워진 파일 흔적을 찾지 못했습니다. FAT32·exFAT가 아니거나 포맷된 카드라면 [시그니처 검색]을 써 보세요."
                : $"지워진 파일 {found.Count:N0}개 (복구 가능성 높음 {good:N0}개). 복구할 항목을 체크한 뒤 [선택 항목 저장]을 누르세요.";
            return $"{found.Count:N0}개 발견";
        });
    }

    private Task CarveAsync()
    {
        RecoveryItems.Clear();
        return RunRecoveryAsync("시그니처 검색", async (progress, ct) =>
        {
            int count = 0;
            await Task.Run(() =>
            {
                var (dev, _) = OpenSource(false);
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
        var picked = RecoveryItems.Where(i => i.IsChecked).ToList();
        var dlg = new OpenFolderDialog { Title = "복구한 파일을 저장할 폴더 (원본 카드가 아닌 다른 드라이브)" };
        if (dlg.ShowDialog() != true) return;
        string outDir = dlg.FolderName;
        if (!UseImage)
        {
            try { SafetyGuard.EnsureOutputNotOnSource(outDir, Selected!.Drive); }
            catch (InvalidOperationException ex)
            {
                MessageBox.Show(ex.Message, "저장 위치", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
        }
        await RunRecoveryAsync("파일 저장", async (progress, ct) =>
        {
            int ok = 0, failed = 0;
            await Task.Run(() =>
            {
                var (dev, _) = OpenSource(false);
                using (dev)
                {
                    for (int i = 0; i < picked.Count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var item = picked[i];
                        try
                        {
                            if (item.Deleted is not null) RecoveryWriter.Save(dev, item.Deleted, outDir);
                            else RecoveryWriter.Save(dev, item.Carved!, outDir);
                            ok++;
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !IoErrors.IsDeviceGone(ex))
                        {
                            failed++;
                        }
                        progress.Report(new OpProgress($"파일 저장 {i + 1}/{picked.Count}", (i + 1.0) / picked.Count, 0));
                    }
                }
            }, ct);
            return $"{ok:N0}개 저장" + (failed > 0 ? $", {failed:N0}개 실패" : "") + $" → {outDir}";
        });
    }

    private Task InspectBootAsync() => RunRecoveryAsync("부트섹터 점검", async (_, ct) =>
    {
        string text = await Task.Run(() =>
        {
            var (dev, _) = OpenSource(false);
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

    private async Task RepairBootAsync()
    {
        if (!UseImage && !ConfirmDangerWindow.Ask("부트섹터 복구",
                "카드의 첫 부분(부트섹터)을 백업 사본으로 덮어씁니다. 파일 영역은 건드리지 않지만, 중요한 카드라면 먼저 이미지 백업을 하세요.",
                Selected!.Drive))
            return;
        if (UseImage && MessageBox.Show("이미지 파일의 부트섹터를 백업 사본으로 덮어씁니다. 계속할까요?", "부트섹터 복구",
                MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK)
            return;
        await RunRecoveryAsync("부트섹터 복구", async (_, ct) =>
        {
            string text = await Task.Run(() =>
            {
                var (dev, _) = OpenSource(true);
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

    private Task FindPartitionsAsync() => RunRecoveryAsync("파티션 찾기", async (progress, ct) =>
    {
        var (table, found) = await Task.Run(() =>
        {
            var (dev, whole) = OpenSource(false);
            using (dev)
            {
                if (!whole) throw new UnauthorizedAccessException();
                return (MbrWriter.Read(dev), PartitionFinder.Scan(dev, 0, progress, ct));
            }
        }, ct);
        _foundPartitions = found;
        string Describe(IEnumerable<FoundPartition> ps) => string.Join(", ",
            ps.Select(p => $"{p.FileSystem} {Format.Bytes(p.SizeBytes)} @ {Format.Bytes(p.OffsetBytes)}"));
        bool same = table.Select(p => (p.OffsetBytes, p.SizeBytes)).SequenceEqual(found.Select(p => (p.OffsetBytes, p.SizeBytes)));
        RecoverySummary =
            $"현재 파티션 표: {(table.Count == 0 ? "없음" : Describe(table))}\n" +
            $"흔적으로 찾은 파티션: {(found.Count == 0 ? "없음" : Describe(found))}\n" +
            (found.Count == 0 ? "되살릴 파티션을 찾지 못했습니다."
                : found.Any(p => p.OffsetBytes == 0) ? "파티션 표 없이 바로 파일시스템이 시작하는 카드입니다. 파티션 표를 쓸 필요가 없습니다."
                : same ? "파티션 표가 실제와 일치합니다. 다시 쓸 필요가 없습니다."
                : "파티션 표가 실제와 다릅니다. [파티션 표 다시 쓰기]로 되살릴 수 있습니다.");
        if (same || found.Any(p => p.OffsetBytes == 0)) _foundPartitions = [];
        return $"{found.Count}개 발견";
    });

    private async Task WriteMbrAsync()
    {
        var parts = _foundPartitions;
        if (!UseImage && !ConfirmDangerWindow.Ask("파티션 표 다시 쓰기",
                $"카드의 첫 섹터(파티션 표)를 새로 씁니다. 찾은 파티션 {parts.Count}개를 등록합니다. 파일 영역은 건드리지 않습니다.",
                Selected!.Drive))
            return;
        await RunRecoveryAsync("파티션 표 다시 쓰기", async (_, ct) =>
        {
            await Task.Run(() =>
            {
                var (dev, _) = OpenSource(true);
                using (dev)
                {
                    dev.Write(0, MbrWriter.Build(parts, dev.Length));
                    (dev as RawDevice)?.UpdateProperties();
                }
            }, ct);
            _foundPartitions = [];
            return "완료. 카드를 뽑았다가 다시 꽂으세요.";
        });
    }
}
