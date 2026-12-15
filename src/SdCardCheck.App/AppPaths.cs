namespace SdCardCheck.App;

public static class AppPaths
{
    /// <summary>실행 파일 옆에 이 파일이 있으면 포터블 모드: 데이터를 실행 파일 옆 data 폴더에 둔다.</summary>
    public const string PortableMarker = "portable.txt";

    public static bool IsPortable => File.Exists(Path.Combine(AppContext.BaseDirectory, PortableMarker));

    public static string DataDir => IsPortable
        ? Path.Combine(AppContext.BaseDirectory, "data")
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SdCardCheck");

    public static string HistoryFile => Path.Combine(DataDir, "history.json");
}
