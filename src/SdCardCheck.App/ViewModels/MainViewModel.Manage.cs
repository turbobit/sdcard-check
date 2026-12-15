namespace SdCardCheck.App.ViewModels;

public sealed partial class MainViewModel
{
    private void InitManage() { }

    private void OnSelectedChanged()
    {
        LoadHistoryRows();
    }
}
