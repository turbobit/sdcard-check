using SdCardCheck.App.Mvvm;
using SdCardCheck.Core.Drives;

namespace SdCardCheck.App.ViewModels;

/// <summary>드라이브 한 개의 화면 상태(선택, 진행률, 측정 결과).</summary>
public sealed class DriveItemViewModel : ObservableObject
{
    private CardDrive _drive;
    private bool _isChecked, _isBusy;
    private string _status = "대기", _speed = "", _classes = "", _health = "", _healthDetail = "";
    private double _progress;
    private double? _seqWrite, _seqWriteMin, _seqRead, _randWrite, _randRead;

    public DriveItemViewModel(CardDrive drive)
    {
        _drive = drive;
        CancelCommand = new RelayCommand(() => Cts?.Cancel(), () => IsBusy);
    }

    public CardDrive Drive
    {
        get => _drive;
        set
        {
            if (Set(ref _drive, value))
            {
                Raise(nameof(Title)); Raise(nameof(Sub)); Raise(nameof(UsedPercent)); Raise(nameof(Letter));
            }
        }
    }

    public string Letter => _drive.Letter;
    public string Title => $"{_drive.Letter}  {(string.IsNullOrEmpty(_drive.Label) ? "(이름 없음)" : _drive.Label)}";
    // 첫 줄은 장치 이름, 둘째 줄은 용량. 값과 단위("41 GB")가 갈리지 않게 줄바꿈 없는 공백으로 잇는다.
    public string Sub => $"{_drive.Model}\n{Nb(Format.Bytes(_drive.TotalBytes))} · {_drive.FileSystem} · 여유\u00A0{Nb(Format.Bytes(_drive.FreeBytes))}";
    private static string Nb(string s) => s.Replace(' ', '\u00A0');
    public double UsedPercent => _drive.TotalBytes <= 0 ? 0 : 100.0 * (_drive.TotalBytes - _drive.FreeBytes) / _drive.TotalBytes;

    public bool IsChecked { get => _isChecked; set => Set(ref _isChecked, value); }
    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }
    public string Status { get => _status; set => Set(ref _status, value); }
    public string Speed { get => _speed; set => Set(ref _speed, value); }
    public double Progress { get => _progress; set => Set(ref _progress, value); }

    public double? SeqWrite { get => _seqWrite; set => Set(ref _seqWrite, value); }
    public double? SeqWriteMin { get => _seqWriteMin; set => Set(ref _seqWriteMin, value); }
    public double? SeqRead { get => _seqRead; set => Set(ref _seqRead, value); }
    public double? RandWrite { get => _randWrite; set => Set(ref _randWrite, value); }
    public double? RandRead { get => _randRead; set => Set(ref _randRead, value); }
    public string Classes { get => _classes; set => Set(ref _classes, value); }
    public string Health { get => _health; set => Set(ref _health, value); }
    public string HealthDetail { get => _healthDetail; set => Set(ref _healthDetail, value); }
    public DateTime? MeasuredAt { get; set; }

    public CancellationTokenSource? Cts { get; set; }
    public RelayCommand CancelCommand { get; }
}
