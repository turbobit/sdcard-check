using SdCardCheck.Core.Drives;

namespace SdCardCheck.Core.Safety;

/// <summary>모든 쓰기·파괴 작업이 반드시 거치는 관문.</summary>
public static class SafetyGuard
{
    /// <param name="systemDiskNumber">시스템 디스크 번호. null이면 자동 조회.</param>
    public static void EnsureWritable(CardDrive d, int? systemDiskNumber = null)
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
    }

    public static void EnsureOutputNotOnSource(string outputDir, CardDrive source)
    {
        var root = Path.GetPathRoot(Path.GetFullPath(outputDir))?.TrimEnd('\\') ?? "";
        if (string.Equals(root, source.Letter, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                $"복구 결과를 원본 드라이브({source.Letter})에 저장할 수 없습니다. 다른 드라이브를 선택하세요.");
    }
}
