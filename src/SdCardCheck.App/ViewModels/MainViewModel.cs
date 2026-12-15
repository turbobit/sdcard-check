using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Threading;
using SdCardCheck.App.Mvvm;
using SdCardCheck.Core.Benchmark;
using SdCardCheck.Core.Drives;
using SdCardCheck.Core.Jobs;

namespace SdCardCheck.App.ViewModels;

/// <summary>공통 부분: 드라이브 목록, 병렬 작업 실행, 로그. 기능별 코드는 partial 파일에 있다.</summary>
public sealed partial class MainViewModel : ObservableObject
{
    private readonly DispatcherTimer _timer;
    private string _log = "";
    private DriveItemViewModel? _selected;

    public ObservableCollection<DriveItemViewModel> Drives { get; } = [];
    public string LogText { get => _log; private set => Set(ref _log, value); }

    /// <summary>목록에서 클릭한 드라이브(관리·복구 탭의 대상).</summary>
    public DriveItemViewModel? Selected
    {
        get => _selected;
        set { if (Set(ref _selected, value)) OnSelectedChanged(); }
    }

    public RelayCommand RefreshCommand { get; }
    public RelayCommand CheckAllCommand { get; }
    public RelayCommand CancelAllCommand { get; }

    public MainViewModel()
    {
        RefreshCommand = new RelayCommand(RefreshDrives);
        CheckAllCommand = new RelayCommand(() =>
        {
            bool all = Drives.All(d => d.IsChecked);
            foreach (var d in Drives) d.IsChecked = !all;
        });
        CancelAllCommand = new RelayCommand(() =>
        {
            foreach (var d in Drives) d.Cts?.Cancel();
            _recoveryCts?.Cancel();
        }, () => AnyBusy);
        InitSpeed();
        InitHealth();
        InitManage();
        InitRecovery();

        RefreshDrives();
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => RefreshDrives();
        _timer.Start();
        if (!Demo) Log(IsAdmin ? "준비됨." : "관리자 권한 없이 실행 중: 포맷·복구·읽기 스캔은 사용할 수 없습니다.");
    }

    public static bool IsAdmin
    {
        get
        {
            using var id = System.Security.Principal.WindowsIdentity.GetCurrent();
            return new System.Security.Principal.WindowsPrincipal(id)
                .IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>카드를 꽂거나 뽑으면 목록에 반영한다. 작업 중인 항목의 정보는 덮어쓰지 않는다.</summary>
    public async void RefreshDrives()
    {
        if (Demo) { LoadDemo(); return; }
        // 장치 조회는 상태가 나쁜 카드에서 오래 걸릴 수 있어 화면 스레드 밖에서 한다
        if (_refreshing) { _refreshAgain = true; return; }
        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                var current = await Task.Run(DriveEnumerator.GetCardDrives);
                ApplyDrives(current);
            } while (_refreshAgain);
        }
        catch (Exception ex) { Log("드라이브 조회 실패: " + ex.Message); }
        finally { _refreshing = false; }
    }

    private bool _refreshing, _refreshAgain;

    /// <summary>진행 중인 작업이 하나라도 있는지(카드별 작업 + 복구 작업).</summary>
    public bool AnyBusy => Drives.Any(d => d.IsBusy) || RecoveryBusy;

    private void ApplyDrives(IReadOnlyList<CardDrive> current)
    {
        foreach (var gone in Drives.Where(v => current.All(c => c.Letter != v.Letter)).ToList())
        {
            if (gone.IsBusy) continue; // 작업이 오류로 끝난 뒤 다음 갱신 때 제거된다
            Drives.Remove(gone);
            Log($"{gone.Letter} 제거됨");
        }
        foreach (var c in current)
        {
            var vm = Drives.FirstOrDefault(v => v.Letter == c.Letter);
            if (vm is null)
            {
                vm = new DriveItemViewModel(c);
                Drives.Add(vm);
                UpdateHealth(vm);
                Log($"{c.DisplayName} 연결됨");
            }
            else if (!vm.IsBusy && vm.Drive != c)
            {
                bool otherCard = vm.Drive.CardId != c.CardId;
                if (otherCard) ClearResults(vm);
                vm.Drive = c;
                if (otherCard) { UpdateHealth(vm); if (ReferenceEquals(vm, Selected)) OnSelectedChanged(); }
            }
        }
        if (Selected is null || !Drives.Contains(Selected)) Selected = Drives.FirstOrDefault();
    }

