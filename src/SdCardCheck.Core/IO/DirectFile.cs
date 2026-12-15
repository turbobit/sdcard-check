using Microsoft.Win32.SafeHandles;

namespace SdCardCheck.Core.IO;

/// <summary>OS 캐시를 거치지 않는 파일 핸들. 오프셋·길이는 섹터(4096) 배수여야 한다.</summary>
public static class DirectFile
{
    private const FileOptions NoBuffering = (FileOptions)0x20000000;

    public static SafeFileHandle OpenWrite(string path, long preallocate = 0) =>
        File.OpenHandle(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None,
            NoBuffering | FileOptions.WriteThrough, preallocate);

    public static SafeFileHandle OpenRead(string path) =>
        File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, NoBuffering | FileOptions.SequentialScan);

    public static SafeFileHandle OpenReadWrite(string path) =>
        File.OpenHandle(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None,
            NoBuffering | FileOptions.WriteThrough);

    /// <summary>버퍼를 다 채울 때까지(또는 EOF까지) 읽는다.</summary>
    public static int ReadFull(SafeFileHandle h, Span<byte> buf, long offset)
    {
        int total = 0;
        while (total < buf.Length)
        {
            int n = RandomAccess.Read(h, buf[total..], offset + total);
            if (n == 0) break;
            total += n;
        }
        return total;
    }

    public static void TryDelete(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
