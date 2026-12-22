using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using AwgWpf.Coupling;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// <summary>
/// 电爪设置窗口：IO 映射 + 时序 + 手动操作（使能复位/夹持/松开/回零）。
/// 参数存 Configuration\Gripper.ini，流程里「电爪」动作直接引用。
/// </summary>
public partial class GripperWindow : Window
{
    private readonly GripperViewModel _viewModel;
    private readonly DispatcherTimer _stateTimer;
    private bool _closeConfirmed;

    public GripperWindow()
    {
        _viewModel = new GripperViewModel();
        DataContext = _viewModel;

        InitializeComponent();

        _stateTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _stateTimer.Tick += async (_, _) =>
        {
            if (!_viewModel.IsBusy)
                await _viewModel.RefreshStateAsync();
        };

        Loaded += (_, _) =>
        {
            _stateTimer.Start();
            _ = _viewModel.RefreshStateAsync();
        };

        Closed += (_, _) => _stateTimer.Stop();
    }

    private async void BtnRefresh_Click(object sender, RoutedEventArgs e) => await _viewModel.RefreshStateAsync();

    private async void BtnDiagnose_Click(object sender, RoutedEventArgs e)
    {
        if (MessageBox.Show(this,
                "步位诊断会真的让电爪动 4 次（都不选 / 步1 / 步2 / 步1+步2），每次都会脉冲「运行」。\n\n" +
                "确认工件/夹具安全后继续？", "电爪设置",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        await _viewModel.DiagnoseAsync();
    }

    private void BtnAllOff_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.ManualStep1 = false;
        _viewModel.ManualStep2 = false;
        _viewModel.ManualRun = false;
        _viewModel.ManualReset = false;
        _viewModel.ManualHome = false;
        _viewModel.ManualEnable = false;
        _viewModel.StatusText = "已把步1/步2/运行/复位/回零 全部断开（使能保留，需要的话再取消勾选）";
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e) => SaveOrReport();

    private bool SaveOrReport()
    {
        if (_viewModel.Save())
        {
            MessageBox.Show(this,
                $"已保存到：\n{GripperHub.ConfigPath}\n\n" +
                "流程里加一步「电爪」，参数1 填 夹持 / 松开 / 使能复位 / 回零 即可用（不用重启程序）。",
                "电爪设置", MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        MessageBox.Show(this, _viewModel.StatusText, "电爪设置",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!System.IO.File.Exists(GripperLog.Path))
                GripperLog.Write("（打开日志时文件不存在，已创建）");

            Process.Start(new ProcessStartInfo(GripperLog.Path) { UseShellExecute = true });
            _viewModel.StatusText = $"日志：{GripperLog.Path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开日志失败：{ex.Message}\n\n路径：{GripperLog.Path}",
                "电爪设置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        _stateTimer.Stop();

        if (_viewModel.IsBusy)
        {
            MessageBox.Show(this, "电爪正在动作，等这一下完成再关窗口。", "电爪设置",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            e.Cancel = true;
            _stateTimer.Start();
            return;
        }

        if (_closeConfirmed || !_viewModel.IsDirty)
            return;

        var result = MessageBox.Show(this, "有未保存的修改，是否保存？", "电爪设置",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

        if (result == MessageBoxResult.Cancel)
        {
            e.Cancel = true;
            _stateTimer.Start();
            return;
        }

        if (result == MessageBoxResult.Yes && !SaveOrReport())
        {
            e.Cancel = true;
            _stateTimer.Start();
            return;
        }

        _closeConfirmed = true;
    }
}
