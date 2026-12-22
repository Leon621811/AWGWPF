using System.Windows;
using AwgWpf.ViewModels;

namespace AwgWpf;

/// <summary>IO 设置窗口：IO 功能表（每行一个功能，可测试/保存） + 板卡 12 进/12 出监控。</summary>
public partial class IoPanelWindow : Window
{
    private readonly IoWindowViewModel _viewModel;

    public IoPanelWindow()
    {
        InitializeComponent();
        _viewModel = new IoWindowViewModel();
        DataContext = _viewModel;
        Closed += (_, _) => _viewModel.Stop();
    }
}
