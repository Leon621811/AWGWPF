namespace AwgWpf.ViewModels;

/// <summary>
/// 页签数据模型：用于动态生成主界面内的功能页签。
/// </summary>
public class TabItemViewModel : ObservableObject
{
    private string _header = string.Empty;
    private string _description = string.Empty;

    public TabItemViewModel()
    {
    }

    public TabItemViewModel(string header, string description = "")
    {
        _header = header;
        _description = description;
    }

    public string Header
    {
        get => _header;
        set => SetProperty(ref _header, value);
    }

    public string Description
    {
        get => _description;
        set => SetProperty(ref _description, value);
    }
}
