using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using AwgWpf.Coupling;
using AwgWpf.Motion;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// <summary>
/// 耦合流程设置：自由增删流程与步骤（动作 + 参数），可按顺序试运行。
/// 保存到 <c>Configuration\CouplingFlows.ini</c>。
/// </summary>
public partial class CouplingFlowWindow : Window
{
    private readonly CouplingFlowViewModel _viewModel;
    private readonly DispatcherTimer _runTimer;
    private readonly Stopwatch _runWatch = new();
    private CancellationTokenSource? _runCts;
    private string _runBaseText = "";
    private bool _busy;
    private bool _closeConfirmed;

    public CouplingFlowWindow()
    {
        InitializeComponent();

        var work = SystemParameters.WorkArea;
        MaxHeight = Math.Max(560, work.Height - 24);
        MinHeight = Math.Min(MinHeight, MaxHeight);
        if (Height > MaxHeight)
            Height = MaxHeight;

        MaxWidth = Math.Max(1000, work.Width - 16);
        if (Width > MaxWidth)
            Width = MaxWidth;

        _viewModel = new CouplingFlowViewModel();
        DataContext = _viewModel;

        _runTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _runTimer.Tick += (_, _) =>
        {
            if (!_busy)
                return;
            var baseText = string.IsNullOrWhiteSpace(_runBaseText) ? "流程执行中…" : _runBaseText;
            _viewModel.StatusText = $"{baseText}（已用 {_runWatch.Elapsed.TotalSeconds:0.0} s）";
        };
    }

    // ---------------- 流程 ----------------

    private void BtnAddFlow_Click(object sender, RoutedEventArgs e) => _viewModel.AddFlow();

    private void BtnDuplicateFlow_Click(object sender, RoutedEventArgs e) => _viewModel.DuplicateSelectedFlow();

