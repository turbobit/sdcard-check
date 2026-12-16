using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SdCardCheck.Core.Drives;

namespace SdCardCheck.App.Views;

/// <summary>
/// 데이터를 지우는 작업 전의 확인창. 대상 드라이브 문자를 직접 입력해야 진행된다
/// (엉뚱한 카드를 지우는 실수를 막기 위해).
/// </summary>
public sealed class ConfirmDangerWindow : Window
{
    private readonly TextBox _input = new() { Width = 80, FontSize = 16, MaxLength = 2, HorizontalAlignment = HorizontalAlignment.Left };
    private readonly Button _ok;
    private readonly string _expected;

    private ConfirmDangerWindow(string action, string consequence, CardDrive drive)
    {
        _expected = drive.Letter.TrimEnd(':');
        Title = action;
        SizeToContent = SizeToContent.Height;
        Width = 480;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        FontFamily = new FontFamily("Malgun Gothic, Segoe UI");
        FontSize = 15;

        var panel = new StackPanel { Margin = new Thickness(20) };
        panel.Children.Add(new TextBlock
        {
            Text = $"{action}: {drive.Letter}", FontSize = 17, FontWeight = FontWeights.SemiBold,
            Foreground = (Brush)Application.Current.Resources["Danger"]
        });
        panel.Children.Add(new TextBlock
        {
            Margin = new Thickness(0, 10, 0, 0), TextWrapping = TextWrapping.Wrap,
            Text = $"이름: {(string.IsNullOrEmpty(drive.Label) ? "(없음)" : drive.Label)}\n" +
                   $"장치: {drive.Model}\n" +
                   $"용량: {Format.Bytes(drive.TotalBytes)} ({drive.FileSystem})\n" +
                   $"사용 중: {Format.Bytes(drive.TotalBytes - drive.FreeBytes)}"
        });
        panel.Children.Add(new TextBlock
        {
            Margin = new Thickness(0, 12, 0, 0), TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.SemiBold,
            Text = consequence
        });
        panel.Children.Add(new TextBlock
        {
            Margin = new Thickness(0, 14, 0, 6), TextWrapping = TextWrapping.Wrap,
            Text = $"계속하려면 드라이브 문자 {_expected} 를 입력하세요."
        });
        System.Windows.Automation.AutomationProperties.SetName(_input, "확인용 드라이브 문자");
        panel.Children.Add(_input);

        _ok = new Button
        {
            Content = action, IsEnabled = false, IsDefault = true, MinWidth = 110,
            Style = (Style)Application.Current.Resources["DangerBtn"]
        };
        var cancel = new Button { Content = "취소", IsCancel = true, MinWidth = 80, Margin = new Thickness(0) };
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 18, 0, 0)
        };
        buttons.Children.Add(_ok);
        buttons.Children.Add(cancel);
        panel.Children.Add(buttons);
        Content = panel;

        _input.TextChanged += (_, _) =>
            _ok.IsEnabled = string.Equals(_input.Text.Trim().TrimEnd(':'), _expected, StringComparison.OrdinalIgnoreCase);
        _ok.Click += (_, _) => DialogResult = true;
        Loaded += (_, _) => _input.Focus();
    }

    /// <returns>사용자가 드라이브 문자를 입력하고 확인했으면 true.</returns>
    public static bool Ask(string action, string consequence, CardDrive drive)
    {
        var w = new ConfirmDangerWindow(action, consequence, drive) { Owner = Application.Current.MainWindow };
        return w.ShowDialog() == true;
    }
}
