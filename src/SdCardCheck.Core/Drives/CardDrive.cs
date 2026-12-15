namespace SdCardCheck.Core.Drives;

/// <summary>이동식 저장 장치의 볼륨 하나.</summary>
/// <param name="Letter">"E:" 형식.</param>
/// <param name="DiskNumber">물리 디스크 번호(\\.\PhysicalDriveN). 모르면 -1.</param>
public record CardDrive(
    string Letter,
    string Label,
    string FileSystem,
    long TotalBytes,
    long FreeBytes,
    bool IsRemovable,
    string Model,
    string BusType,
    int DiskNumber,
    uint VolumeSerial)
{
    public string Root => Letter + "\\";

    /// <summary>이력 추적용 카드 식별자.</summary>
    public string CardId => $"{VolumeSerial:X8}-{Model}-{TotalBytes}";

    public string DisplayName =>
        $"{Letter} {(string.IsNullOrEmpty(Label) ? "(이름 없음)" : Label)} · {Format.Bytes(TotalBytes)} · {FileSystem}";
}

public static class Format
{
    public static string Bytes(long b)
    {
        if (b < 0) return "?";
        string[] u = ["B", "KB", "MB", "GB", "TB"];
        double v = b;
        int i = 0;
        while (v >= 1000 && i < u.Length - 1) { v /= 1024; i++; }
        return i == 0 ? $"{b} B" : $"{v:0.#} {u[i]}";
    }
}
