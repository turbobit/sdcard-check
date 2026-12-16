using System.Windows;
using SdCardCheck.Core.Drives;
using SdCardCheck.Core.Health;
using SdCardCheck.Core.Recovery;

namespace SdCardCheck.App.ViewModels;

/// <summary>
/// 데모 모드(SdCardCheck.exe --demo): 실제 드라이브 대신 가상의 카드와 결과를 보여 준다.
/// 설명서용 화면을 개인 정보 없이 찍기 위한 것으로, 어떤 작업도 실제로 실행하지 않는다.
/// </summary>
public sealed partial class MainViewModel
{
    public static bool Demo { get; set; }

    private bool _demoLoaded;

    private static bool BlockInDemo()
    {
        if (!Demo) return false;
        MessageBox.Show("데모 모드에서는 작업을 실행하지 않습니다.", "데모 모드", MessageBoxButton.OK,
            MessageBoxImage.Information);
        return true;
    }

    private static string DemoHistoryPath => Path.Combine(Path.GetTempPath(), "sdcheck_demo_history.json");

    private void LoadDemo()
    {
        if (_demoLoaded) return;
        _demoLoaded = true;
        const long GB = 1L << 30;
        var a = new CardDrive("S:", "CAMERA_A", "exFAT", 64 * GB - 80_000_000, 41 * GB, true, "Generic SD Reader", "USB", 91, 0xA1);
        var b = new CardDrive("T:", "DASHCAM", "FAT32", 32 * GB - 40_000_000, 3 * GB, true, "Generic SD Reader", "USB", 92, 0xB2);
        var c = new CardDrive("U:", "DRONE", "exFAT", 128 * GB - 160_000_000, 97 * GB, true, "Multi Card Reader", "USB", 93, 0xC3);
        var d = new CardDrive("V:", "NEW_CARD", "exFAT", 256 * GB - 300_000_000, 255 * GB, true, "Multi Card Reader", "USB", 94, 0xD4);

        var now = DateTime.Now;
        HistoryEntry Speed(CardDrive x, int daysAgo, double w, double r, double rw, double rr, string cls) =>
            new(now.AddDays(-daysAgo), x.CardId, x.Label, HistoryKind.Speed, w, r, rw, rr, 0, 0, cls);
        var entries = new List<HistoryEntry>
        {
            Speed(a, 200, 68.4, 92.1, 780, 2350, "C10 · U3 · V60 · A1"),
            Speed(a, 90, 67.2, 91.8, 760, 2310, "C10 · U3 · V60 · A1"),
            new(now.AddDays(-90), a.CardId, a.Label, HistoryKind.Verify, 66.0, 90.2, 0, 0, 0, 0, "38.2 GB 검증, 오류 없음"),
            Speed(a, 0, 66.9, 91.5, 741, 2296, "C10 · U3 · V60 · A1"),
            Speed(b, 400, 21.5, 44.0, 310, 1650, "C10 · U1 · V10"),
            Speed(b, 0, 12.8, 43.1, 120, 1580, "C10 · U1 · V10"),
            new(now.AddDays(-1), d.CardId, d.Label, HistoryKind.Verify, 18.3, 20.1, 0, 0, 197_568_495_616, 0,
                "238.4 GB 중 184 GB 불일치, 첫 오류 위치 58.6 GB"),
        };
        try
        {
            File.Delete(DemoHistoryPath);
            _history = new HistoryStore(DemoHistoryPath);
            foreach (var e in entries) _history.Add(e);
        }
        catch (IOException) { }

        void Add(CardDrive drive, Action<DriveItemViewModel> setup)
        {
            var vm = new DriveItemViewModel(drive);
            setup(vm);
            Drives.Add(vm);
            UpdateHealth(vm);
        }
        Add(a, v =>
        {
            v.IsChecked = true; v.Status = "완료"; v.Progress = 100; v.MeasuredAt = now;
            (v.SeqWrite, v.SeqWriteMin, v.SeqRead, v.RandWrite, v.RandRead) = (66.9, 61.3, 91.5, 741, 2296);
            v.Classes = "C10 · U3 · V60 · A1";
        });
        Add(b, v =>
        {
            v.IsChecked = true; v.Status = "완료"; v.Progress = 100; v.MeasuredAt = now;
            (v.SeqWrite, v.SeqWriteMin, v.SeqRead, v.RandWrite, v.RandRead) = (12.8, 10.4, 43.1, 120, 1580);
            v.Classes = "C10 · U1 · V10";
        });
        Add(c, v =>
        {
            v.IsChecked = true; v.IsBusy = true; v.Status = "순차 쓰기"; v.Progress = 62; v.Speed = "41.3 MB/s";
        });
        Add(d, v => { v.Status = "대기"; });

        Selected = Drives[0];
        string[] names =
        [
            "IMG_4821.JPG", "IMG_4822.JPG", "IMG_4823.JPG", "MVI_4824.MP4", "IMG_4825.JPG", "IMG_4826.CR2",
            "여행 일정표.xlsx", "회의록_초안.docx", "IMG_4827.JPG", "MVI_4828.MP4",
        ];
        long[] sizes = [5_412_300, 5_120_884, 4_988_120, 312_400_512, 5_300_771, 27_840_112, 48_220, 91_300, 5_050_010, 188_300_420];
        for (int i = 0; i < names.Length; i++)
        {
            bool ok = i != 3 && i != 9;
            RecoveryItems.Add(new RecoveryItem
            {
                Name = names[i], Folder = i is 6 or 7 ? "문서" : "DCIM/100CANON", Size = sizes[i], IsChecked = ok,
                Chance = ok ? "높음" : "낮음(덮어쓰였을 수 있음)", Modified = now.AddDays(-3).AddMinutes(i * 7).ToString("yyyy-MM-dd HH:mm"),
                Deleted = new DeletedFile(names[i], "", sizes[i], 0, null, ok)
            });
        }
        RecoveryStatus = "삭제 파일 찾기: 10개 발견";
        RecoveryProgress = 100;
        RecoverySummary = "지워진 파일 10개 (복구 가능성 높음 8개). 복구할 항목을 체크한 뒤 [선택 항목 저장]을 누르세요.";
        _resultsKey = CurrentSource()?.Key ?? ""; // 데모 목록도 고른 카드의 결과로 묶는다(저장 버튼 상태가 실제와 같게)
        Log("데모 모드: 가상의 카드와 결과를 표시합니다. 실제 작업은 실행되지 않습니다.");
    }
}
