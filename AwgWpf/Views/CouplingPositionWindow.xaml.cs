using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AwgWpf.Coupling;
using AwgWpf.Motion;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// <summary>
/// 耦合位置设置：一行一个位置（名称 + 参与轴 + 设定位置），保存到
/// <c>Configuration\CouplingPositions.ini</c>，供耦合流程按顺序使用。
/// </summary>
public partial class CouplingPositionWindow : Window
{
    private readonly CouplingPositionViewModel _viewModel;
    private readonly IProgress<string> _progress;
    private readonly DispatcherTimer _busyTimer;
    private readonly Stopwatch _busyWatch = new();
    private CancellationTokenSource? _moveCts;
    private string _busyBaseText = "";
    private bool _busy;
    private bool _closeConfirmed;

    public CouplingPositionWindow()
    {
        InitializeComponent();

        // 工控机可能是 768 高 / 125% 缩放：限制在可用工作区内，保证底部「保存/关闭」可见
        var work = SystemParameters.WorkArea;
        MaxHeight = Math.Max(520, work.Height - 24);
        MinHeight = Math.Min(MinHeight, MaxHeight);
        if (Height > MaxHeight)
            Height = MaxHeight;

        MaxWidth = Math.Max(900, work.Width - 16);
        MinWidth = Math.Min(MinWidth, MaxWidth);
        if (Width > MaxWidth)
            Width = MaxWidth;

        _viewModel = new CouplingPositionViewModel();
        DataContext = _viewModel;

        // 进度文字带“已用秒数”：即使某一步在等控制卡返回，界面也能看出程序还活着
        _progress = new Progress<string>(message =>
        {
            _busyBaseText = message;
            _viewModel.StatusText = message;
        });
        _busyTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _busyTimer.Tick += (_, _) =>
        {
            if (!_busy)
                return;

            var baseText = string.IsNullOrWhiteSpace(_busyBaseText) ? "正在执行…" : _busyBaseText;
            _viewModel.StatusText = $"{baseText}（已用 {_busyWatch.Elapsed.TotalSeconds:0.0} s）";
        };
    }

    // ---------------- 位置增删排序 ----------------

    private void BtnAdd_Click(object sender, RoutedEventArgs e) => _viewModel.AddPosition();

