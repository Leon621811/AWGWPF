using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Threading;
using AwgWpf.Coupling;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// <summary>
/// 压胶方案设置（压力闭环）：一个方案 = 一套压胶参数，保存到 <c>Configuration\PressureLoops.ini</c>。
/// 流程里用「压力闭环压胶」动作引用方案名，所以换参数不用动流程。
/// </summary>
public partial class PressureLoopWindow : Window
{
    private readonly PressureLoopViewModel _viewModel;
    private readonly DispatcherTimer _liveTimer;
    private bool _closeConfirmed;
    private bool _liveBusy;

    public PressureLoopWindow()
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

        _viewModel = new PressureLoopViewModel();
        DataContext = _viewModel;

        // 实时压力：窗口打开期间按传感器刷新间隔读一次，方便一边调一边看
        _liveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Sensor.SensorConfig.ClampRefreshInterval(Sensor.SensorHub.RefreshIntervalMs))
        };
        _liveTimer.Tick += async (_, _) => await RefreshLiveAsync();
        Sensor.SensorHub.RefreshIntervalChanged += OnRefreshIntervalChanged;
        Loaded += (_, _) => _liveTimer.Start();
        Closed += (_, _) =>
        {
            _liveTimer.Stop();
            Sensor.SensorHub.RefreshIntervalChanged -= OnRefreshIntervalChanged;
        };

        // 数字框是失焦才写回，失焦后刷一次摘要
        AddHandler(LostKeyboardFocusEvent, new System.Windows.Input.KeyboardFocusChangedEventHandler(OnLostFocus), true);
    }

    private void OnRefreshIntervalChanged(int intervalMs)
        => _liveTimer.Interval = TimeSpan.FromMilliseconds(Sensor.SensorConfig.ClampRefreshInterval(intervalMs));

    private void OnLostFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is null or Window)
            _viewModel.RefreshSummary();
    }

    private async Task RefreshLiveAsync()
    {
        if (_liveBusy)
            return;

        _liveBusy = true;
        try
        {
            await _viewModel.RefreshLiveAsync();
        }
        finally
        {
            _liveBusy = false;
        }
    }

    // ---------------- 方案增删 ----------------

    private void BtnAdd_Click(object sender, RoutedEventArgs e) => _viewModel.AddProfile();

    private void BtnDuplicate_Click(object sender, RoutedEventArgs e) => _viewModel.DuplicateSelected();

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is not { } row)
            return;

        if (MessageBox.Show(this, $"确定删除压胶方案「{row.Name}」？\n（点「保存」之前不会写入配置文件）",
                "删除方案", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            _viewModel.RemoveSelected();
    }

    private void BtnUp_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelected(-1);

    private void BtnDown_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelected(1);

    // ---------------- 试压 ----------------

    private async void BtnReadPressure_Click(object sender, RoutedEventArgs e) => await RefreshLiveAsync();

    private async void BtnTest_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SelectedProfile is not { } profile || _viewModel.IsBusy)
            return;

        var sensor = Sensor.SensorHub.Find(profile.SensorName);
        var detail = PressureDetail(profile, sensor?.Unit ?? "");

        if (MessageBox.Show(this,
                $"按方案「{profile.Name}」真的压一次？\n\n{detail}\n\n" +
                "会真的动机构：请确认该轴行程内没有会被压坏的东西，操作员的手也离开机构。\n" +
                "压胶过程可随时点「停止（急停本轴）」或软件急停。",
                "试压确认", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        try
        {
            await _viewModel.TestAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"试压异常：{ex.Message}", "压合方案设置",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string PressureDetail(PressureLoopProfile profile, string unit)
    {
        var u = string.IsNullOrWhiteSpace(unit) ? "" : $" {unit}";
        return $"轴：{profile.AxisName}（{profile.DirectionText}压）\n" +
               $"目标：{profile.TargetPressure:0.###} ± {profile.Tolerance:0.###}{u}，保压 {profile.HoldSeconds:0.##} 秒\n" +
               $"速度：快进 {profile.ApproachSpeed:0} / 细压 {profile.PressSpeed:0} / 退让 {profile.BackoffSpeed:0} pps\n" +
               $"保护：最大行程 {profile.MaxTravel:0.###}、超压 {profile.OverPressure:0.###}{u}、超时 {profile.TimeoutSeconds:0.#} 秒";
    }

    private async void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.StopAxisAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"停止失败：{ex.Message}", "压合方案设置",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------- 保存 / 关闭 ----------------

    private void BtnSave_Click(object sender, RoutedEventArgs e) => SaveOrReport();

    private bool SaveOrReport()
    {
        if (_viewModel.Save())
        {
            MessageBox.Show(this,
                $"已保存到：\n{PressureLoopHub.ConfigPath}\n\n" +
                "流程里「压力闭环压胶」动作选择方案名即可直接用（不用重启程序）。",
                "压合方案设置", MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        MessageBox.Show(this, _viewModel.StatusText, "压合方案设置",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!System.IO.File.Exists(PressureLog.Path))
                PressureLog.Write("（打开日志时文件不存在，已创建）");

            Process.Start(new ProcessStartInfo(PressureLog.Path) { UseShellExecute = true });
            _viewModel.StatusText = $"日志：{PressureLog.Path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开日志失败：{ex.Message}\n\n路径：{PressureLog.Path}",
                "压合方案设置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            var stop = MessageBox.Show(this, "压胶正在进行，先停止再关闭吗？", "压合方案设置",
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

        var result = MessageBox.Show(this, "有未保存的修改，是否保存？", "压合方案设置",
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
