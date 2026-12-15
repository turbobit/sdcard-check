using System.Windows;
using System.Windows.Controls;
using SdCardCheck.App.ViewModels;

namespace SdCardCheck.App;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        DataContext = new MainViewModel();
    }

    private void Log_TextChanged(object sender, TextChangedEventArgs e) => ((TextBox)sender).ScrollToEnd();

    private bool _closeNow;

    protected override async void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        var vm = (MainViewModel)DataContext;
        if (_closeNow || MainViewModel.Demo || !vm.AnyBusy) { base.OnClosing(e); return; }

        e.Cancel = true;
        var answer = MessageBox.Show(this, "진행 중인 작업이 있습니다. 모두 취소하고 종료할까요?", "종료",
            MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (answer != MessageBoxResult.Yes) return;

        // 취소한 작업이 카드의 임시 파일을 지우고 장치 잠금을 풀 때까지 기다린 뒤 닫는다
        vm.CancelAllCommand.Execute(null);
        IsEnabled = false;
        Title += " — 작업을 정리하는 중…";
        for (int i = 0; i < 300 && vm.AnyBusy; i++) await Task.Delay(100);
        _closeNow = true;
        Close();
    }
}
