using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AwgWpf.Beam;
using AwgWpf.Motor;
using AwgWpf.Motion;
using AwgWpf.OpticalSwitch;
using AwgWpf.Services;
using AwgWpf.Uv;
using AwgWpf.ViewModels;
using AwgWpf.Views;

namespace AwgWpf;

/// <summary>
/// 初始化界面：显示乐创运动控制卡初始化信息，选择索雷博 BP209，用户选择继续进入主界面或退出程序。
/// </summary>
public partial class InitWindow : Window
{
    private readonly InitViewModel _viewModel;
    private bool _beamAutoConnecting;
    private bool _opticalAutoConnecting;
    private bool _loadingOpticalUi;
    private bool _uvAutoConnecting;
    private bool _loadingUvUi;

    public InitWindow(IMotionCardService motionCard)
    {
        InitializeComponent();

        // 工控机可能是 768 高或 125% 缩放；限制在可用工作区内，保证底部“继续进入主界面”可见。
        MaxHeight = Math.Max(560, SystemParameters.WorkArea.Height - 24);
        MinHeight = Math.Min(MinHeight, MaxHeight);
        if (Height > MaxHeight)
            Height = MaxHeight;

        _viewModel = new InitViewModel(motionCard);
        DataContext = _viewModel;

        BeamProfilerHub.Service.ConnectionChanged += OnBeamConnectionChanged;
        OpticalSwitchHub.Service.ConnectionChanged += OnOpticalConnectionChanged;
        OpticalSwitchHub.Service.ChannelChanged += OnOpticalConnectionChanged;
        UvMachineHub.Service.ConnectionChanged += OnUvConnectionChanged;
        UvMachineHub.Service.StateChanged += OnUvConnectionChanged;
        Closed += (_, _) =>
        {
            BeamProfilerHub.Service.ConnectionChanged -= OnBeamConnectionChanged;
            OpticalSwitchHub.Service.ConnectionChanged -= OnOpticalConnectionChanged;
            OpticalSwitchHub.Service.ChannelChanged -= OnOpticalConnectionChanged;
            UvMachineHub.Service.ConnectionChanged -= OnUvConnectionChanged;
            UvMachineHub.Service.StateChanged -= OnUvConnectionChanged;
        };

        InitOpticalUi();
        InitUvUi();

        Loaded += async (_, _) =>
        {
            await _viewModel.RunAsync();

            AppendMotorConfigReport();
            RefreshBeamStatus();
            RefreshOpticalStatus();
            RefreshUvStatus();
            BtnContinue.Focus();

            if (_viewModel.Log.Count > 0)
                LogList.ScrollIntoView(_viewModel.Log[^1]);

            if (TryFindResource(_viewModel.Success ? "SuccessBrush" : "WarningBrush") is Brush brush)
                ResultBlock.Foreground = brush;

            // 不阻塞“继续进入主界面”；BP209/光开关/UV 机连接失败只影响对应功能
            await TryAutoConnectBeamAsync();
            await TryAutoConnectOpticalAsync();
            await TryAutoConnectUvAsync();
        };
    }

