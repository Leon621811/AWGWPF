using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.ComponentModel;
using System.Windows.Input;
using AwgWpf.OpticalSwitch;
using AwgWpf.Motion;
using AwgWpf.Services;
using AwgWpf.Uv;
using AwgWpf.ViewModels;
using AwgWpf.Authentication;
using AwgWpf.Views;

namespace AwgWpf;

/// <summary>
/// 主界面窗口。数据上下文为 MainViewModel（由初始化界面传入运动控制卡服务）。
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
        : this(null)
    {
    }

    public MainWindow(IMotionCardService? motionCard)
    {
        // 先建立数据上下文，再构建界面，确保页签内容模板在首次加载时即可正确绑定
        DataContext = new MainViewModel(motionCard);

        InitializeComponent();

        OpticalSwitchHub.Service.ConnectionChanged += OnOpticalSwitchChanged;
        OpticalSwitchHub.Service.ChannelChanged += OnOpticalSwitchChanged;
        UvMachineHub.Service.ConnectionChanged += OnUvMachineChanged;
        UvMachineHub.Service.StateChanged += OnUvMachineChanged;
        Closed += (_, _) =>
        {
            OpticalSwitchHub.Service.ConnectionChanged -= OnOpticalSwitchChanged;
            OpticalSwitchHub.Service.ChannelChanged -= OnOpticalSwitchChanged;
            UvMachineHub.Service.ConnectionChanged -= OnUvMachineChanged;
            UvMachineHub.Service.StateChanged -= OnUvMachineChanged;
        };
        UpdateOpticalSwitchStatus();
        UpdateUvMachineStatus();
        Closing += MainWindow_Closing;

        // 首次显示后最大化，适配不同分辨率的工控机屏幕
        Loaded += (_, _) =>
        {
            if (WindowState != WindowState.Maximized)
                WindowState = WindowState.Maximized;
        };
    }

    private void MainWindow_Closing(object? sender, CancelEventArgs e)
    {
        if (!MachineOperationCoordinator.IsBusy)
            return;

        var status = MachineOperationCoordinator.Status;
        var confirm = MessageBox.Show(
            $"设备正在执行「{status.Owner}」。\n\n退出前将先对全部轴执行软件急停；" +
            "请确认人员已离开危险区域。是否继续退出？",
            "设备仍在运行", MessageBoxButton.YesNo, MessageBoxImage.Warning);
        if (confirm != MessageBoxResult.Yes)
        {
            e.Cancel = true;
            return;
        }

        var stop = MotionStopCoordinator.StopAllBlocking(emergency: true);
        if (!stop.Success)
        {
            e.Cancel = true;
            MessageBox.Show(
                "退出已取消：未能确认全部轴停止，请立即拍硬件急停。\n\n" + stop.Message,
                "停止未确认", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private bool EnsurePermission(AppPermission permission)
    {
        if (PermissionService.Demand(permission, out var reason))
            return true;

        MessageBox.Show(this, reason, "权限不足",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void BtnOpticalSwitch_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyDeviceConfig))
            new OpticalSwitchWindow { Owner = this }.ShowDialog();
    }

    private void BtnUvMachine_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyDeviceConfig))
            new UvMachineWindow { Owner = this }.ShowDialog();
    }

    private void BtnCouplingPositions_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyProcessConfig))
            new CouplingPositionWindow { Owner = this }.ShowDialog();
    }

    private void BtnPressureLoops_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyProcessConfig))
            new PressureLoopWindow { Owner = this }.ShowDialog();
    }

    private void BtnParallelAlign_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyProcessConfig))
            new ParallelAlignWindow { Owner = this }.ShowDialog();
    }

    private void BtnBeamSpot_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyProcessConfig))
            new BeamSpotWindow { Owner = this }.ShowDialog();
    }

    private void BtnBeamSpotXy_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyProcessConfig))
            new BeamSpotXyWindow { Owner = this }.ShowDialog();
    }

    private void BtnAutoCouple_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.StartTest))
            new AutoCoupleWindow { Owner = this }.ShowDialog();
    }

    private void BtnCoupleStudy_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ManualMotion))
            new CoupleStudyWindow { Owner = this }.ShowDialog();
    }

    private void BtnInitialSpot_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.StartTest))
            new InitialSpotWindow { Owner = this }.ShowDialog();
    }

    private void BtnBeamSpotFind_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyProcessConfig))
            new BeamSpotFindWindow { Owner = this }.ShowDialog();
    }

    private void BtnOpticalAngle_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyProcessConfig))
            new OpticalAngleWindow { Owner = this }.ShowDialog();
    }

    private void BtnGripper_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyDeviceConfig))
            new GripperWindow { Owner = this }.ShowDialog();
    }

    private void BtnSensorSettings_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyDeviceConfig))
            new SensorSettingsWindow { Owner = this }.ShowDialog();
    }

    private void BtnCouplingFlows_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyProcessConfig))
            new CouplingFlowWindow { Owner = this }.ShowDialog();
    }

    private void OnUvMachineChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        try
        {
            Dispatcher.BeginInvoke(new Action(UpdateUvMachineStatus));
        }
        catch
        {
            // ignore
        }
    }

    private void UpdateUvMachineStatus()
    {
        if (UvMachineStatusText is null)
            return;

        var service = UvMachineHub.Service;
        if (service.IsConnected)
        {
            UvMachineStatusText.Text = $"{service.PortName} · {service.Protocol} · 通道 {service.Channel}" +
                                       (service.IsOn ? " · 点亮中" : "");
            UvMachineStatusText.Foreground = service.IsOn
                ? System.Windows.Media.Brushes.OrangeRed
                : (TryFindResource("SuccessBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Green);
        }
        else
        {
            UvMachineStatusText.Text = "未连接";
            UvMachineStatusText.Foreground =
                TryFindResource("TextSecondaryBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Gray;
        }
    }

    private void OnOpticalSwitchChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        try
        {
            Dispatcher.BeginInvoke(new Action(UpdateOpticalSwitchStatus));
        }
        catch
        {
            // ignore
        }
    }

    private void UpdateOpticalSwitchStatus()
    {
        if (OpticalSwitchStatusText is null)
            return;

        var service = OpticalSwitchHub.Service;
        OpticalSwitchStatusText.Text = service.IsConnected
            ? $"{service.PortName} · {service.Protocol}" +
              (service.CurrentChannel > 0 ? $" · 通道 {service.CurrentChannel}" : "")
            : "未连接";
        OpticalSwitchStatusText.Foreground = service.IsConnected
            ? (TryFindResource("SuccessBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Green)
            : (TryFindResource("TextSecondaryBrush") as System.Windows.Media.Brush ?? System.Windows.Media.Brushes.Gray);
    }

    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.IsRepeat || e.Handled)
            return;

        // 在输入框里按快捷键不应切换光开关
        if (Keyboard.FocusedElement is TextBoxBase or PasswordBox)
            return;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var settings = OpticalSwitchHub.Settings;
        for (var channel = 1; channel <= Math.Min(8, settings.ChannelCount); channel++)
        {
            if (!OpticalSwitchHotkey.Matches(settings.Hotkeys[channel - 1], Keyboard.Modifiers, key))
                continue;

            e.Handled = true;
            if (!OpticalSwitchHub.Service.IsConnected)
            {
                UpdateOpticalSwitchStatus();
                return;
            }

            try
            {
                await OpticalSwitchHub.Service.SwitchChannelAsync(channel);
                var updated = OpticalSwitchHub.Settings.Clone();
                updated.LastChannel = channel;
                OpticalSwitchHub.UpdateSettings(updated);
            }
            catch (Exception ex)
            {
                OpticalSwitchLog.Write($"快捷键切换通道 {channel} 失败：{ex.Message}");
            }

            UpdateOpticalSwitchStatus();
            return;
        }
    }

    private void BtnUserManagement_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ManageUsers))
            new UserManagementWindow { Owner = this }.ShowDialog();
    }

    private void BtnMotorSettings_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyDeviceConfig))
            new MotorSettingsWindow { Owner = this }.ShowDialog();
    }

    private void BtnIoPanel_Click(object sender, RoutedEventArgs e)
    {
        if (EnsurePermission(AppPermission.ModifyDeviceConfig))
            new IoPanelWindow { Owner = this }.ShowDialog();
    }

    // ---- 轴点动：按下连续走，松开缓停 ----
    private void AxisJogDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is AxisControlViewModel vm
            && int.TryParse(fe.Tag?.ToString(), out var dir))
        {
            vm.BeginJog(dir);
        }
    }

    private void AxisJogUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is AxisControlViewModel vm)
        {
            // 只有在按钮上松开才算“单击走一个步距”；在按钮外松开只当取消
            vm.EndJog(completed: fe.IsMouseOver);
        }
    }

    /// <summary>
    /// 鼠标移出按钮时停止（防止按住后拖出按钮一直走）。
    /// completed=false：不补一个步距，避免“鼠标只是划过按钮”也触发相对运动。
    /// </summary>
    private void AxisJogLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (sender is FrameworkElement fe && fe.DataContext is AxisControlViewModel vm)
        {
            vm.EndJog(completed: false);
        }
    }
}
