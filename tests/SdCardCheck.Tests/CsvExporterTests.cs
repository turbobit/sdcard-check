using SdCardCheck.Core.Report;

namespace SdCardCheck.Tests;

public class CsvExporterTests
{
    private static readonly DateTime When = new(2026, 12, 15, 9, 30, 0);

    [Fact]
    public void 머리글과_행을_만든다()
    {
        var csv = CsvExporter.ToCsv([new ResultRow(When, "E:", "CCR-60", 8063549440, 3.25, 2.4, 9.2, 6, 845, "C2", "양호")]);
        var lines = csv.Split("\r\n", StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("측정시각,드라이브,모델,용량(바이트),순차쓰기(MB/s),순차쓰기최저(MB/s),순차읽기(MB/s),랜덤쓰기(IOPS),랜덤읽기(IOPS),등급,건강", lines[0]);
        Assert.Equal("2026-12-15 09:30:00,E:,CCR-60,8063549440,3.3,2.4,9.2,6,845,C2,양호", lines[1]);
    }

    [Fact]
    public void 쉼표와_따옴표는_이스케이프한다()
    {
        var csv = CsvExporter.ToCsv([new ResultRow(When, "E:", "Reader, \"Pro\"", 1, 0, 0, 0, 0, 0, "C10 · U1", "")]);
        Assert.Contains(",\"Reader, \"\"Pro\"\"\",", csv);
    }

    [Fact]
    public void 저장하면_엑셀용_BOM이_붙는다()
    {
        var path = Path.GetTempFileName();
        try
        {
            CsvExporter.Save(path, []);
            Assert.Equal(new byte[] { 0xEF, 0xBB, 0xBF }, File.ReadAllBytes(path)[..3]);
        }
        finally { File.Delete(path); }
    }
}
