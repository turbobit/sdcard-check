using SdCardCheck.Core.Drives;
using SdCardCheck.Core.Safety;

namespace SdCardCheck.Tests;

public class SafetyGuardTests
{
    private static CardDrive Drive(string letter = "X:", bool removable = true, int disk = 3) =>
        new(letter, "CARD", "exFAT", 8_000_000_000, 7_000_000_000, removable, "Test Reader", "USB", disk, 0x1234ABCD);

    [Fact]
    public void 이동식_드라이브는_통과()
    {
        var d = Drive();
        SafetyGuard.EnsureWritable(d, lookup: _ => d);
    }

    [Fact]
    public void 고정_디스크는_거부()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => SafetyGuard.EnsureWritable(Drive(removable: false)));
        Assert.Contains("이동식", ex.Message);
    }

    [Fact]
    public void 시스템_드라이브는_거부()
    {
        var sys = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
        Assert.Throws<InvalidOperationException>(() => SafetyGuard.EnsureWritable(Drive(letter: sys)));
    }

    [Fact]
    public void 디스크번호를_모르면_거부()
    {
        Assert.Throws<InvalidOperationException>(() => SafetyGuard.EnsureWritable(Drive(disk: -1)));
    }

    [Fact]
    public void 시스템_디스크와_같은_물리디스크는_거부()
    {
        Assert.Throws<InvalidOperationException>(() =>
            SafetyGuard.EnsureWritable(Drive(disk: 2), systemDiskNumber: 2));
    }

    [Fact]
    public void 출력폴더가_원본_드라이브면_거부()
    {
        Assert.Throws<InvalidOperationException>(() =>
            SafetyGuard.EnsureOutputNotOnSource(@"X:\recovered", Drive("X:")));
        Assert.Throws<InvalidOperationException>(() =>
            SafetyGuard.EnsureOutputNotOnSource(@"x:\", Drive("X:")));
    }

    [Fact]
    public void 출력폴더가_다른_드라이브면_통과()
    {
        SafetyGuard.EnsureOutputNotOnSource(@"C:\recovered", Drive("X:"), _ => 0);
    }

    [Fact]
    public void CardId는_시리얼_모델_용량으로_만든다()
    {
        Assert.Equal("1234ABCD-Test Reader-8000000000", Drive().CardId);
        Assert.Equal(@"X:\", Drive().Root);
    }
}
