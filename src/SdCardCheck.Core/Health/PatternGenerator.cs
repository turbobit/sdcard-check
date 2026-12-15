using System.Runtime.InteropServices;

namespace SdCardCheck.Core.Health;

/// <summary>
/// 위치마다 값이 다른 검증용 데이터. 가짜 용량 카드는 뒤쪽 주소가 앞쪽을 덮어쓰거나 사라지므로,
/// 오프셋을 값에 섞어 두면 다시 읽었을 때 어긋난 곳이 드러난다.
/// </summary>
public static class PatternGenerator
{
    private const int Sector = 512;

    /// <param name="absoluteOffset">검증 데이터 전체에서의 위치(8의 배수).</param>
    public static void Fill(Span<byte> buffer, ulong seed, long absoluteOffset)
    {
        var words = MemoryMarshal.Cast<byte, ulong>(buffer);
        ulong index = (ulong)absoluteOffset / 8;
        for (int i = 0; i < words.Length; i++)
            words[i] = Mix(seed + (index + (ulong)i) * 0x9E3779B97F4A7C15UL);
    }

    private static ulong Mix(ulong z)
    {
        z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
        z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
        return z ^ (z >> 31);
    }

    /// <summary>기대 패턴과 다른 섹터의 바이트 합계와, 첫 불일치 섹터의 버퍼 내 위치(-1 = 없음).</summary>
    public static (int mismatchBytes, int firstIndex) CountMismatch(ReadOnlySpan<byte> actual, ulong seed,
        long absoluteOffset)
    {
        byte[] rented = System.Buffers.ArrayPool<byte>.Shared.Rent(actual.Length);
        try
        {
            var expected = rented.AsSpan(0, actual.Length);
            Fill(expected, seed, absoluteOffset);
            if (actual.SequenceEqual(expected)) return (0, -1);

            int bad = 0, first = -1;
            for (int off = 0; off < actual.Length; off += Sector)
            {
                int len = Math.Min(Sector, actual.Length - off);
                if (!actual.Slice(off, len).SequenceEqual(expected.Slice(off, len)))
                {
                    bad += len;
                    if (first < 0) first = off;
                }
            }
            return (bad, first);
        }
        finally
        {
            System.Buffers.ArrayPool<byte>.Shared.Return(rented);
        }
    }
}
