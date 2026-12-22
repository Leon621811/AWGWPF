using System.Windows;
using System.Windows.Controls;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// 光束分析仪展示控件：显示光斑图像、曲线与指标。
public partial class BeamProfilerView : UserControl
{
    private readonly BeamProfilerViewModel _viewModel;

    /// 构造控件并初始化组件。
    public BeamProfilerView()
    {
        InitializeComponent();

        _viewModel = new BeamProfilerViewModel();
        DataContext = _viewModel;
        _viewModel.SelectDeviceRequested += OnSelectDeviceRequested;
        _viewModel.SettingsRequested += OnSettingsRequested;

        Loaded += (_, _) => _viewModel.OnLoaded();
        Unloaded += (_, _) => _viewModel.OnUnloaded();
    }

    private void OnSelectDeviceRequested(object? sender, EventArgs e)
    {
        var dialog = new BeamDeviceWindow
        {
            Owner = Window.GetWindow(this)
        };
        dialog.ShowDialog();
        _viewModel.OnDeviceSelectionClosed();
    }

    private void OnSettingsRequested(object? sender, EventArgs e)
    {
        var dialog = new BeamProfilerSettingsWindow
        {
            Owner = Window.GetWindow(this)
        };
        dialog.ShowDialog();
        _viewModel.ReloadSettings();
    }

    private void BtnFocusSpot_Click(object sender, RoutedEventArgs e)
    {
        if (ZoomCombo is not null)
            ZoomCombo.SelectedIndex = 0;
        Heatmap.ZoomFactor = 1.0;
    }

    private void ZoomCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Heatmap is null)
            return;

        double[] factors = { 1, 2, 4, 8, 16 };
        var index = Math.Clamp(ZoomCombo.SelectedIndex, 0, factors.Length - 1);
        Heatmap.ZoomFactor = factors[index];
    }
}
