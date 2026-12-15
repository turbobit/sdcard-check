using System.Text;
using System.Text.RegularExpressions;
using SdCardCheck.Core.Drives;
using SdCardCheck.Core.IO;
using SdCardCheck.Core.Safety;

namespace SdCardCheck.Core.Manage;

public static class FormatService
{
    public static readonly string[] FileSystems = ["exFAT", "FAT32", "NTFS"];
    private const long WindowsFat32Limit = 32L << 30;

    /// <summary>Windows 기본 포맷이 거부하는 큰 FAT32인지.</summary>
    public static bool NeedsCustomFat32(string fs, long bytes) =>
        fs.Equals("FAT32", StringComparison.OrdinalIgnoreCase) && bytes > WindowsFat32Limit;

    public static string SanitizeLabel(string label, string fs)
    {
        if (fs.Equals("FAT32", StringComparison.OrdinalIgnoreCase))
            return Fat32Formatter.CleanLabel(label);
        var sb = new StringBuilder();
        foreach (char c in label)
            if (!char.IsControl(c) && "\"*/\\|<>?:%&^".IndexOf(c) < 0) sb.Append(c);
        string s = sb.ToString().Trim();
        int max = fs.Equals("NTFS", StringComparison.OrdinalIgnoreCase) ? 32 : 11;
        return s.Length > max ? s[..max].Trim() : s;
    }

