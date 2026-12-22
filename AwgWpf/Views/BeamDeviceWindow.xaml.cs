using System.Windows;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// 光束分析仪设备选择窗口：列出可用设备供用户选择。
public partial class BeamDeviceWindow : Window
{
    private readonly BeamDeviceViewModel _viewModel;
    private bool _closed;

    /// 构造窗口并初始化组件。
    public BeamDeviceWindow()
    {
        InitializeComponent();
        _viewModel = new BeamDeviceViewModel();
        DataContext = _viewModel;
        _viewModel.Accepted += OnAccepted;
        Closed += (_, _) => _closed = true;
        Loaded += async (_, _) => await _viewModel.RefreshAsync();
    }

    private void OnAccepted(object? sender, EventArgs e)
    {
        if (_closed)
            return;

        DialogResult = true;
    }
}