    private static void ClearResults(DriveItemViewModel vm)
    {
        vm.SeqWrite = vm.SeqWriteMin = vm.SeqRead = vm.RandWrite = vm.RandRead = null;
        vm.Classes = vm.Health = vm.HealthDetail = "";
        vm.Status = "대기";
        vm.Progress = 0;
        vm.MeasuredAt = null;
    }

    public void Log(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        LogText = LogText.Length > 60000 ? line : (LogText.Length == 0 ? line : LogText + Environment.NewLine + line);
    }

    private static void Ui(Action a)
    {
        var d = Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) a(); else d.Invoke(a);
    }

    private static T Ui<T>(Func<T> f)
    {
        var d = Application.Current?.Dispatcher;
        return d is null || d.CheckAccess() ? f() : d.Invoke(f);
    }

    private IReadOnlyList<DriveItemViewModel> CheckedDrives() => Drives.Where(d => d.IsChecked && !d.IsBusy).ToList();

    /// <summary>
    /// 선택한 드라이브들에 작업을 병렬로 실행한다(같은 물리 디스크는 직렬).
    /// work는 완료 메시지를 돌려준다. 한 드라이브의 오류·취소는 다른 드라이브에 영향을 주지 않는다.
    /// </summary>
    private async Task RunOnDrivesAsync(string opName, IReadOnlyList<DriveItemViewModel> targets,
        Func<DriveItemViewModel, IProgress<OpProgress>, CancellationToken, Task<string>> work)
    {
        if (BlockInDemo()) return;
        targets = targets.Where(t => !t.IsBusy).ToList();
        if (targets.Count == 0)
        {
            MessageBox.Show("왼쪽 목록에서 드라이브를 하나 이상 체크하세요.", opName, MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        var progress = new Dictionary<DriveItemViewModel, IProgress<OpProgress>>();
        foreach (var t in targets)
        {
            t.IsBusy = true;
            t.Status = "대기 중";
            t.Progress = 0;
            t.Speed = "";
            t.Cts = new CancellationTokenSource();
            var item = t;
            progress[t] = new Progress<OpProgress>(p =>
            {
                if (!item.IsBusy) return;
                item.Status = p.Stage;
                item.Progress = Math.Clamp(p.Fraction * 100, 0, 100);
                item.Speed = p.CurrentMBps > 0 ? $"{p.CurrentMBps:0.0} MB/s" : "";
            });
        }
        Log($"{opName} 시작: {string.Join(", ", targets.Select(t => t.Letter))}");

        await ParallelRunner.RunAsync(targets, t => t.Drive.DiskNumber, async (t, _) =>
        {
            string status;
            try
            {
                string msg = await work(t, progress[t], t.Cts!.Token);
                status = "완료";
                Ui(() => { t.Progress = 100; Log($"{t.Letter} {opName} 완료: {msg}"); });
            }
            catch (OperationCanceledException)
            {
                status = "취소됨";
                Ui(() => Log($"{t.Letter} {opName} 취소됨"));
            }
            catch (Exception ex)
            {
                string why = Friendly(ex);
                status = "오류: " + why;
                Ui(() => Log($"{t.Letter} {opName} 오류: {why}"));
            }
            Ui(() =>
            {
                t.IsBusy = false;
                t.Status = status;
                t.Speed = "";
                t.Cts?.Dispose();
                t.Cts = null;
            });
        }, CancellationToken.None);

        System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        RefreshDrives();
    }

    /// <summary>예외를 사용자가 이해할 문장으로 바꾼다.</summary>
    public static string Friendly(Exception ex)
    {
        int code = ex.HResult & 0xFFFF;
        return ex switch
        {
            UnauthorizedAccessException => "접근 거부 — 관리자 권한으로 실행했는지, 카드의 쓰기 방지 스위치가 꺼져 있는지 확인하세요.",
            IOException when code is 21 or 55 or 1006 or 1117 or 1167 or 2 or 3 => "장치 제거됨 또는 응답 없음",
            IOException when code == 19 => "쓰기 방지된 카드입니다.",
            IOException when code is 112 or 39 => "공간 부족",
            IOException when code == 23 => "데이터 오류(CRC) — 카드 불량 가능성",
            _ => ex.Message
        };
    }
}