    private void BtnDeleteFlow_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedFlow is not { } row)
            return;

        if (MessageBox.Show(this, $"确定删除流程「{row.Name}」？\n（点「保存」之前不会写入配置文件）",
                "删除流程", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            _viewModel.RemoveSelectedFlow();
    }

    private void BtnFlowUp_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelectedFlow(-1);

    private void BtnFlowDown_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelectedFlow(1);

    // ---------------- 步骤 ----------------

    private void BtnAddStep_Click(object sender, RoutedEventArgs e) => _viewModel.AddStep();

    private void BtnDeleteStep_Click(object sender, RoutedEventArgs e) => _viewModel.RemoveSelectedStep();

    private void BtnStepUp_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelectedStep(-1);

    private void BtnStepDown_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelectedStep(1);

    // ---------------- 试运行 ----------------

    private async void BtnRun_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        if (_viewModel.SelectedFlow is not { } row)
            return;

        if (row.Model.IsEmpty)
        {
            MessageBox.Show(this, "这个流程还没有步骤。", "试运行", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var plan = row.Model.Describe();
        var warning = row.Model.Enabled ? "" : "\n\n注意：该流程当前是「停用」状态。";
        if (MessageBox.Show(this,
                $"按顺序执行流程「{row.Name}」？\n\n{plan}{warning}\n\n会真的动机构/输出 IO，请确认安全；执行中可点「停止流程」。",
                "试运行流程", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _runCts?.Dispose();
        _runCts = new CancellationTokenSource();
        var token = _runCts.Token;
        var progress = new Progress<FlowProgress>(p =>
        {
            _runBaseText = p.Message;
            _viewModel.StatusText = p.Message;
        });

        try
        {
            _busy = true;
            _runBaseText = "流程开始…";
            _runWatch.Restart();
            LeftPanel.IsEnabled = false;
            RightPanel.IsEnabled = false;
            BtnRun.IsEnabled = false;
            BtnStopRun.IsEnabled = true;
            _runTimer.Start();

            // 整个流程放到后台线程：控制卡调用不会卡界面；提示确认再切回 UI 线程弹框
            var result = await Task.Run(() =>
                _viewModel.RunSelectedAsync(ConfirmOnUi, progress, token), token);

            _runTimer.Stop();
            _viewModel.StatusText = result.Success ? result.Message : $"执行失败：{result.Message}";

            MessageBox.Show(this, result.Success ? result.Message : $"执行失败：{result.Message}",
                "试运行流程", MessageBoxButton.OK,
                result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (OperationCanceledException)
        {
            _viewModel.StatusText = "流程已停止";
        }
        catch (Exception ex)
        {
            Coupling.FlowLog.Write($"试运行异常：{ex.GetType().Name} - {ex.Message}");
            _viewModel.StatusText = $"执行异常：{ex.GetType().Name} - {ex.Message}";
            MessageBox.Show(this, _viewModel.StatusText, "试运行流程", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _runTimer.Stop();
            _runWatch.Stop();
            _busy = false;
            LeftPanel.IsEnabled = true;
            RightPanel.IsEnabled = true;
            BtnRun.IsEnabled = true;
            BtnStopRun.IsEnabled = false;
        }
    }

    private void BtnStopRun_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy)
            return;

        _runCts?.Cancel();
        _runBaseText = "正在停止流程…";
        _viewModel.StatusText = _runBaseText;
        BtnStopRun.IsEnabled = false;
        Coupling.FlowLog.Write("窗口请求停止流程");
    }

    /// <summary>「提示确认」步骤：在 UI 线程弹框，确定=继续，取消=终止流程。</summary>
    private bool ConfirmOnUi(string text)
    {
        var result = Dispatcher.Invoke(() => MessageBox.Show(this, text, "流程提示",
            MessageBoxButton.OKCancel, MessageBoxImage.Information));
        Coupling.FlowLog.Write($"流程提示：{text} → {(result == MessageBoxResult.OK ? "继续" : "取消")}");
        return result == MessageBoxResult.OK;
    }

    // ---------------- 保存 / 关闭 ----------------

    private void BtnSave_Click(object sender, RoutedEventArgs e) => SaveOrReport();

    private bool SaveOrReport()
    {
        var error = _viewModel.Save();
        if (error.Length == 0)
        {
            MessageBox.Show(this, $"已保存到：\n{_viewModel.ConfigPath}", "耦合流程设置",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        MessageBox.Show(this, error, "耦合流程设置", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    /// <summary>跳到调平方案设置（压力法）。</summary>
    private void BtnParallelAlign_Click(object sender, RoutedEventArgs e)
        => new ParallelAlignWindow { Owner = this }.ShowDialog();

    private void BtnBeamSpot_Click(object sender, RoutedEventArgs e)
        => new BeamSpotWindow { Owner = this }.ShowDialog();

    private void BtnBeamSpotXy_Click(object sender, RoutedEventArgs e)
        => new BeamSpotXyWindow { Owner = this }.ShowDialog();

    /// <summary>直接跳到压胶方案设置（流程里只写方案名，参数都在那个窗口里调）。</summary>
    private void BtnPressureLoops_Click(object sender, RoutedEventArgs e)
        => new PressureLoopWindow { Owner = this }.ShowDialog();

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!System.IO.File.Exists(FlowLog.Path))
                FlowLog.Write("（打开日志时文件不存在，已创建）");

            Process.Start(new ProcessStartInfo(FlowLog.Path) { UseShellExecute = true });
            _viewModel.StatusText = $"日志：{FlowLog.Path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开日志失败：{ex.Message}\n\n路径：{FlowLog.Path}", "耦合流程设置",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_busy)
        {
            var stop = MessageBox.Show(this, "流程正在执行，先停止再关闭吗？", "耦合流程设置",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (stop == MessageBoxResult.Yes)
                _runCts?.Cancel();

            e.Cancel = true;
            return;
        }

        if (_closeConfirmed || !_viewModel.IsDirty)
            return;

        var result = MessageBox.Show(this, "有未保存的修改，是否保存？", "耦合流程设置",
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
        _runTimer.Stop();
        _runCts?.Dispose();
    }
}
