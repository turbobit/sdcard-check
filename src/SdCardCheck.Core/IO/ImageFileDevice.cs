using Microsoft.Win32.SafeHandles;

namespace SdCardCheck.Core.IO;

/// <summary>카드 이미지 파일(.img)을 장치처럼 다룬다.</summary>
public sealed class ImageFileDevice : IBlockDevice
{
    private readonly SafeFileHandle _handle;

    public ImageFileDevice(string path, bool writable = false)
    {
        _handle = File.OpenHandle(path, FileMode.Open, writable ? FileAccess.ReadWrite : FileAccess.Read,
            FileShare.Read, FileOptions.RandomAccess);
        Length = RandomAccess.GetLength(_handle);
    }

    public long Length { get; }
    public int SectorSize => 512;

    public int Read(long offset, Span<byte> buffer)
    {
        if (offset >= Length || offset < 0) return 0;
        return RandomAccess.Read(_handle, buffer, offset);
    }

    public void Write(long offset, ReadOnlySpan<byte> buffer)
    {
        if (offset < 0 || offset + buffer.Length > Length)
            throw new IOException("이미지 범위를 벗어난 쓰기입니다.");
        RandomAccess.Write(_handle, buffer, offset);
    }

    public void Dispose() => _handle.Dispose();
}
