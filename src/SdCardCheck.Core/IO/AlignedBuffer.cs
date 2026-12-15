using System.Runtime.InteropServices;

namespace SdCardCheck.Core.IO;

/// <summary>버퍼링 없는 I/O(FILE_FLAG_NO_BUFFERING)에 필요한 섹터 정렬 버퍼.</summary>
public sealed unsafe class AlignedBuffer : IDisposable
{
    private void* _ptr;
    public int Length { get; }

    public AlignedBuffer(int length, int alignment = 4096)
    {
        Length = length;
        _ptr = NativeMemory.AlignedAlloc((nuint)length, (nuint)alignment);
        new Span<byte>(_ptr, length).Clear();
    }

    public Span<byte> Span => _ptr == null
        ? throw new ObjectDisposedException(nameof(AlignedBuffer))
        : new Span<byte>(_ptr, Length);

    public void Dispose()
    {
        if (_ptr != null) { NativeMemory.AlignedFree(_ptr); _ptr = null; }
        GC.SuppressFinalize(this);
    }

    ~AlignedBuffer() { if (_ptr != null) NativeMemory.AlignedFree(_ptr); }
}
