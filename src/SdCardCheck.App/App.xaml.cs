using System.Windows;
using System.Windows.Threading;

namespace SdCardCheck.App;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        // 예기치 못한 오류로 프로그램이 통째로 죽지 않게 한다(검사 중인 다른 카드 보호).
        DispatcherUnhandledException += OnUnhandled;
        ViewModels.MainViewModel.Demo = e.Args.Contains("--demo", StringComparer.OrdinalIgnoreCase);
        base.OnStartup(e);
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        e.Handled = true;
        MessageBox.Show("예기치 못한 오류가 발생했습니다.\n\n" + e.Exception.Message, "SD카드 점검 도구",
            MessageBoxButton.OK, MessageBoxImage.Error);
    }
}
