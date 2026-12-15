using System.Globalization;
using System.Text;

namespace SdCardCheck.Core.Report;

public record ResultRow(
    DateTime Time, string Drive, string Model, long CapacityBytes,
    double SeqWriteMBps, double SeqWriteMinMBps, double SeqReadMBps,
    double RandWriteIops, double RandReadIops, string Classes, string Health);

public static class CsvExporter
{
    private const string Header =
        "측정시각,드라이브,모델,용량(바이트),순차쓰기(MB/s),순차쓰기최저(MB/s),순차읽기(MB/s),랜덤쓰기(IOPS),랜덤읽기(IOPS),등급,건강";

    public static string ToCsv(IEnumerable<ResultRow> rows)
    {
        var inv = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        sb.Append(Header).Append("\r\n");
        foreach (var r in rows)
        {
            sb.AppendJoin(',',
                r.Time.ToString("yyyy-MM-dd HH:mm:ss", inv), Esc(r.Drive), Esc(r.Model),
                r.CapacityBytes.ToString(inv),
                r.SeqWriteMBps.ToString("0.0", inv), r.SeqWriteMinMBps.ToString("0.0", inv),
                r.SeqReadMBps.ToString("0.0", inv),
                r.RandWriteIops.ToString("0", inv), r.RandReadIops.ToString("0", inv),
                Esc(r.Classes), Esc(r.Health)).Append("\r\n");
        }
        return sb.ToString();
    }

    public static void Save(string path, IEnumerable<ResultRow> rows) =>
        File.WriteAllText(path, ToCsv(rows), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

    private static string Esc(string s) =>
        s.IndexOfAny([',', '"', '\r', '\n']) < 0 ? s : "\"" + s.Replace("\"", "\"\"") + "\"";
}
