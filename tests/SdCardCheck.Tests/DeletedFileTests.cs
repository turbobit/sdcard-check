using SdCardCheck.Core.Recovery;
using SdCardCheck.Core.Recovery.Carving;
using SdCardCheck.Tests.Helpers;

namespace SdCardCheck.Tests;

public class FatDeletedScannerTests : IDisposable
{
    private const long Part = 1 << 20, Size = 512L << 20;
    private readonly SparseMemoryDevice _dev = new(Part + Size);
    private readonly FatImageBuilder _fat;
    private readonly string _out = Directory.CreateTempSubdirectory("sdcheck_rec_").FullName;

    public FatDeletedScannerTests() => _fat = new FatImageBuilder(_dev, Part, Size);
    public void Dispose() { _dev.Dispose(); Directory.Delete(_out, true); }

    private static byte[] Data(int n, int seed) { var b = new byte[n]; new Random(seed).NextBytes(b); return b; }
    private IReadOnlyList<DeletedFile> Scan() { _dev.ReadOnly = true; return FatDeletedScanner.Scan(_dev, Part, CancellationToken.None); }

    [Fact]
    public void 지워진_파일을_긴_이름과_함께_찾아_내용까지_복구한다()
    {
        var photo = Data(10_000, 1);
        _fat.AddFile(FatImageBuilder.Root, "살아있는 파일.txt", Data(100, 2));
        _fat.AddFile(FatImageBuilder.Root, "가족 여행 사진 2026 겨울.jpg", photo, deleted: true);

        var found = Scan();

        var f = Assert.Single(found);
        Assert.Equal("가족 여행 사진 2026 겨울.jpg", f.Name);
        Assert.Equal("", f.Path);
        Assert.Equal(10_000, f.Size);
        Assert.True(f.LikelyRecoverable);
        Assert.Equal(new DateTime(2026, 12, 1, 10, 30, 0), f.Modified);
        string saved = RecoveryWriter.Save(_dev, f, _out);
        Assert.Equal(photo, File.ReadAllBytes(saved));
        Assert.Equal(Path.Combine(_out, "가족 여행 사진 2026 겨울.jpg"), saved);
    }

    [Fact]
    public void 긴_이름이_없으면_첫_글자를_밑줄로_바꾼_짧은_이름을_쓴다()
    {
        _fat.AddFile(FatImageBuilder.Root, "a.dat", Data(600, 3), deleted: true, longName: false);
        var f = Assert.Single(Scan());
        Assert.Equal("_0000001.DAT", f.Name);
    }

    [Fact]
    public void 자리를_다른_파일이_차지했으면_복구_가능성_낮음으로_표시한다()
    {
        _fat.AddFile(FatImageBuilder.Root, "old.bin", Data(5000, 4), deleted: true, overwritten: true);
        Assert.False(Assert.Single(Scan()).LikelyRecoverable);
    }

    [Fact]
    public void 하위_폴더와_지워진_폴더_안의_파일도_찾는다()
    {
        uint dcim = _fat.AddDirectory(FatImageBuilder.Root, "DCIM");
        _fat.AddFile(dcim, "IMG_0001.JPG", Data(3000, 5), deleted: true);
        uint gone = _fat.AddDirectory(FatImageBuilder.Root, "지운폴더", deleted: true);
        _fat.AddFile(gone, "inside.txt", Data(700, 6), deleted: true);

        var found = Scan();

        Assert.Equal(2, found.Count);
        Assert.Contains(found, f => f is { Name: "IMG_0001.JPG", Path: "DCIM" });
        Assert.Contains(found, f => f is { Name: "inside.txt", Path: "지운폴더" });
    }

    [Fact]
    public void 폴더_체인이_자기_자신을_가리켜도_끝난다()
    {
        _fat.AddFile(FatImageBuilder.Root, "x.bin", Data(600, 7), deleted: true);
        _fat.SetFat(FatImageBuilder.Root, FatImageBuilder.Root);
        Assert.Single(Scan());
    }

    [Fact]
    public void 시작_위치가_범위를_벗어난_항목은_복구_불가로_표시하고_저장은_거부한다()
    {
        uint first = _fat.AddFile(FatImageBuilder.Root, "bad.bin", Data(600, 8), deleted: true);
        // 디렉터리 항목의 시작 클러스터를 터무니없는 값으로 바꾼다
        var dir = _dev.Snapshot(_fat.ClusterOffset(FatImageBuilder.Root), 64);
        dir[32 + 20] = 0xFF; dir[32 + 21] = 0x0F;
        _dev.Write(_fat.ClusterOffset(FatImageBuilder.Root), dir);
        Assert.True(first > 2);

        var f = Assert.Single(Scan());
        Assert.False(f.LikelyRecoverable);
        Assert.Throws<IOException>(() => RecoveryWriter.Save(_dev, f, _out));
    }

    [Fact]
    public void FAT32가_아니거나_빈_장치면_빈_결과()
    {
        using var empty = new SparseMemoryDevice(0);
        Assert.Empty(FatDeletedScanner.Scan(empty, 0, CancellationToken.None));
        Assert.Empty(FatDeletedScanner.Scan(_dev, 0, CancellationToken.None));   // 파티션 시작이 아닌 곳
    }
}

