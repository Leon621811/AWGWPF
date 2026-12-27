using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using AwgWpf.Beam;
using AwgWpf.Coupling;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// XY 光斑扫描窗口：配置并执行 X/Y 二维光斑扫描。
public partial class BeamSpotXyWindow : Window
{
    private readonly BeamSpotXyViewModel _viewModel;
    private readonly DispatcherTimer _liveTimer;
    private bool _closeConfirmed;
    private bool _liveBusy;
    private bool _closed;

    /// 构造窗口并初始化组件。
    public BeamSpotXyWindow()
    {
        _viewModel = new BeamSpotXyViewModel();
        DataContext = _viewModel;
        InitializeComponent();

        _liveTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _liveTimer.Tick += async (_, _) => await RefreshLiveAsync();
        Loaded += async (_, _) =>
        {
            _liveTimer.Start();
            await RefreshLiveAsync();
        };
        Closed += (_, _) =>
        {
            _closed = true;
            _liveTimer.Stop();
        };
    }

    private async Task RefreshLiveAsync()
    {
        if (_closed || _liveBusy)
            return;

        _liveBusy = true;
        try
        {
            await _viewModel.RefreshLiveAsync();
        }
        catch (Exception ex)
        {
            _viewModel.LiveText = $"—（刷新失败：{ex.Message}）";
        }
        finally
        {
            _liveBusy = false;
        }
    }

    private void BtnAdd_Click(object sender, RoutedEventArgs e) => _viewModel.AddProfile();
    private void BtnDuplicate_Click(object sender, RoutedEventArgs e) => _viewModel.DuplicateSelected();

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;
        if (MessageBox.Show(this, $"删除 XY 找光斑方案「{_viewModel.Selected.Name}」？",
                "XY轴找最小光斑", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;
        _viewModel.RemoveSelected();
    }

    private void BtnUp_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelected(-1);
    private void BtnDown_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelected(1);

    private async void BtnRead_Click(object sender, RoutedEventArgs e)
    {
        await RefreshLiveAsync();
        _viewModel.StatusText = "实时读数：" + _viewModel.LiveText;
    }

    private async void BtnTest_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        var p = _viewModel.Selected.Model;
        if (!BeamProfilerHub.Service.IsConnected)
        {
            MessageBox.Show(this,
                "光斑仪没连上。\n\n请先到主界面「光束分析」页连接 BP209（或在设备设置里勾自动连接）。",
                "XY轴找最小光斑", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var confirm = MessageBox.Show(this,
            $"即将按「{p.Name}」真实扫描：\n\n" +
            $"X 轴：{p.XAxisName}，±{p.XRange:0.###} / 步距 {p.XStep:0.###}（{p.XStepCount} 点），{p.XSpeedPps:0}pps\n" +
            $"Y 轴：{p.YAxisName}，±{p.YRange:0.###} / 步距 {p.YStep:0.###}（{p.YStepCount} 点），{p.YSpeedPps:0}pps\n" +
            $"判据：{p.MetricText}；每点 {p.Frames} 帧中值\n" +
            $"轮数：{p.Rounds}；边缘扩展：{p.EdgeExtendRounds} 次；结束回起点：{(p.RestoreStart ? "是" : "否")}\n" +
            (p.StopAtOrBelowUm > 0 ? $"阈值早停：≤{p.StopAtOrBelowUm:0.###}μm（可能提前结束）\n" : "阈值早停：关闭（扫完整段）\n") +
            "\nX/Y 轴会真实移动，确认行程内无人、无异物后继续。",
            "确认运行 XY 找最小光斑", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
            return;

        await _viewModel.TestAsync();
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.CancelTest();
        _viewModel.StatusText = "已请求停止（正在缓停 X/Y 轴）";
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e) => SaveOrReport();

    private bool SaveOrReport()
    {
        if (_viewModel.Save())
        {
            MessageBox.Show(this,
                $"已保存到：\n{BeamSpotXyHub.ConfigPath}\n\n" +
                "流程里选择动作「XY轴找最小光斑」并选这个方案名即可，无需重启。",
                "XY轴找最小光斑", MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        MessageBox.Show(this, _viewModel.StatusText, "XY轴找最小光斑",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!System.IO.File.Exists(BeamSpotXyLog.Path))
                BeamSpotXyLog.Write("（打开日志时文件不存在，已创建）");
            Process.Start(new ProcessStartInfo(BeamSpotXyLog.Path) { UseShellExecute = true });
            _viewModel.StatusText = $"日志：{BeamSpotXyLog.Path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开日志失败：{ex.Message}\n\n路径：{BeamSpotXyLog.Path}",
                "XY轴找最小光斑", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            var stop = MessageBox.Show(this, "正在扫描，先停止再关闭吗？", "XY轴找最小光斑",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (stop == MessageBoxResult.Yes)
                _viewModel.CancelTest();
            e.Cancel = true;
            return;
        }

        if (_closeConfirmed || !_viewModel.IsDirty)
        {
            _liveTimer.Stop();
            return;
        }

        var result = MessageBox.Show(this, "有未保存的修改，是否保存？", "XY轴找最小光斑",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (result == MessageBoxResult.Cancel)
        {
            e.Cancel = true;
            return;
        }
        if (result == MessageBoxResult.Yes && !SaveOrReport())
        {
            e.Cancel = true;
            return;
        }
        _closeConfirmed = true;
        _liveTimer.Stop();
    }
}
