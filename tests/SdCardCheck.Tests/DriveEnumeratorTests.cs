using SdCardCheck.Core.Drives;
using Xunit.Abstractions;

namespace SdCardCheck.Tests;

public class DriveEnumeratorTests(ITestOutputHelper output)
{
    [Fact]
    public void 열거는_예외없이_끝나고_이동식만_돌려준다()
    {
        var drives = DriveEnumerator.GetCardDrives();
        foreach (var d in drives)
            output.WriteLine($"{d.DisplayName} | {d.Model} | {d.BusType} | disk {d.DiskNumber} | {d.CardId}");
        Assert.All(drives, d => Assert.True(d.IsRemovable));
        var sys = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
        Assert.DoesNotContain(drives, d => d.Letter == sys);
    }

    [Fact]
    public void 시스템_드라이브의_디스크번호를_얻는다()
    {
        var sys = Path.GetPathRoot(Environment.SystemDirectory)!.TrimEnd('\\');
        Assert.True(DriveEnumerator.GetDiskNumber(sys) >= 0);
    }

    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(1536, "1.5 KB")]
    [InlineData(8063549440, "7.5 GB")]
    public void 용량_표기(long bytes, string expected) => Assert.Equal(expected, Format.Bytes(bytes));
}
