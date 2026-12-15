using SdCardCheck.Core.IO;
using SdCardCheck.Core.Recovery.Carving;

namespace SdCardCheck.Core.Recovery;

/// <summary>삭제된 파일 항목. 삭제 후에는 조각 정보가 사라지므로 데이터가 연속으로 놓여 있다고 가정한다.</summary>
/// <param name="StartOffset">장치 안에서 데이터가 시작하는 위치(바이트).</param>
/// <param name="LikelyRecoverable">시작 위치가 유효하고 그 자리가 아직 다른 파일에 쓰이지 않았는지.</param>
public record DeletedFile(string Name, string Path, long Size, long StartOffset, DateTime? Modified,
    bool LikelyRecoverable);

/// <summary>찾은 파일을 다른 드라이브의 폴더에 저장한다. 원본 장치에는 쓰지 않는다.</summary>
public static class RecoveryWriter
{
    private const int Block = 1 << 20;

    public static string Save(IBlockDevice dev, DeletedFile f, string outDir)
    {
        string dir = outDir;
        foreach (var seg in f.Path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
            dir = System.IO.Path.Combine(dir, SafeName(seg));
        return Copy(dev, f.StartOffset, f.Size, dir, SafeName(f.Name));
    }

    public static string Save(IBlockDevice dev, CarvedFile c, string outDir) =>
        Copy(dev, c.Offset, c.Length, System.IO.Path.Combine(outDir, c.Ext), $"복구_{c.Offset / 512:D10}.{c.Ext}");

    /// <summary>파일·폴더 이름으로 쓸 수 없는 글자를 바꾸고, 상위 폴더로 빠져나가는 이름을 막는다.</summary>
    internal static string SafeName(string name)
    {
        var invalid = System.IO.Path.GetInvalidFileNameChars();
        var chars = name.Select(c => invalid.Contains(c) || char.IsControl(c) ? '_' : c).ToArray();
        string s = new string(chars).Trim().TrimEnd('.');
        if (s.Length == 0 || s.All(c => c == '.')) s = "_";
        return s.Length > 150 ? s[..150] : s;
    }

    private static string Copy(IBlockDevice dev, long offset, long size, string dir, string name)
    {
        if (offset < 0 || offset >= dev.Length) throw new IOException("파일 위치가 장치 범위를 벗어났습니다.");
        size = Math.Min(size, dev.Length - offset);
        Directory.CreateDirectory(dir);
        string path = UniquePath(System.IO.Path.Combine(dir, name));

        var buf = new byte[Block];
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16);
        for (long done = 0; done < size;)
        {
            int want = (int)Math.Min(Block, size - done);
            var span = buf.AsSpan(0, want);
            try { dev.ReadFull(offset + done, span); }
            catch (IOException ex) when (!IoErrors.IsDeviceGone(ex)) { span.Clear(); } // 읽지 못한 부분은 0
            fs.Write(span);
            done += want;
        }
        return path;
    }

    private static string UniquePath(string path)
    {
        if (!File.Exists(path)) return path;
        string dir = System.IO.Path.GetDirectoryName(path)!;
        string stem = System.IO.Path.GetFileNameWithoutExtension(path), ext = System.IO.Path.GetExtension(path);
        for (int i = 2; ; i++)
        {
            string candidate = System.IO.Path.Combine(dir, $"{stem} ({i}){ext}");
            if (!File.Exists(candidate)) return candidate;
        }
    }
}