public class ExFatDeletedScannerTests : IDisposable
{
    private const long Size = 64L << 20;
    private readonly SparseMemoryDevice _dev = new(Size);
    private readonly ExFatImageBuilder _ex;
    private readonly string _out = Directory.CreateTempSubdirectory("sdcheck_rec_").FullName;

    public ExFatDeletedScannerTests() => _ex = new ExFatImageBuilder(_dev, 0, Size);
    public void Dispose() { _dev.Dispose(); Directory.Delete(_out, true); }

    [Fact]
    public void 지워진_파일만_찾아_이름_크기_내용을_복구한다()
    {
        var video = new byte[9000];
        new Random(1).NextBytes(video);
        _ex.AddFile("keep.txt", new byte[100]);
        _ex.AddFile("아주 긴 이름을 가진 동영상 파일 2026-12-01.mp4", video, deleted: true);
        _dev.ReadOnly = true;

        var f = Assert.Single(ExFatDeletedScanner.Scan(_dev, 0, CancellationToken.None));

        Assert.Equal("아주 긴 이름을 가진 동영상 파일 2026-12-01.mp4", f.Name);
        Assert.Equal(9000, f.Size);
        Assert.True(f.LikelyRecoverable);
        Assert.Equal(new DateTime(2026, 12, 1, 10, 30, 0), f.Modified);
        Assert.Equal(video, File.ReadAllBytes(RecoveryWriter.Save(_dev, f, _out)));
    }

    [Fact]
    public void exFAT가_아니면_빈_결과()
    {
        using var junk = new SparseMemoryDevice(1 << 20);
        Assert.Empty(ExFatDeletedScanner.Scan(junk, 0, CancellationToken.None));
    }

    [Fact]
    public void 디렉터리_항목이_잘려_있어도_예외없이_끝난다()
    {
        _ex.AddFile("a.bin", new byte[5000], deleted: true);
        var root = _dev.Snapshot(_ex.ClusterOffset(ExFatImageBuilder.RootCluster), 64);
        root[1] = 200;   // 보조 항목 개수를 터무니없이 크게
        _dev.Write(_ex.ClusterOffset(ExFatImageBuilder.RootCluster), root);
        Assert.Empty(ExFatDeletedScanner.Scan(_dev, 0, CancellationToken.None));
    }
}

public class RecoveryWriterTests : IDisposable
{
    private readonly string _out = Directory.CreateTempSubdirectory("sdcheck_rec_").FullName;
    public void Dispose() => Directory.Delete(_out, true);

    [Theory]
    [InlineData("사진.jpg", "사진.jpg")]
    [InlineData("a/b\\c:d*e?.txt", "a_b_c_d_e_.txt")]
    [InlineData("..", "_")]
    [InlineData("name. ", "name")]
    [InlineData("", "_")]
    public void 파일_이름을_안전하게_바꾼다(string input, string expected) =>
        Assert.Equal(expected, RecoveryWriter.SafeName(input));

    [Fact]
    public void 상위_폴더로_빠져나가는_경로는_저장_폴더_안에_가둔다()
    {
        using var dev = new SparseMemoryDevice(1 << 20);
        var f = new DeletedFile("x.txt", "../../밖", 100, 4096, null, true);
        string saved = RecoveryWriter.Save(dev, f, _out);
        Assert.StartsWith(_out + Path.DirectorySeparatorChar, saved);
        Assert.Equal(Path.Combine(_out, "_", "_", "밖", "x.txt"), saved);
    }

    [Fact]
    public void 같은_이름이_있으면_번호를_붙이고_덮어쓰지_않는다()
    {
        using var dev = new SparseMemoryDevice(1 << 20);
        var f = new DeletedFile("x.txt", "", 100, 4096, null, true);
        string first = RecoveryWriter.Save(dev, f, _out);
        string second = RecoveryWriter.Save(dev, f, _out);
        Assert.Equal(Path.Combine(_out, "x.txt"), first);
        Assert.Equal(Path.Combine(_out, "x (2).txt"), second);
    }

    [Fact]
    public void 장치_끝을_넘는_크기는_장치_끝에서_자른다()
    {
        using var dev = new SparseMemoryDevice(8192);
        string saved = RecoveryWriter.Save(dev, new DeletedFile("big.bin", "", 1 << 30, 4096, null, true), _out);
        Assert.Equal(4096, new FileInfo(saved).Length);
    }

    [Fact]
    public void 시그니처로_찾은_파일은_형식별_폴더에_저장한다()
    {
        using var dev = new SparseMemoryDevice(1 << 20);
        string saved = RecoveryWriter.Save(dev, new CarvedFile(512 * 20, 300, "jpg"), _out);
        Assert.Equal(Path.Combine(_out, "jpg", "복구_0000000020.jpg"), saved);
        Assert.Equal(300, new FileInfo(saved).Length);
    }
}