    public static string BuildFormatArgs(string letter, string fs, string label, bool quick)
    {
        if (!FileSystems.Contains(fs, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("지원하지 않는 파일시스템: " + fs);
        label = SanitizeLabel(label, fs);
        var sb = new StringBuilder($"{letter} /FS:{fs}");
        if (label.Length > 0) sb.Append(label.Contains(' ') ? $" /V:\"{label}\"" : $" /V:{label}");
        if (quick) sb.Append(" /Q");
        sb.Append(" /Y");
        return sb.ToString();
    }

    /// <summary>카드를 포맷한다. 카드의 모든 데이터가 지워진다.</summary>
    public static async Task FormatAsync(CardDrive d, string fs, string label, bool quick, IProgress<string>? log,
        CancellationToken ct)
    {
        SafetyGuard.EnsureWritable(d);
        if (!FileSystems.Contains(fs, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("지원하지 않는 파일시스템: " + fs);

        await FormatVolumeAsync(d.Letter, d.TotalBytes, fs, label, quick, log, ct);
    }

    /// <summary>안전 검사를 마친 볼륨을 포맷한다. 호출하는 쪽이 대상을 확인할 책임이 있다.</summary>
    internal static async Task FormatVolumeAsync(string letter, long volumeBytes, string fs, string label, bool quick,
        IProgress<string>? log, CancellationToken ct)
    {
        if (NeedsCustomFat32(fs, volumeBytes))
        {
            log?.Report($"{letter} 32GB 초과 FAT32: 자체 포맷터로 포맷합니다.");
            await Task.Run(() =>
            {
                using var dev = RawDevice.OpenVolume(letter, write: true);
                Fat32Formatter.Format(dev, 0, dev.Length, label, dev.PartitionOffset / 512);
            }, ct);
            log?.Report("포맷 완료.");
            return;
        }

        // 이름을 주지 않으면 format이 이름을 물어본다: 빈 줄로 답한다
        int code = await ProcessRunner.RunAsync(ProcessRunner.System32("format.com"),
            BuildFormatArgs(letter, fs, label, quick), "\r\n\r\n", log, ct);
        if (code != 0) throw new IOException($"포맷 실패(종료 코드 {code}). 위 기록을 확인하세요.");
    }
}

public static class ChkdskService
{
    /// <summary>파일시스템 오류를 검사(fix=false)하거나 고친다(fix=true, chkdsk /f).</summary>
    /// <returns>사람이 읽을 결과 요약.</returns>
    public static async Task<string> RunAsync(CardDrive d, bool fix, IProgress<string>? log, CancellationToken ct)
    {
        SafetyGuard.EnsureWritable(d);
        // /x: 필요하면 볼륨을 강제로 분리(열린 핸들 때문에 복구가 예약으로 넘어가는 것을 막는다)
        int code = await ProcessRunner.RunAsync(ProcessRunner.System32("chkdsk.exe"),
            fix ? $"{d.Letter} /f /x" : d.Letter, fix ? "N\r\n" : null, log, ct);
        return code switch
        {
            0 => "오류 없음",
            1 => "오류를 찾아 고쳤습니다",
            2 => fix ? "정리 작업을 수행했습니다" : "정리가 필요한 항목이 있습니다(오류 복구 실행 권장)",
            3 => fix ? "오류를 다 고치지 못했습니다" : "오류가 있습니다(오류 복구 실행 권장)",
            _ => $"chkdsk 종료 코드 {code}"
        };
    }
}

public static partial class DiskpartScript
{
    [GeneratedRegex("^[A-Za-z]:?$")]
    private static partial Regex LetterPattern();

    [GeneratedRegex("^[0-9A-Fa-f]{2}$")]
    private static partial Regex MbrTypePattern();

    /// <summary>디스크를 비우고 단일 파티션을 다시 만드는 diskpart 스크립트.</summary>
    /// <param name="fs">null이면 파티션만 만들고 포맷은 하지 않는다.</param>
    public static string BuildRecreate(int diskNumber, string? fs, string label, string letter, string? mbrType = null)
    {
        if (diskNumber <= 0)
            throw new ArgumentOutOfRangeException(nameof(diskNumber), "0번 이하 디스크는 대상이 될 수 없습니다.");
        if (!LetterPattern().IsMatch(letter)) throw new ArgumentException("드라이브 문자가 올바르지 않습니다.");
        if (fs is not null && !FormatService.FileSystems.Contains(fs, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("지원하지 않는 파일시스템: " + fs);

        var sb = new StringBuilder();
        sb.Append($"select disk {diskNumber}\r\n");
        sb.Append("clean\r\n");
        sb.Append("convert mbr noerr\r\n");
        sb.Append("create partition primary\r\n");
        if (mbrType is not null)
        {
            if (!MbrTypePattern().IsMatch(mbrType)) throw new ArgumentException("파티션 종류가 올바르지 않습니다.");
            sb.Append($"set id={mbrType.ToLowerInvariant()} override noerr\r\n");
        }
        if (fs is not null)
        {
            string l = FormatService.SanitizeLabel(label, fs);
            sb.Append($"format fs={fs.ToLowerInvariant()} label=\"{l}\" quick\r\n");
        }
        sb.Append($"assign letter={char.ToUpperInvariant(letter[0])} noerr\r\n");
        sb.Append("exit\r\n");
        return sb.ToString();
    }
}

public static class PartitionService
{
    /// <summary>파티션 테이블이 꼬였거나 용량이 줄어 보이는 카드를 초기 상태로 되돌린다. 모든 데이터가 지워진다.</summary>
    public static async Task RecreateAsync(CardDrive d, string fs, string label, IProgress<string>? log,
        CancellationToken ct)
    {
        SafetyGuard.EnsureWritable(d);
        if (!FormatService.FileSystems.Contains(fs, StringComparer.OrdinalIgnoreCase))
            throw new ArgumentException("지원하지 않는 파일시스템: " + fs);

        // diskpart는 파티션만 만들고, 포맷은 따로 한다: 볼륨 이름을 스크립트에 넣지 않아도 되고(한글 이름 보존),
        // 카드 전체 크기를 보고 FAT32 포맷 방식을 고를 수 있다(용량이 줄어 보이던 카드도 올바르게 처리).
        bool fat32 = fs.Equals("FAT32", StringComparison.OrdinalIgnoreCase);
        string script = DiskpartScript.BuildRecreate(d.DiskNumber, null, "", d.Letter, fat32 ? "0c" : null);
        string file = Path.Combine(Path.GetTempPath(), $"sdcheck_diskpart_{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(file, script, Encoding.ASCII, ct);
        try
        {
            int code = await ProcessRunner.RunAsync(ProcessRunner.System32("diskpart.exe"), $"/s \"{file}\"", null,
                log, ct);
            if (code != 0) throw new IOException($"diskpart 실패(종료 코드 {code}). 위 기록을 확인하세요.");
        }
        finally
        {
            DirectFile.TryDelete(file);
        }

        // 새 볼륨이 같은 드라이브 문자로, 같은 물리 디스크 위에 올라올 때까지 기다린다
        long volumeBytes = 0;
        for (int i = 0; i < 30; i++)
        {
            await Task.Delay(500, ct);
            if (DriveEnumerator.GetDiskNumber(d.Letter) != d.DiskNumber) continue;
            volumeBytes = DriveEnumerator.GetDiskBytes(d.Letter);
            if (volumeBytes > 0) break;
        }
        if (volumeBytes <= 0)
            throw new IOException(
                $"파티션은 다시 만들었지만 새 볼륨({d.Letter})을 찾지 못했습니다. 카드를 뽑았다 꽂은 뒤 [포맷]을 실행하세요.");

        await FormatService.FormatVolumeAsync(d.Letter, volumeBytes, fs, label, quick: true, log, ct);
    }
}
