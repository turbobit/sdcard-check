namespace SdCardCheck.Core.IO;

/// <summary>섹터 단위 저장 장치(실제 카드 또는 이미지 파일).</summary>
public interface IBlockDevice : IDisposable
{
    long Length { get; }
    int SectorSize { get; }

    /// <summary>읽은 바이트 수를 돌려준다. 장치 끝을 넘으면 짧게 읽는다.</summary>
    int Read(long offset, Span<byte> buffer);

    void Write(long offset, ReadOnlySpan<byte> buffer);
}

public static class IoErrors
{
    /// <summary>카드가 뽑혔거나 리더가 응답하지 않는 오류인지(불량 섹터 오류와 구분).</summary>
    public static bool IsDeviceGone(Exception ex)
    {
        if (ex is not IOException) return false;
        int code = ex.HResult & 0xFFFF;
        // NOT_READY, BAD_UNIT, GEN_FAILURE, DEV_NOT_EXIST, MEDIA_CHANGED, NO_MEDIA, DEVICE_NOT_CONNECTED, INVALID_HANDLE
        return code is 21 or 20 or 31 or 55 or 1110 or 1112 or 1167 or 6 or 1006;
    }
}

public static class BlockDeviceExtensions
{
    /// <summary>요청한 만큼(또는 장치 끝까지) 읽는다. 모자란 부분은 0으로 채운다.</summary>
    public static int ReadFull(this IBlockDevice dev, long offset, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = dev.Read(offset + total, buffer[total..]);
            if (n <= 0) break;
            total += n;
        }
        buffer[total..].Clear();
        return total;
    }

    public static byte[] ReadBytes(this IBlockDevice dev, long offset, int count)
    {
        var buf = new byte[count];
        dev.ReadFull(offset, buf);
        return buf;
    }
}
