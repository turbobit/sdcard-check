using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace SdCardCheck.Core.Manage;

/// <summary>Windows 명령줄 도구(format, chkdsk, diskpart)를 실행하고 출력을 줄 단위로 전달한다.</summary>
public static class ProcessRunner
{
    static ProcessRunner() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    private static Encoding OemEncoding
    {
        get
        {
            try { return Encoding.GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage); }
            catch { return Encoding.UTF8; }
        }
    }

    public static async Task<int> RunAsync(string exe, string args, string? stdin, IProgress<string>? log,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            StandardOutputEncoding = OemEncoding,
            StandardErrorEncoding = OemEncoding,
        };
        using var p = new Process { StartInfo = psi };
        void OnLine(object _, DataReceivedEventArgs e)
        {
            // chkdsk 등은 진행률을 \r로 덮어쓴다: 마지막 조각만 남긴다
            var line = e.Data?.Split('\r', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim();
            if (!string.IsNullOrEmpty(line)) log?.Report(line);
        }
        p.OutputDataReceived += OnLine;
        p.ErrorDataReceived += OnLine;

        p.Start();
        p.BeginOutputReadLine();
        p.BeginErrorReadLine();
        if (stdin is not null) await p.StandardInput.WriteAsync(stdin);
        p.StandardInput.Close();

        try
        {
            await p.WaitForExitAsync(ct);
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            throw;
        }
        p.WaitForExit(); // 출력 스트림을 끝까지 비운다
        return p.ExitCode;
    }

    public static string System32(string exe) =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), exe);
}
