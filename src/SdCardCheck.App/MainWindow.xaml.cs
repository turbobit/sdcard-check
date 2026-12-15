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

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        var vm = (MainViewModel)DataContext;
        if (!MainViewModel.Demo && vm.Drives.Any(d => d.IsBusy))
        {
            var answer = MessageBox.Show(this, "진행 중인 작업이 있습니다. 모두 취소하고 종료할까요?", "종료",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (answer != MessageBoxResult.Yes) { e.Cancel = true; return; }
            vm.CancelAllCommand.Execute(null);
        }
        base.OnClosing(e);
    }
}
