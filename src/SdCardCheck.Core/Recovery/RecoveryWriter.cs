using SdCardCheck.Core.IO;
using SdCardCheck.Core.Recovery.Carving;

namespace SdCardCheck.Core.Recovery;

/// <summary>삭제된 파일(또는 폴더) 항목. 삭제 후에는 조각 정보가 사라지므로 데이터가 연속으로 놓여 있다고 가정한다.</summary>
/// <param name="StartOffset">장치 안에서 데이터가 시작하는 위치(바이트).</param>
/// <param name="LikelyRecoverable">시작 위치가 유효하고 그 자리가 아직 다른 파일에 쓰이지 않았는지.</param>
/// <param name="IsFolder">지워진 폴더. 저장하면 같은 결과 목록에서 그 안에 있던 파일·폴더를 모두 함께 저장한다.</param>
public record DeletedFile(string Name, string Path, long Size, long StartOffset, DateTime? Modified,
    bool LikelyRecoverable, bool IsFolder = false)
{
    /// <summary>원본 안에서의 전체 경로("/"로 구분).</summary>
    public string FullPath => Path.Length == 0 ? Name : Path + "/" + Name;
}

/// <summary>여러 항목을 저장한 결과.</summary>
public record SaveSummary(int Files, int Folders, int Failed);

/// <summary>찾은 파일을 다른 드라이브의 폴더에 저장한다. 원본 장치에는 쓰지 않는다.</summary>
public static class RecoveryWriter
{
    private const int Block = 1 << 20;

    public static string Save(IBlockDevice dev, DeletedFile f, string outDir)
    {
        if (f.IsFolder) throw new ArgumentException("폴더는 SaveSelection으로 저장합니다.", nameof(f));
        return Copy(dev, f.StartOffset, f.Size, DirFor(outDir, f.Path), SafeName(f.Name));
    }

    /// <summary>
    /// 고른 항목을 펼친다: 폴더를 고르면 결과 목록에서 그 폴더 안(하위 폴더 포함)에 있던 항목을 모두 넣는다.
    /// 같은 항목은 한 번만 들어간다. 폴더가 파일보다 먼저 온다.
    /// </summary>
    public static IReadOnlyList<DeletedFile> Expand(IEnumerable<DeletedFile> picked, IReadOnlyList<DeletedFile> all)
    {
        var seen = new HashSet<DeletedFile>(ReferenceEqualityComparer.Instance);
        var list = new List<DeletedFile>();
        void Add(DeletedFile f) { if (seen.Add(f)) list.Add(f); }
        var roots = new List<string>();
        foreach (var p in picked)
        {
            Add(p);
            if (p.IsFolder) roots.Add(p.FullPath + "/");
        }
        if (roots.Count > 0)
            foreach (var f in all)
                if (roots.Any(r => (f.FullPath + "/").StartsWith(r, StringComparison.Ordinal))) Add(f);
        return list.OrderByDescending(f => f.IsFolder).ToList();
    }

    /// <summary>폴더마다 그 안(하위 폴더 포함)에 있던 지워진 파일 수. 키는 폴더의 FullPath.</summary>
    public static Dictionary<string, int> CountFiles(IEnumerable<DeletedFile> all)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var f in all.Where(f => !f.IsFolder))
            for (string p = f.Path; p.Length > 0; p = p.Contains('/') ? p[..p.LastIndexOf('/')] : "")
                counts[p] = counts.GetValueOrDefault(p) + 1;
        return counts;
    }

    /// <summary>
    /// 고른 항목을 원래 폴더 구조대로 outDir 아래에 저장한다(폴더는 안의 것까지). 원본에는 쓰지 않는다.
    /// 한 파일이 실패해도 나머지는 계속 저장한다. 장치가 빠지면 멈춘다.
    /// </summary>
    public static SaveSummary SaveSelection(IBlockDevice dev, IEnumerable<DeletedFile> picked, IReadOnlyList<DeletedFile> all,
        string outDir, Action<int, int>? progress = null, CancellationToken ct = default)
    {
        var items = Expand(picked, all);
        int files = 0, folders = 0, failed = 0;
        for (int i = 0; i < items.Count; i++)
        {
            ct.ThrowIfCancellationRequested();
            var f = items[i];
            try
            {
                if (f.IsFolder) { Directory.CreateDirectory(DirFor(outDir, f.FullPath)); folders++; }
                else { Save(dev, f, outDir); files++; }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && !IoErrors.IsDeviceGone(ex))
            {
                failed++;
            }
            progress?.Invoke(i + 1, items.Count);
        }
        return new SaveSummary(files, folders, failed);
    }

    private static string DirFor(string outDir, string path)
    {
        string dir = outDir;
        foreach (var seg in path.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries))
            dir = System.IO.Path.Combine(dir, SafeName(seg));
        return dir;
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