    private void BtnDuplicate_Click(object sender, RoutedEventArgs e) => _viewModel.DuplicateSelected();

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedPosition is not { } row)
            return;

        var result = MessageBox.Show(this,
            $"确定删除位置「{row.Name}」？\n（点「保存」之前不会写入配置文件）",
            "删除耦合位置", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (result == MessageBoxResult.Yes)
            _viewModel.RemoveSelected();
    }

    private void BtnUp_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelected(-1);

    private void BtnDown_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelected(1);

    // ---------------- 轴清单 ----------------

    private async void BtnRefreshCurrent_Click(object sender, RoutedEventArgs e)
        => await RunAsync(_viewModel.RefreshCurrentAsync, "读取当前值");

    private async void BtnCaptureAll_Click(object sender, RoutedEventArgs e)
        => await RunAsync(() => _viewModel.CaptureAsync(null), "取当前值");

    private async void BtnCaptureRow_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AxisTargetRow row })
            return;

        await RunAsync(() => _viewModel.CaptureAsync(row.Key), $"取「{row.DisplayName}」当前值");
    }

    private void BtnAllIncluded_Click(object sender, RoutedEventArgs e) => _viewModel.SetAllIncluded(true);

    private void BtnNoneIncluded_Click(object sender, RoutedEventArgs e) => _viewModel.SetAllIncluded(false);

    private void BtnSameStep_Click(object sender, RoutedEventArgs e) => _viewModel.SetAllSameStep();

    private void BtnNumberSteps_Click(object sender, RoutedEventArgs e) => _viewModel.NumberStepsInOrder();

    // ---------------- 移动到该位置 ----------------

    private async void BtnMove_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedPosition is not { } row)
            return;

        var position = row.Model;
        if (position.IsEmpty)
        {
            MessageBox.Show(this, "该位置还没有勾选任何轴。", "移动到该位置",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        var detail = position.Describe(MotionHubAxes());
        var stepText = position.DescribeSteps(MotionHubAxes());
        var stepBlock = stepText.Length > 0 ? $"\n\n分 {position.StepCount} 步执行（同一行同时动，停稳后再下一步）：\n{stepText}" : "";
        var warning = position.Enabled ? "" : "\n\n注意：该位置当前是「停用」状态。";

        // 限位提示：只在确认框里说明“这些轴在限位上，仍会照常下发”，不在这一步拦人
        var limitText = await DescribeLimitAxesAsync(position);
        var limitWarning = limitText.Length > 0
            ? $"\n\n注意：以下轴限位已触发：{limitText}\n仍会按原工程逻辑照常下发，由控制卡 EL 输入保护；若轴不动请检查限位开关/EL 电平。"
            : "";

        var result = MessageBox.Show(this,
            $"确认把机器移动到「{position.Name}」？\n\n{detail}{stepBlock}{warning}{limitWarning}\n\n移动前请确认光路/工件不会发生碰撞，运动过程中随时可按「软件急停」。",
            "移动到该位置", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (result != MessageBoxResult.Yes)
            return;

        _moveCts?.Dispose();
        _moveCts = new CancellationTokenSource();
        var token = _moveCts.Token;
        CouplingLog.Write($"窗口请求移动「{position.Name}」：{detail}" +
                          (stepText.Length > 0 ? $"｜分 {position.StepCount} 步：{stepText}" : ""));

        await RunAsync(ct => _viewModel.MoveSelectedAsync(_progress, ct), "移动到该位置", token);
    }

    private void BtnStopMove_Click(object sender, RoutedEventArgs e)
    {
        if (!_busy)
            return;

        _moveCts?.Cancel();
        _busyBaseText = "已请求停止，正在等当前指令返回…";
        _viewModel.StatusText = _busyBaseText;
        BtnStopMove.IsEnabled = false;
        CouplingLog.Write("窗口请求停止移动");
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!System.IO.File.Exists(CouplingLog.Path))
                CouplingLog.Write("（打开日志时文件不存在，已创建）");

            Process.Start(new ProcessStartInfo(CouplingLog.Path) { UseShellExecute = true });
            _viewModel.StatusText = $"日志：{CouplingLog.Path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开日志失败：{ex.Message}\n\n路径：{CouplingLog.Path}", "耦合位置设置",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------- 保存 / 关闭 ----------------

    private void BtnSave_Click(object sender, RoutedEventArgs e) => SaveOrReport();

    private bool SaveOrReport()
    {
        CommitGridEdit();

        var error = _viewModel.Save();
        if (error.Length == 0)
        {
            MessageBox.Show(this, $"已保存到：\n{_viewModel.ConfigPath}", "耦合位置设置",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        MessageBox.Show(this, error, "耦合位置设置", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_busy)
        {
            // 移动过程中先阻止关闭，避免“关了窗口机器还在走”没人看
            var stop = MessageBox.Show(this,
                "正在执行移动，先停止本次移动吗？\n（停止后再关闭窗口）",
                "耦合位置设置", MessageBoxButton.YesNo, MessageBoxImage.Warning);

            if (stop == MessageBoxResult.Yes)
                _moveCts?.Cancel();

            e.Cancel = true;
            return;
        }

        if (_closeConfirmed || !_viewModel.IsDirty)
            return;

        var result = MessageBox.Show(this, "有未保存的修改，是否保存？", "耦合位置设置",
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
        _busyTimer.Stop();
        _moveCts?.Dispose();
    }

    // ---------------- 内部 ----------------

    /// <summary>列出该位置里“限位已触发”的轴（只提示，不拦截）。</summary>
    private static async Task<string> DescribeLimitAxesAsync(CouplingPosition position)
    {
        var service = Motion.MotionHub.Service;
        if (!service.IsReady || position.IsEmpty)
            return "";

        var parts = new List<string>();
        foreach (var key in position.AxisTargets.Keys)
        {
            var axis = service.Get(key);
            if (axis is null)
                continue;

            try
            {
                var state = await Task.Run(() => service.ReadLimitStateAsync(key));
                if (state is Motion.AxisLimitState.None or Motion.AxisLimitState.Unknown)
                    continue;

                parts.Add($"{axis.DisplayName}({state.Describe()})");
            }
            catch
            {
                // 查询失败不提示
            }
        }

        return string.Join("、", parts);
    }

    private async Task RunAsync(Func<Task> action, string title)
        => await RunAsync(_ => action(), title, CancellationToken.None);

    private async Task RunAsync(Func<CancellationToken, Task> action, string title, CancellationToken token)
    {
        if (_busy)
            return;

        var canStop = token.CanBeCanceled;
        try
        {
            _busy = true;
            _busyBaseText = "";
            _busyWatch.Restart();
            LeftPanel.IsEnabled = false;
            RightPanel.IsEnabled = false;
            BtnStopMove.IsEnabled = canStop;
            _busyTimer.Start();

            // 兜底：任何一步 3 分钟不返回（驱动/卡无响应、等内部锁），也要把界面还回来
            var work = action(token);
            var finished = await Task.WhenAny(work, Task.Delay(TimeoutAfter));
            if (finished != work)
            {
                _ = work.ContinueWith(t => _ = t.Exception, TaskScheduler.Default);
                CouplingLog.Write($"{title}：{TimeoutAfter.TotalMinutes:0} 分钟内没有返回，界面已恢复");
                _viewModel.StatusText =
                    $"{title}：{TimeoutAfter.TotalMinutes:0} 分钟没有返回（控制卡/驱动可能无响应），已恢复界面；" +
                    "请用「软件急停」并查看 Logs\\Coupling.log";
                MessageBox.Show(this,
                    $"{title} 超过 {TimeoutAfter.TotalMinutes:0} 分钟没有返回。\n" +
                    "多半是控制卡/驱动无响应，或前面某次运动还在等内部锁。\n\n" +
                    "请先点主界面「软件急停」，再查看 Logs\\Coupling.log；必要时关闭软件后重新初始化控制卡。",
                    title, MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            await work;
        }
        catch (OperationCanceledException)
        {
            _viewModel.StatusText = $"{title}已取消";
        }
        catch (Exception ex)
        {
            CouplingLog.Write($"{title} 异常：{ex.GetType().Name} - {ex.Message}");
            _viewModel.StatusText = $"{title}失败：{ex.GetType().Name} - {ex.Message}";
        }
        finally
        {
            _busyTimer.Stop();
            _busyWatch.Stop();
            _busy = false;
            LeftPanel.IsEnabled = true;
            RightPanel.IsEnabled = true;
            BtnStopMove.IsEnabled = false;
        }
    }

    private static readonly TimeSpan TimeoutAfter = TimeSpan.FromMinutes(3);

    /// <summary>把 DataGrid 里正在编辑的单元格提交，避免刚输入的设定位置没进内存。</summary>
    private void CommitGridEdit()
    {
        try
        {
            AxisGrid.CommitEdit(DataGridEditingUnit.Cell, true);
            AxisGrid.CommitEdit(DataGridEditingUnit.Row, true);
        }
        catch
        {
            // 没有正在编辑的单元格
        }
    }

    private static IReadOnlyList<Motor.AxisConfig> MotionHubAxes() => Motion.MotionHub.Axes;
}
