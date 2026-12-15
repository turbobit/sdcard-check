using System.Runtime.InteropServices;
using System.Text;
using SdCardCheck.Core.Native;
using static SdCardCheck.Core.Native.NativeMethods;

namespace SdCardCheck.Core.Drives;

public static unsafe class DriveEnumerator
{
    /// <summary>연결된 이동식 드라이브(카드 리더, USB 메모리). 파일시스템이 깨진(RAW) 카드도 포함.</summary>
    public static IReadOnlyList<CardDrive> GetCardDrives()
    {
        var list = new List<CardDrive>();
        foreach (var di in DriveInfo.GetDrives())
        {
            if (di.DriveType != DriveType.Removable) continue;
            try
            {
                var d = Describe(di);
                if (d != null) list.Add(d);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
        return list;
    }

    private static CardDrive? Describe(DriveInfo di)
    {
        string letter = di.Name.TrimEnd('\\');
        var (disk, model, bus, diskBytes) = QueryDevice(letter);
        if (diskBytes <= 0 && !di.IsReady) return null; // 리더에 카드 없음

        if (di.IsReady)
        {
            uint serial = 0;
            char* fs = stackalloc char[64];
            char* name = stackalloc char[261];
            GetVolumeInformationW(letter + "\\", name, 261, out serial, out _, out _, fs, 64);
            return new CardDrive(letter, di.VolumeLabel, di.DriveFormat, di.TotalSize, di.AvailableFreeSpace,
                true, model, bus, disk, serial);
        }
        return new CardDrive(letter, "", "RAW", diskBytes, 0, true, model, bus, disk, 0);
    }

    /// <summary>드라이브 문자에 지금 꽂혀 있는 이동식 카드. 없거나 이동식이 아니면 null.</summary>
    public static CardDrive? Find(string letter)
    {
        try
        {
            var di = new DriveInfo(letter.TrimEnd('\\'));
            return di.DriveType == DriveType.Removable ? Describe(di) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>드라이브가 올라가 있는 물리 장치의 전체 크기. 알 수 없으면 0.</summary>
    public static long GetDiskBytes(string letter)
    {
        try { return QueryDevice(letter).diskBytes; }
        catch { return 0; }
    }

    public static int GetDiskNumber(string letter)
    {
        try { return QueryDevice(letter).disk; }
        catch { return -1; }
    }

    private static (int disk, string model, string bus, long diskBytes) QueryDevice(string letter)
    {
        using var h = CreateFileW(@"\\.\" + letter, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero,
            OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return (-1, "", "", 0);

        int disk = -1;
        STORAGE_DEVICE_NUMBER sdn;
        if (DeviceIoControl(h, IOCTL_STORAGE_GET_DEVICE_NUMBER, null, 0, &sdn, (uint)sizeof(STORAGE_DEVICE_NUMBER),
                out _, IntPtr.Zero))
            disk = (int)sdn.DeviceNumber;

        string model = "", bus = "";
        var q = new STORAGE_PROPERTY_QUERY(); // StorageDeviceProperty, PropertyStandardQuery
        byte* buf = stackalloc byte[1024];
        if (DeviceIoControl(h, IOCTL_STORAGE_QUERY_PROPERTY, &q, (uint)sizeof(STORAGE_PROPERTY_QUERY), buf, 1024,
                out uint ret, IntPtr.Zero) && ret >= 32)
        {
            var span = new ReadOnlySpan<byte>(buf, (int)ret);
            int vendorOff = BitConverter.ToInt32(span[12..]);
            int productOff = BitConverter.ToInt32(span[16..]);
            int busType = BitConverter.ToInt32(span[28..]);
            model = (ReadAnsi(span, vendorOff) + " " + ReadAnsi(span, productOff)).Trim();
            bus = busType switch
            {
                7 => "USB", 12 => "SD", 13 => "MMC", 11 => "SATA", 17 => "NVMe", 1 => "SCSI", 3 => "ATA",
                _ => "기타"
            };
        }

        long size = 0;
        byte* geo = stackalloc byte[64];
        if (DeviceIoControl(h, IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 0, geo, 64, out ret, IntPtr.Zero) && ret >= 32)
            size = *(long*)(geo + 24);

        return (disk, model, bus, size);
    }

    private static string ReadAnsi(ReadOnlySpan<byte> buf, int off)
    {
        if (off <= 0 || off >= buf.Length) return "";
        var s = buf[off..];
        int end = s.IndexOf((byte)0);
        if (end < 0) end = s.Length;
        return Encoding.ASCII.GetString(s[..end]).Trim();
    }
}