    /// <summary>读取并校验 Motor.ini 的轴映射，把结果写入初始化日志（S1 配置层验证）。</summary>
    private void AppendMotorConfigReport()
    {
        try
        {
            var store = new MotorConfigStore(MotorConfigStore.DefaultPath);
            var axes = store.Load();
            var report = MotorConfigValidator.Validate(axes);

            // 通知全局运动服务：卡是否就绪 + 载入轴配置（供主界面轴控真实下发命令）
            MotionHub.Initialize(_viewModel.Success);

            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] 读取轴配置：{store.Path}");
            foreach (var line in report.Lines)
                _viewModel.Log.Add("        " + line);

            foreach (var warning in report.Warnings)
                _viewModel.Log.Add($"[警告] {warning}");
            foreach (var error in report.Errors)
                _viewModel.Log.Add($"[错误] {error}");

            _viewModel.Log.Add(report.HasError
                ? "轴配置存在错误，需在马达设置中修正后再运动。"
                : "轴配置校验通过。");
        }
        catch (Exception ex)
        {
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] 读取轴配置失败：{ex.GetType().Name} - {ex.Message}");
        }
    }

    private async Task TryAutoConnectBeamAsync()
    {
        var settings = BeamProfilerHub.Settings;
        if (!settings.AutoConnect
            || string.IsNullOrWhiteSpace(settings.Resource)
            || BeamProfilerHub.Service.IsConnected)
        {
            return;
        }

        _beamAutoConnecting = true;
        RefreshBeamStatus();
        try
        {
            var info = await BeamProfilerHub.Service.ConnectAsync(settings.Resource);
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] BP209 已连接：{info.DisplayName}（{info.DriverVersion}）");
        }
        catch (Exception ex)
        {
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] BP209 未连接：{ex.Message}");
        }
        finally
        {
            _beamAutoConnecting = false;
            RefreshBeamStatus();
        }
    }

    private void OnBeamConnectionChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        try
        {
            Dispatcher.BeginInvoke(new Action(RefreshBeamStatus));
        }
        catch
        {
            // 窗口关闭 / Dispatcher 退出时忽略
        }
    }

    private void RefreshBeamStatus()
    {
        if (BeamStatusText is null)
            return;

        var service = BeamProfilerHub.Service;
        var info = service.DeviceInfo;
        var connected = service.IsConnected;

        if (connected)
        {
            BeamStatusText.Text = string.IsNullOrWhiteSpace(info?.DisplayName)
                ? "已连接 BP209"
                : $"已连接：{info!.DisplayName}";
            BeamDot.Fill = TryFindResource("SuccessBrush") as Brush ?? Brushes.LimeGreen;
            BtnSelectBeam.Content = "更换 BP209...";
        }
        else if (_beamAutoConnecting)
        {
            BeamStatusText.Text = "正在自动连接 BP209…";
            BeamDot.Fill = TryFindResource("WarningBrush") as Brush ?? Brushes.Orange;
            BtnSelectBeam.Content = "选择 BP209...";
        }
        else
        {
            BeamStatusText.Text = "未连接（可选，主界面也可连接）";
            BeamDot.Fill = new SolidColorBrush(Color.FromRgb(0xA0, 0xAE, 0xC0));
            BtnSelectBeam.Content = "选择 BP209...";
        }

        BeamStatusText.ToolTip = BeamStatusText.Text;
        BtnDisconnectBeam.IsEnabled = connected;
    }

    private void BtnSelectBeam_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new BeamDeviceWindow { Owner = this };
        dialog.ShowDialog();
        RefreshBeamStatus();

        if (BeamProfilerHub.Service.IsConnected)
        {
            var info = BeamProfilerHub.Service.DeviceInfo;
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] 已选择 BP209：{info?.DisplayName}");
        }
    }

    private async void BtnDisconnectBeam_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await BeamProfilerHub.Service.DisconnectAsync();
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] BP209 已断开");
        }
        catch (Exception ex)
        {
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] 断开 BP209 失败：{ex.Message}");
        }
        finally
        {
            RefreshBeamStatus();
        }
    }

    // ---------------- 光开关 ----------------

    private void InitOpticalUi()
    {
        _loadingOpticalUi = true;
        try
        {
            OpticalProtocolCombo.Items.Clear();
            foreach (var protocol in OpticalSwitchProtocols.All)
                OpticalProtocolCombo.Items.Add(protocol);

            var settings = OpticalSwitchHub.Settings;
            OpticalProtocolCombo.SelectedItem = settings.Protocol;
            if (OpticalProtocolCombo.SelectedIndex < 0)
                OpticalProtocolCombo.SelectedIndex = 0;
            OpticalAutoConnectCheck.IsChecked = settings.AutoConnect;
            RefreshOpticalPorts(settings.PortName);
        }
        finally
        {
            _loadingOpticalUi = false;
        }
    }

    private void RefreshOpticalPorts(string? preferred = null)
    {
        if (OpticalPortCombo is null)
            return;

        var current = preferred ?? OpticalPortCombo.SelectedItem as string ?? OpticalSwitchHub.Settings.PortName;
        var ports = OpticalSwitchService.GetPorts().ToList();
        if (!string.IsNullOrWhiteSpace(current) && !ports.Contains(current, StringComparer.OrdinalIgnoreCase))
            ports.Insert(0, current);

        OpticalPortCombo.Items.Clear();
        foreach (var port in ports)
            OpticalPortCombo.Items.Add(port);

        if (!string.IsNullOrWhiteSpace(current) && ports.Contains(current, StringComparer.OrdinalIgnoreCase))
            OpticalPortCombo.SelectedItem = ports.First(p => string.Equals(p, current, StringComparison.OrdinalIgnoreCase));
        else if (OpticalPortCombo.Items.Count > 0)
            OpticalPortCombo.SelectedIndex = 0;
    }

    private void OpticalPortCombo_DropDownOpened(object sender, EventArgs e)
    {
        var selected = OpticalPortCombo.SelectedItem as string;
        RefreshOpticalPorts(selected);
    }

    private void BtnRefreshOpticalPorts_Click(object sender, RoutedEventArgs e)
    {
        RefreshOpticalPorts(OpticalPortCombo.SelectedItem as string);
        _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] 光开关串口：{string.Join(", ", OpticalSwitchService.GetPorts())}");
    }

    private async void BtnOpticalConnect_Click(object sender, RoutedEventArgs e)
    {
        var port = OpticalPortCombo.SelectedItem as string ?? OpticalPortCombo.Text;
        var protocol = OpticalProtocolCombo.SelectedItem as string ?? OpticalProtocolCombo.Text;
        if (string.IsNullOrWhiteSpace(port))
        {
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] 光开关连接失败：请选择串口");
            return;
        }

        try
        {
            BtnOpticalConnect.IsEnabled = false;
            var settings = OpticalSwitchHub.Settings.Clone();
            settings.PortName = port.Trim();
            settings.Protocol = OpticalSwitchProtocols.Normalize(protocol);
            settings.AutoConnect = OpticalAutoConnectCheck.IsChecked == true;
            settings.ChannelCount = OpticalSwitchProtocols.DefaultChannelCount(settings.Protocol);
            settings.LastChannel = Math.Clamp(settings.LastChannel, 1, settings.ChannelCount);

            await OpticalSwitchHub.Service.ConnectAsync(settings);
            if (settings.LastChannel >= 1)
            {
                try
                {
                    await OpticalSwitchHub.Service.SwitchChannelAsync(settings.LastChannel);
                }
                catch
                {
                    // 连接成功但恢复上次通道失败不影响连接
                }
            }

            OpticalSwitchHub.UpdateSettings(settings);
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] 光开关已连接：{settings.PortName}（{settings.Protocol}）");
        }
        catch (Exception ex)
        {
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] 光开关连接失败：{ex.Message}");
        }
        finally
        {
            RefreshOpticalStatus();
        }
    }

    private async void BtnOpticalDisconnect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await OpticalSwitchHub.Service.DisconnectAsync();
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] 光开关已断开");
        }
        catch (Exception ex)
        {
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] 断开光开关失败：{ex.Message}");
        }
        finally
        {
            RefreshOpticalStatus();
        }
    }

    private void OpticalAutoConnectCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingOpticalUi)
            return;

        var settings = OpticalSwitchHub.Settings.Clone();
        settings.AutoConnect = OpticalAutoConnectCheck.IsChecked == true;
        if (OpticalPortCombo.SelectedItem is string port)
            settings.PortName = port;
        if (OpticalProtocolCombo.SelectedItem is string protocol)
            settings.Protocol = OpticalSwitchProtocols.Normalize(protocol);
        OpticalSwitchHub.UpdateSettings(settings);
    }

    private void OpticalSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingOpticalUi)
            return;

        var settings = OpticalSwitchHub.Settings.Clone();
        if (OpticalPortCombo.SelectedItem is string port)
            settings.PortName = port;
        if (OpticalProtocolCombo.SelectedItem is string protocol)
            settings.Protocol = OpticalSwitchProtocols.Normalize(protocol);
        settings.AutoConnect = OpticalAutoConnectCheck.IsChecked == true;
        OpticalSwitchHub.UpdateSettings(settings);
    }

    private async Task TryAutoConnectOpticalAsync()
    {
        var settings = OpticalSwitchHub.Settings;
        if (!settings.AutoConnect
            || string.IsNullOrWhiteSpace(settings.PortName)
            || OpticalSwitchHub.Service.IsConnected)
        {
            return;
        }

        _opticalAutoConnecting = true;
        RefreshOpticalStatus();
        try
        {
            await OpticalSwitchHub.Service.ConnectAsync(settings);
            if (settings.LastChannel >= 1)
                await OpticalSwitchHub.Service.SwitchChannelAsync(settings.LastChannel);
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] 光开关已自动连接：{settings.PortName}（{settings.Protocol}）");
        }
        catch (Exception ex)
        {
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] 光开关自动连接失败：{ex.Message}");
        }
        finally
        {
            _opticalAutoConnecting = false;
            RefreshOpticalStatus();
        }
    }

    private void OnOpticalConnectionChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        try
        {
            Dispatcher.BeginInvoke(new Action(RefreshOpticalStatus));
        }
        catch
        {
            // ignore
        }
    }

    private void RefreshOpticalStatus()
    {
        if (OpticalStatusText is null)
            return;

        var service = OpticalSwitchHub.Service;
        if (service.IsConnected)
        {
            var channel = service.CurrentChannel > 0 ? $" · 通道 {service.CurrentChannel}" : "";
            OpticalStatusText.Text = $"已连接 {service.PortName}（{service.Protocol}{channel}）";
            OpticalDot.Fill = TryFindResource("SuccessBrush") as Brush ?? Brushes.LimeGreen;
            BtnOpticalConnect.IsEnabled = false;
            BtnOpticalDisconnect.IsEnabled = true;
        }
        else if (_opticalAutoConnecting)
        {
            OpticalStatusText.Text = "正在自动连接光开关…";
            OpticalDot.Fill = TryFindResource("WarningBrush") as Brush ?? Brushes.Orange;
            BtnOpticalConnect.IsEnabled = false;
            BtnOpticalDisconnect.IsEnabled = false;
        }
        else
        {
            OpticalStatusText.Text = "未连接（可选）";
            OpticalDot.Fill = new SolidColorBrush(Color.FromRgb(0xA0, 0xAE, 0xC0));
            BtnOpticalConnect.IsEnabled = true;
            BtnOpticalDisconnect.IsEnabled = false;
        }

        OpticalStatusText.ToolTip = OpticalStatusText.Text;
    }

    // ---------------- UV 机 ----------------

    private void InitUvUi()
    {
        _loadingUvUi = true;
        try
        {
            UvProtocolCombo.Items.Clear();
            foreach (var protocol in UvProtocols.All)
                UvProtocolCombo.Items.Add(protocol);

            var settings = UvMachineHub.Settings;
            UvProtocolCombo.SelectedItem = settings.Protocol;
            if (UvProtocolCombo.SelectedIndex < 0)
                UvProtocolCombo.SelectedIndex = 0;
            UvAutoConnectCheck.IsChecked = settings.AutoConnect;
            RefreshUvPorts(settings.PortName);
        }
        finally
        {
            _loadingUvUi = false;
        }
    }

    private void RefreshUvPorts(string? preferred = null)
    {
        if (UvPortCombo is null)
            return;

        var current = preferred ?? UvPortCombo.SelectedItem as string ?? UvMachineHub.Settings.PortName;
        var ports = UvMachineService.GetPorts().ToList();
        if (!string.IsNullOrWhiteSpace(current) && !ports.Contains(current, StringComparer.OrdinalIgnoreCase))
            ports.Insert(0, current);

        UvPortCombo.Items.Clear();
        foreach (var port in ports)
            UvPortCombo.Items.Add(port);

        if (!string.IsNullOrWhiteSpace(current) && ports.Contains(current, StringComparer.OrdinalIgnoreCase))
            UvPortCombo.SelectedItem = ports.First(p => string.Equals(p, current, StringComparison.OrdinalIgnoreCase));
        else if (UvPortCombo.Items.Count > 0)
            UvPortCombo.SelectedIndex = 0;
    }

    private void UvPortCombo_DropDownOpened(object sender, EventArgs e)
        => RefreshUvPorts(UvPortCombo.SelectedItem as string);

    private void BtnRefreshUvPorts_Click(object sender, RoutedEventArgs e)
    {
        RefreshUvPorts(UvPortCombo.SelectedItem as string);
        _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] UV 机串口：{string.Join(", ", UvMachineService.GetPorts())}");
    }

    private async void BtnUvConnect_Click(object sender, RoutedEventArgs e)
    {
        var port = UvPortCombo.SelectedItem as string ?? UvPortCombo.Text;
        var protocol = UvProtocolCombo.SelectedItem as string ?? UvProtocolCombo.Text;
        if (string.IsNullOrWhiteSpace(port))
        {
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] UV 机连接失败：请选择串口");
            return;
        }

        try
        {
            BtnUvConnect.IsEnabled = false;
            var settings = UvMachineHub.Settings.Clone();
            settings.PortName = port.Trim();
            settings.Protocol = UvProtocols.Normalize(protocol);
            settings.AutoConnect = UvAutoConnectCheck.IsChecked == true;

            // 连接只打开串口，不会自动点亮 UV
            await UvMachineHub.Service.ConnectAsync(settings);
            UvMachineHub.UpdateSettings(settings);
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] UV 机已连接：{settings.PortName}（{settings.Protocol}），未点亮");
        }
        catch (Exception ex)
        {
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] UV 机连接失败：{ex.Message}");
        }
        finally
        {
            RefreshUvStatus();
        }
    }

    private async void BtnUvDisconnect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await UvMachineHub.Service.DisconnectAsync();
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] UV 机已断开");
        }
        catch (Exception ex)
        {
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] 断开 UV 机失败：{ex.Message}");
        }
        finally
        {
            RefreshUvStatus();
        }
    }

    private void UvAutoConnectCheck_Changed(object sender, RoutedEventArgs e)
    {
        if (_loadingUvUi)
            return;

        var settings = UvMachineHub.Settings.Clone();
        settings.AutoConnect = UvAutoConnectCheck.IsChecked == true;
        if (UvPortCombo.SelectedItem is string port)
            settings.PortName = port;
        if (UvProtocolCombo.SelectedItem is string protocol)
            settings.Protocol = UvProtocols.Normalize(protocol);
        UvMachineHub.UpdateSettings(settings);
    }

    private void UvSelection_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loadingUvUi)
            return;

        var settings = UvMachineHub.Settings.Clone();
        if (UvPortCombo.SelectedItem is string port)
            settings.PortName = port;
        if (UvProtocolCombo.SelectedItem is string protocol)
            settings.Protocol = UvProtocols.Normalize(protocol);
        settings.AutoConnect = UvAutoConnectCheck.IsChecked == true;
        UvMachineHub.UpdateSettings(settings);
    }

    private async Task TryAutoConnectUvAsync()
    {
        var settings = UvMachineHub.Settings;
        if (!settings.AutoConnect
            || string.IsNullOrWhiteSpace(settings.PortName)
            || UvMachineHub.Service.IsConnected)
        {
            return;
        }

        _uvAutoConnecting = true;
        RefreshUvStatus();
        try
        {
            await UvMachineHub.Service.ConnectAsync(settings);
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] UV 机已自动连接：{settings.PortName}（{settings.Protocol}），未点亮");
        }
        catch (Exception ex)
        {
            _viewModel.Log.Add($"[{DateTime.Now:HH:mm:ss}] UV 机自动连接失败：{ex.Message}");
        }
        finally
        {
            _uvAutoConnecting = false;
            RefreshUvStatus();
        }
    }

    private void OnUvConnectionChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        try
        {
            Dispatcher.BeginInvoke(new Action(RefreshUvStatus));
        }
        catch
        {
            // ignore
        }
    }

    private void RefreshUvStatus()
    {
        if (UvStatusText is null)
            return;

        var service = UvMachineHub.Service;
        if (service.IsConnected)
        {
            var state = service.IsOn ? " · 点亮中" : "";
            UvStatusText.Text = $"已连接 {service.PortName}（{service.Protocol} · 通道 {service.Channel}{state}）";
            UvDot.Fill = service.IsOn
                ? Brushes.OrangeRed
                : TryFindResource("SuccessBrush") as Brush ?? Brushes.LimeGreen;
            BtnUvConnect.IsEnabled = false;
            BtnUvDisconnect.IsEnabled = true;
        }
        else if (_uvAutoConnecting)
        {
            UvStatusText.Text = "正在自动连接 UV 机…";
            UvDot.Fill = TryFindResource("WarningBrush") as Brush ?? Brushes.Orange;
            BtnUvConnect.IsEnabled = false;
            BtnUvDisconnect.IsEnabled = false;
        }
        else
        {
            UvStatusText.Text = "未连接（可选）";
            UvDot.Fill = new SolidColorBrush(Color.FromRgb(0xA0, 0xAE, 0xC0));
            BtnUvConnect.IsEnabled = true;
            BtnUvDisconnect.IsEnabled = false;
        }

        UvStatusText.ToolTip = UvStatusText.Text;
    }

    private void BtnContinue_Click(object sender, RoutedEventArgs e) => DialogResult = true;


    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // 焦点可能落在 BP209 选择按钮上；统一让 Enter 执行主操作“继续进入主界面”
        if (e.Key == Key.Enter && _viewModel.CanContinue)
        {
            e.Handled = true;
            DialogResult = true;
        }
    }

    private void BtnExit_Click(object sender, RoutedEventArgs e) => DialogResult = false;
}
