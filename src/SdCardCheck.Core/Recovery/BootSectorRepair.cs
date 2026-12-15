using SdCardCheck.Core.IO;

namespace SdCardCheck.Core.Recovery;

public enum BootState { 정상, 손상_백업있음, 손상_복구불가, 알수없음 }

public record BootInspection(BootState State, string FileSystem, string Detail);

/// <summary>
/// 파일시스템의 첫 섹터(부트섹터)가 깨지면 카드 전체가 "포맷해야 합니다"로 보인다.
/// FAT32와 exFAT는 부트섹터 사본을 따로 두므로, 사본이 살아 있으면 덮어써서 되살릴 수 있다.
/// </summary>
public static class BootSectorRepair
{
    private const int Sector = 512;
    private static readonly int[] ExFatSectorSizes = [512, 4096, 1024, 2048];

    public static BootInspection Inspect(IBlockDevice dev, long partOffset)
    {
        if (partOffset < 0 || partOffset + Sector > dev.Length)
            return new(BootState.알수없음, "", "읽을 수 있는 범위가 아닙니다.");

        byte[] main = dev.ReadBytes(partOffset, 12 * 4096);
        if (BootSectors.IsFat32(main)) return new(BootState.정상, "FAT32", "부트섹터가 정상입니다.");
        if (BootSectors.IsNtfs(main)) return new(BootState.정상, "NTFS", "부트섹터가 정상입니다.");
        foreach (int ss in ExFatSectorSizes)
            if (BootSectors.IsValidExFatRegion(main, ss))
                return new(BootState.정상, "exFAT", "부트 영역과 체크섬이 정상입니다.");

        var backup = FindBackup(dev, partOffset);
        if (backup is not null)
            return new(BootState.손상_백업있음, backup.Value.fs,
                $"부트섹터가 손상됐지만 {backup.Value.fs} 백업 부트섹터가 살아 있어 복구할 수 있습니다.");
        return new(BootState.손상_복구불가, "",
            "부트섹터를 인식할 수 없고 쓸 수 있는 백업도 없습니다. [파티션 찾기]나 [시그니처 검색]을 사용해 보세요.");
    }

    /// <summary>백업 부트섹터를 원래 자리에 덮어쓴다. 복구할 수 있는 상태가 아니면 아무것도 쓰지 않고 예외.</summary>
    public static string Repair(IBlockDevice dev, long partOffset)
    {
        var state = Inspect(dev, partOffset);
        if (state.State != BootState.손상_백업있음)
            throw new InvalidOperationException(state.State == BootState.정상
                ? "부트섹터가 정상이라 복구할 필요가 없습니다."
                : state.Detail);

        var (fs, data) = FindBackup(dev, partOffset)!.Value;
        dev.Write(partOffset, data);
        return $"{fs} 백업 부트섹터로 복구했습니다.";
    }

    private static (string fs, byte[] data)? FindBackup(IBlockDevice dev, long partOffset)
    {
        // FAT32: 섹터 6,7,8이 0,1,2의 사본
        if (partOffset + 9L * Sector <= dev.Length)
        {
            byte[] fat = dev.ReadBytes(partOffset + 6L * Sector, 3 * Sector);
            if (BootSectors.IsFat32(fat)) return ("FAT32", fat);
        }
        // exFAT: 섹터 12~23이 0~11의 사본(체크섬으로 검증)
        foreach (int ss in ExFatSectorSizes)
        {
            if (partOffset + 24L * ss > dev.Length) continue;
            byte[] ex = dev.ReadBytes(partOffset + 12L * ss, 12 * ss);
            if (BootSectors.IsValidExFatRegion(ex, ss)) return ("exFAT", ex);
        }
        return null;
    }
}
