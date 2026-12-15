using SdCardCheck.Core.Drives;

namespace SdCardCheck.Core.Safety;

/// <summary>모든 쓰기·파괴 작업이 반드시 거치는 관문.</summary>
public static class SafetyGuard
{
    /// <summary>
    /// 쓰기 직전에 호출한다. <paramref name="d"/>는 사용자가 확인한 시점의 카드 정보이고,
    /// 지금 그 드라이브 문자에 같은 카드가 그대로 있는지 다시 조회해 확인한다.
    /// </summary>
    /// <param name="systemDiskNumber">시스템 디스크 번호. null이면 자동 조회.</param>
    /// <param name="lookup">드라이브 문자로 현재 카드를 조회하는 함수. null이면 실제 장치를 조회.</param>
    public static void EnsureWritable(CardDrive d, int? systemDiskNumber = null,
        Func<string, CardDrive?>? lookup = null)
    {
        if (!d.IsRemovable)
            throw new InvalidOperationException($"{d.Letter} 은(는) 이동식 드라이브가 아니어서 작업할 수 없습니다.");

        var sysLetter = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
        if (string.Equals(d.Letter, sysLetter, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"{d.Letter} 은(는) 시스템 드라이브입니다.");

        if (d.DiskNumber < 0)
            throw new InvalidOperationException($"{d.Letter} 의 물리 디스크를 확인할 수 없어 작업을 중단합니다.");

        int sysDisk = systemDiskNumber ?? DriveEnumerator.GetDiskNumber(sysLetter);
        if (sysDisk >= 0 && d.DiskNumber == sysDisk)
            throw new InvalidOperationException($"{d.Letter} 은(는) 시스템 디스크(디스크 {sysDisk})에 있습니다.");

        EnsureSameCard(d, (lookup ?? DriveEnumerator.Find)(d.Letter));
    }

    /// <summary>확인한 카드(<paramref name="confirmed"/>)와 지금 꽂혀 있는 카드가 같은 장치인지 검사한다.</summary>
    /// <param name="current">지금 그 드라이브 문자에 있는 이동식 카드. 없으면 null.</param>
    public static void EnsureSameCard(CardDrive confirmed, CardDrive? current)
    {
        if (current is null)
            throw new InvalidOperationException(
                $"{confirmed.Letter} 카드를 찾을 수 없습니다(뽑혔거나 이동식 드라이브가 아님). 작업을 중단합니다.");
        if (current.DiskNumber != confirmed.DiskNumber || current.VolumeSerial != confirmed.VolumeSerial
            || current.TotalBytes != confirmed.TotalBytes || current.Model != confirmed.Model)
            throw new InvalidOperationException(
                $"{confirmed.Letter} 의 카드가 확인한 뒤 다른 장치로 바뀌었습니다. 작업을 중단합니다. 목록에서 카드를 다시 고르세요.");
    }

    /// <param name="diskOf">드라이브 문자의 물리 디스크 번호를 돌려주는 함수. null이면 실제 장치를 조회.</param>
    public static void EnsureOutputNotOnSource(string outputDir, CardDrive source, Func<string, int>? diskOf = null)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(outputDir))?.TrimEnd('\\') ?? "";
        bool sameLetter = string.Equals(root, source.Letter, StringComparison.OrdinalIgnoreCase);
        // 같은 카드의 다른 파티션도 원본이다
        bool sameDisk = !sameLetter && source.DiskNumber >= 0 && root.Length == 2
                        && (diskOf ?? DriveEnumerator.GetDiskNumber)(root) == source.DiskNumber;
        if (sameLetter || sameDisk)
            throw new InvalidOperationException(
                $"복구 결과를 원본 카드({source.Letter})에 저장할 수 없습니다. 다른 드라이브를 선택하세요.");
    }
}
