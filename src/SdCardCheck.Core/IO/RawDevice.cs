using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using SdCardCheck.Core.Native;
using static SdCardCheck.Core.Native.NativeMethods;

namespace SdCardCheck.Core.IO;

/// <summary>
/// 볼륨(\\.\E:) 또는 물리 디스크(\\.\PhysicalDriveN)에 직접 접근한다. 관리자 권한이 필요하다.
/// 쓰기용으로 열 때는 해당 볼륨을 잠그고 마운트 해제한다.
/// </summary>
public sealed unsafe class RawDevice : IBlockDevice
{
    private readonly SafeFileHandle _handle;
    private readonly List<SafeFileHandle> _locks = [];
    private readonly AlignedBuffer _bounce = new(1 << 20);

    public long Length { get; }
    public int SectorSize { get; }

    private RawDevice(SafeFileHandle handle)
    {
        _handle = handle;
        long len = 0;
        if (!DeviceIoControl(handle, IOCTL_DISK_GET_LENGTH_INFO, null, 0, &len, 8, out _, IntPtr.Zero))
        {
            byte* geo = stackalloc byte[64];
            if (DeviceIoControl(handle, IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 0, geo, 64, out _, IntPtr.Zero))
                len = *(long*)(geo + 24);
        }
        Length = len;
        byte* g = stackalloc byte[64];
        SectorSize = DeviceIoControl(handle, IOCTL_DISK_GET_DRIVE_GEOMETRY_EX, null, 0, g, 64, out _, IntPtr.Zero)
            ? Math.Max(512, *(int*)(g + 20))
            : 512;
    }

    /// <summary>볼륨으로 열었을 때, 이 볼륨이 물리 디스크에서 시작하는 위치(바이트). 모르면 0.</summary>
    public long PartitionOffset { get; private set; }

    public static RawDevice OpenVolume(string letter, bool write)
    {
        var h = Open(@"\\.\" + letter.TrimEnd('\\'), write);
        var dev = new RawDevice(h);
        byte* ext = stackalloc byte[64];
        const uint IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS = 0x00560000;
        if (DeviceIoControl(h, IOCTL_VOLUME_GET_VOLUME_DISK_EXTENTS, null, 0, ext, 64, out uint ret, IntPtr.Zero)
            && ret >= 32 && *(int*)ext >= 1)
            dev.PartitionOffset = *(long*)(ext + 16);
        if (write) LockAndDismount(h, letter);
        return dev;
    }

    /// <param name="lockLetters">쓰기 전에 잠글 볼륨들(이 디스크에 속한 드라이브 문자).</param>
    public static RawDevice OpenDisk(int diskNumber, bool write, IEnumerable<string>? lockLetters = null)
    {
        if (diskNumber < 0) throw new ArgumentOutOfRangeException(nameof(diskNumber));
        var locks = new List<SafeFileHandle>();
        try
        {
            if (write)
            {
                foreach (var letter in lockLetters ?? [])
                {
                    var vh = Open(@"\\.\" + letter.TrimEnd('\\'), true);
                    locks.Add(vh);
                    LockAndDismount(vh, letter);
                }
            }
            var dev = new RawDevice(Open($@"\\.\PhysicalDrive{diskNumber}", write));
            dev._locks.AddRange(locks);
            return dev;
        }
        catch
        {
            foreach (var l in locks) l.Dispose();
            throw;
        }
    }

    private static SafeFileHandle Open(string path, bool write)
    {
        var h = CreateFileW(path, GENERIC_READ | (write ? GENERIC_WRITE : 0), FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) throw ToIo(Marshal.GetLastWin32Error(), path);
        return h;
    }

    private static void LockAndDismount(SafeFileHandle h, string letter)
    {
        bool locked = false;
        for (int i = 0; i < 10 && !locked; i++)
        {
            locked = Ioctl(h, FSCTL_LOCK_VOLUME);
            if (!locked) Thread.Sleep(300);
        }
        if (!locked)
            throw new IOException($"{letter} 을(를) 잠글 수 없습니다. 이 드라이브를 사용 중인 프로그램(탐색기 창 포함)을 닫고 다시 시도하세요.");
        Ioctl(h, FSCTL_DISMOUNT_VOLUME);
    }

    /// <summary>파티션 테이블을 바꾼 뒤 Windows가 다시 읽게 한다.</summary>
    public void UpdateProperties() => Ioctl(_handle, IOCTL_DISK_UPDATE_PROPERTIES);

    public int Read(long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset >= Length || buffer.Length == 0) return 0;
        int want = (int)Math.Min(buffer.Length, Length - offset);

        if (offset % SectorSize == 0 && want % SectorSize == 0)
        {
            fixed (byte* p = buffer) return ReadAt(p, want, offset);
        }
        // 섹터 경계에 맞지 않는 요청: 정렬된 범위를 읽어 필요한 부분만 복사
        long start = offset - offset % SectorSize;
        int span = (int)Math.Min(_bounce.Length, RoundUp(offset + want, SectorSize) - start);
        int got;
        fixed (byte* p = _bounce.Span) got = ReadAt(p, span, start);
        int skip = (int)(offset - start);
        int n = Math.Max(0, Math.Min(want, got - skip));
        _bounce.Span.Slice(skip, n).CopyTo(buffer);
        return n;
    }

    public void Write(long offset, ReadOnlySpan<byte> buffer)
    {
        if (offset % SectorSize != 0 || buffer.Length % SectorSize != 0)
            throw new ArgumentException("장치 쓰기는 섹터 단위여야 합니다.");
        if (offset < 0 || offset + buffer.Length > Length)
            throw new IOException("장치 범위를 벗어난 쓰기입니다.");
        fixed (byte* p = buffer)
        {
            int done = 0;
            while (done < buffer.Length)
            {
                var ov = new NativeOverlapped
                {
                    OffsetLow = (int)((offset + done) & 0xFFFFFFFF), OffsetHigh = (int)((offset + done) >> 32)
                };
                if (!WriteFile(_handle, p + done, (uint)(buffer.Length - done), out uint n, &ov))
                    throw ToIo(Marshal.GetLastWin32Error(), "쓰기");
                if (n == 0) throw new IOException("장치에 더 쓸 수 없습니다.");
                done += (int)n;
            }
        }
    }

    private int ReadAt(byte* p, int count, long offset)
    {
        var ov = new NativeOverlapped { OffsetLow = (int)(offset & 0xFFFFFFFF), OffsetHigh = (int)(offset >> 32) };
        if (!ReadFile(_handle, p, (uint)count, out uint n, &ov))
        {
            int err = Marshal.GetLastWin32Error();
            if (err == 38) return 0; // EOF
            throw ToIo(err, "읽기");
        }
        return (int)n;
    }

    private static long RoundUp(long v, int m) => (v + m - 1) / m * m;

    private static IOException ToIo(int win32, string what)
    {
        string msg = new Win32Exception(win32).Message;
        int hr = unchecked((int)0x80070000) | win32;
        if (win32 == 5) throw new UnauthorizedAccessException($"{what}: {msg}");
        return new IOException($"{what}: {msg}", hr);
    }

    public void Dispose()
    {
        _handle.Dispose();
        foreach (var l in _locks)
        {
            if (!l.IsInvalid && !l.IsClosed) Ioctl(l, FSCTL_UNLOCK_VOLUME);
            l.Dispose();
        }
        _bounce.Dispose();
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool ReadFile(SafeFileHandle h, byte* buf, uint count, out uint read, NativeOverlapped* ov);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WriteFile(SafeFileHandle h, byte* buf, uint count, out uint written, NativeOverlapped* ov);
}
