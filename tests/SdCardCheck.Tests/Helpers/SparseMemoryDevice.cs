using SdCardCheck.Core.IO;

namespace SdCardCheck.Tests.Helpers;

/// <summary>쓴 부분만 메모리에 두는 가상 장치. 수십 GB 크기도 가볍게 흉내 낸다.</summary>
public sealed class SparseMemoryDevice(long length) : IBlockDevice
{
    private const int Page = 4096;
    private readonly Dictionary<long, byte[]> _pages = [];

    public long Length => length;
    public int SectorSize => 512;
    public long BytesWritten { get; private set; }
    public bool ReadOnly { get; set; }

    public int Read(long offset, Span<byte> buffer)
    {
        if (offset < 0 || offset >= length) return 0;
        int total = (int)Math.Min(buffer.Length, length - offset);
        for (int done = 0; done < total;)
        {
            long pos = offset + done;
            int inPage = (int)(pos % Page);
            int n = Math.Min(Page - inPage, total - done);
            if (_pages.TryGetValue(pos / Page, out var page)) page.AsSpan(inPage, n).CopyTo(buffer[done..]);
            else buffer.Slice(done, n).Clear();
            done += n;
        }
        return total;
    }

    public void Write(long offset, ReadOnlySpan<byte> buffer)
    {
        if (ReadOnly) throw new InvalidOperationException("읽기 전용 장치에 쓰려고 했습니다.");
        if (offset < 0 || offset + buffer.Length > length) throw new IOException("범위를 벗어난 쓰기");
        for (int done = 0; done < buffer.Length;)
        {
            long pos = offset + done;
            int inPage = (int)(pos % Page);
            int n = Math.Min(Page - inPage, buffer.Length - done);
            var src = buffer.Slice(done, n);
            if (!_pages.TryGetValue(pos / Page, out var page))
            {
                if (src.IndexOfAnyExcept((byte)0) < 0) { done += n; continue; } // 0은 저장하지 않는다
                _pages[pos / Page] = page = new byte[Page];
            }
            src.CopyTo(page.AsSpan(inPage));
            done += n;
        }
        BytesWritten += buffer.Length;
    }

    public byte[] Snapshot(long offset, int count)
    {
        var b = new byte[count];
        Read(offset, b);
        return b;
    }

    public void Dispose() { }
}
