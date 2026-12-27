using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using System.ComponentModel;
using AwgWpf.Uv;

namespace AwgWpf.Views;

/// UV 机设置/控制窗口：配置串口、协议、通道、功率与点亮时间。
public partial class UvMachineWindow : Window
{
    private readonly UvMachineSettings _settings;
    private readonly DispatcherTimer _timer;
    private DateTime _timerDeadline;
    private bool _loading;
    private bool _busy;
    private CancellationTokenSource? _timedCts;
    private Task? _timedTask;
    private bool _closeAfterTimedStop;

    /// 构造窗口并初始化组件。
    public UvMachineWindow()
    {
        InitializeComponent();

        _settings = UvMachineHub.Settings.Clone();
        DataContext = this;

        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _timer.Tick += Timer_Tick;

        UvMachineHub.Service.ConnectionChanged += OnServiceChanged;
        UvMachineHub.Service.StateChanged += OnServiceChanged;
        Closed += (_, _) =>
        {
            _timer.Stop();
            UvMachineHub.Service.ConnectionChanged -= OnServiceChanged;
            UvMachineHub.Service.StateChanged -= OnServiceChanged;
        };
        Closing += Window_Closing;

        LoadProtocols();
        LoadChannels();
        RefreshPorts(_settings.PortName);
        AutoConnectCheck.IsChecked = _settings.AutoConnect;
        PowerBox.Text = _settings.Power.ToString("0.###", CultureInfo.CurrentCulture);
        TimeBox.Text = _settings.TimeSeconds.ToString(CultureInfo.CurrentCulture);
        UpdateStatus();
    }

    /// UV 机配置文件路径（界面显示用）。
    public string ConfigPath => UvMachineHub.ConfigPath;

    private void LoadProtocols()
    {
        _loading = true;
        try
        {
            ProtocolCombo.Items.Clear();
            foreach (var protocol in UvProtocols.All)
                ProtocolCombo.Items.Add(protocol);
            ProtocolCombo.SelectedItem = UvProtocols.Normalize(_settings.Protocol);
        }
        finally
        {
            _loading = false;
        }
    }

    private void LoadChannels()
    {
        _loading = true;
        try
        {
            ChannelCombo.Items.Clear();
            for (var channel = 1; channel <= 8; channel++)
                ChannelCombo.Items.Add($"通道 {channel}");
            ChannelCombo.SelectedIndex = Math.Clamp(_settings.Channel, 1, 8) - 1;
        }
        finally
        {
            _loading = false;
        }
    }

    private void RefreshPorts(string? preferred = null)
    {
        var current = preferred ?? PortCombo.SelectedItem as string ?? _settings.PortName;
        var ports = UvMachineService.GetPorts().ToList();
        if (!string.IsNullOrWhiteSpace(current) && !ports.Contains(current, StringComparer.OrdinalIgnoreCase))
            ports.Insert(0, current);

        PortCombo.Items.Clear();
        foreach (var port in ports)
            PortCombo.Items.Add(port);
        if (!string.IsNullOrWhiteSpace(current) && ports.Contains(current, StringComparer.OrdinalIgnoreCase))
            PortCombo.SelectedItem = ports.First(p => string.Equals(p, current, StringComparison.OrdinalIgnoreCase));
        else if (PortCombo.Items.Count > 0)
            PortCombo.SelectedIndex = 0;
    }

    private void PortCombo_DropDownOpened(object? sender, EventArgs e)
        => RefreshPorts(PortCombo.SelectedItem as string);

    private void BtnRefreshPorts_Click(object sender, RoutedEventArgs e)
        => RefreshPorts(PortCombo.SelectedItem as string);

    private void ProtocolCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ProtocolCombo.SelectedItem is not string protocol)
            return;

        _settings.Protocol = UvProtocols.Normalize(protocol);
        if (UvMachineHub.Service.IsConnected)
        {
            // 已连接时切换协议需重连生效
            ActionHint.Text = $"协议已改为 {_settings.Protocol}，请断开后重新连接使其生效。";
        }
    }

    private void ChannelCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_loading || ChannelCombo.SelectedIndex < 0)
            return;

        _settings.Channel = ChannelCombo.SelectedIndex + 1;
        UvMachineHub.Service.UpdateChannel(_settings.Channel);
        if (UvMachineHub.Service.IsConnected)
            ActionHint.Text = $"通道已切换到 {_settings.Channel}（下次点亮生效）。";
    }

    private void AutoConnectCheck_Changed(object sender, RoutedEventArgs e)
    {
        _settings.AutoConnect = AutoConnectCheck.IsChecked == true;
    }

    private void BtnConnect_Click(object sender, RoutedEventArgs e)
    {
        _ = ConnectAsync();
    }

    private async Task ConnectAsync()
    {
        if (_busy)
            return;

        var port = PortCombo.SelectedItem as string ?? PortCombo.Text;
        if (string.IsNullOrWhiteSpace(port))
        {
            StatusText.Text = "请选择 UV 机串口。";
            return;
        }

        _settings.PortName = port.Trim();
        _settings.Protocol = UvProtocols.Normalize(ProtocolCombo.SelectedItem as string);
        _settings.AutoConnect = AutoConnectCheck.IsChecked == true;
        _settings.Channel = Math.Clamp(ChannelCombo.SelectedIndex + 1, 1, 8);

        try
        {
            BtnConnect.IsEnabled = false;
            ActionHint.Text = "正在连接 UV 机…";
            await UvMachineHub.Service.ConnectAsync(_settings);
            UvMachineHub.UpdateSettings(_settings);
            ActionHint.Text = "已连接（不会自动点亮，请手动点击「点亮」）。";
        }
        catch (Exception ex)
        {
            ActionHint.Text = ex.Message;
            StatusText.Text = ex.Message;
            StatusDot.Fill = Brushes.OrangeRed;
        }
        finally
        {
            if (!UvMachineHub.Service.IsConnected)
                BtnConnect.IsEnabled = true;
            UpdateStatus();
        }
    }

    private async void BtnDisconnect_Click(object sender, RoutedEventArgs e)
    {
        if (_busy && _timedTask is null)
            return;

        StopTimer();
        try
        {
            try
            {
                await StopTimedOperationAsync(turnOff: true);
            }
            catch (Exception ex)
            {
                ActionHint.Text = $"计时停止时熄灯失败：{ex.Message}";
                UvMachineLog.Write($"断开前熄灯失败：{ex.GetType().Name} - {ex.Message}");
            }
            await UvMachineHub.Service.DisconnectAsync();
            ActionHint.Text = "已断开 UV 机。";
        }
        catch (Exception ex)
        {
            ActionHint.Text = ex.Message;
        }
        UpdateStatus();
    }

    private async void BtnOn_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        StopTimer();
        await StopTimedOperationAsync(turnOff: false);
        await RunGuarded(() => UvMachineHub.Service.SetStateAsync(true), "已点亮。");
    }

    private async void BtnOff_Click(object sender, RoutedEventArgs e)
    {
        if (_busy && _timedTask is null)
            return;

        StopTimer();
        await StopTimedOperationAsync(turnOff: false);
        await RunGuarded(() => UvMachineHub.Service.SetStateAsync(false), "已熄灭。");
    }

    private async void BtnTimed_Click(object sender, RoutedEventArgs e)
    {
        if (_busy)
            return;

        if (!TryReadTime(out var seconds))
            return;

        var service = UvMachineHub.Service;
        if (!service.IsConnected)
        {
            ActionHint.Text = "UV 机未连接，请先连接串口。";
            return;
        }

        _settings.TimeSeconds = seconds;
        UvMachineHub.UpdateSettings(_settings);

        var cts = new CancellationTokenSource();
        _timedCts = cts;
        _busy = true;
        _timerDeadline = DateTime.Now.AddSeconds(seconds);
        _timer.Start();
        UpdateTimerText();
        ActionHint.Text = service.Protocol is UvProtocols.Generic or UvProtocols.UsbGeneric
            ? $"当前协议（{service.Protocol}）为脉冲触发，等同于发送一次触发（{seconds} 秒后复位状态显示）。"
            : $"已按 {seconds} 秒点亮，到时自动熄灭。";

        var timedTask = service.TurnOnForAsync(seconds, cts.Token);
        _timedTask = timedTask;
        UpdateStatus();
        try
        {
            await timedTask;
        }
        catch (OperationCanceledException)
        {
            // 手动熄灭、断开或关闭窗口时取消计时。
        }
        catch (Exception ex)
        {
            ActionHint.Text = ex.Message;
            UvMachineLog.Write($"计时点亮失败：{ex.GetType().Name} - {ex.Message}");
        }
        finally
        {
            if (ReferenceEquals(_timedTask, timedTask))
            {
                _timedTask = null;
                _timedCts?.Dispose();
                _timedCts = null;
                _busy = false;
            }
            StopTimer();
            UpdateStatus();
        }
    }

    private void Post(Action action)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        try
        {
            Dispatcher.BeginInvoke(action);
        }
        catch
        {
            // 窗口已关闭
        }
    }

    private async Task RunGuarded(Func<Task> action, string successText)
    {
        try
        {
            _busy = true;
            BtnOn.IsEnabled = false;
            BtnOff.IsEnabled = false;
            BtnTimed.IsEnabled = false;
            await action();
            ActionHint.Text = successText;
        }
        catch (Exception ex)
        {
            ActionHint.Text = ex.Message;
        }
        finally
        {
            _busy = false;
            UpdateStatus();
        }
    }

    private bool TryReadTime(out int seconds)
    {
        seconds = 0;
        if (!int.TryParse(TimeBox.Text?.Trim(), out var value) || value < 1 || value > 3600)
        {
            ActionHint.Text = "点亮时间需为 1~3600 之间的整数秒。";
            return false;
        }

        seconds = value;
        return true;
    }

    private void StopTimer()
    {
        _timer.Stop();
        TimerText.Text = "";
    }

    private async Task StopTimedOperationAsync(bool turnOff)
    {
        var task = _timedTask;
        if (task is null)
            return;

        _timedCts?.Cancel();
        try
        {
            await task;
        }
        catch (OperationCanceledException)
        {
            // Cancellation is expected when a manual command replaces timed operation.
        }
        catch (Exception ex)
        {
            UvMachineLog.Write($"停止计时任务时出错：{ex.GetType().Name} - {ex.Message}");
        }

        if (turnOff && UvMachineHub.Service.IsConnected)
            await UvMachineHub.Service.SetStateAsync(false);
    }

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_timedTask is null || _closeAfterTimedStop)
            return;

        e.Cancel = true;
        StopTimer();
        try
        {
            await StopTimedOperationAsync(turnOff: true);
        }
        catch (Exception ex)
        {
            UvMachineLog.Write($"关闭 UV 窗口时熄灯失败：{ex.GetType().Name} - {ex.Message}");
        }
        _closeAfterTimedStop = true;
        Close();
    }

    private void Timer_Tick(object? sender, EventArgs e)
    {
        var remaining = _timerDeadline - DateTime.Now;
        if (remaining <= TimeSpan.Zero)
        {
            StopTimer();
            return;
        }

        UpdateTimerText();
    }

    private void UpdateTimerText()
    {
        var remaining = _timerDeadline - DateTime.Now;
        if (remaining < TimeSpan.Zero)
            remaining = TimeSpan.Zero;
        TimerText.Text = $"剩余 {Math.Ceiling(remaining.TotalSeconds):0} 秒";
    }

    private void OnServiceChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        try
        {
            Dispatcher.BeginInvoke(new Action(UpdateStatus));
        }
        catch
        {
            // ignore
        }
    }

    private void UpdateStatus()
    {
        var service = UvMachineHub.Service;
        if (service.IsConnected)
        {
            StatusText.Text = $"已连接 {service.PortName}（{service.Protocol}），通道 {service.Channel}";
            StatusDot.Fill = FindResource("SuccessBrush") as Brush ?? Brushes.LimeGreen;
            BtnConnect.IsEnabled = false;
            BtnDisconnect.IsEnabled = true;
            BtnOn.IsEnabled = !_busy;
            // 计时点亮期间仍允许手动熄灯，以便操作员提前停止。
            BtnOff.IsEnabled = !_busy || _timedTask is not null;
            BtnTimed.IsEnabled = !_busy;
        }
        else
        {
            StatusText.Text = "未连接";
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xA0, 0xAE, 0xC0));
            BtnConnect.IsEnabled = !_busy;
            BtnDisconnect.IsEnabled = false;
            BtnOn.IsEnabled = false;
            BtnOff.IsEnabled = false;
            BtnTimed.IsEnabled = false;
        }

        var pulse = service.Protocol is UvProtocols.Generic or UvProtocols.UsbGeneric;
        if (service.IsOn)
        {
            OnStateText.Text = "点亮中";
            OnDot.Fill = Brushes.OrangeRed;
        }
        else
        {
            OnStateText.Text = service.IsConnected ? (pulse ? "脉冲协议" : "熄灭") : "熄灭";
            OnDot.Fill = new SolidColorBrush(Color.FromRgb(0xA0, 0xAE, 0xC0));
        }
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        _settings.PortName = PortCombo.SelectedItem as string ?? _settings.PortName;
        _settings.Protocol = UvProtocols.Normalize(ProtocolCombo.SelectedItem as string);
        _settings.AutoConnect = AutoConnectCheck.IsChecked == true;
        _settings.Channel = Math.Clamp(ChannelCombo.SelectedIndex + 1, 1, 8);
        if (double.TryParse(PowerBox.Text?.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out var power))
            _settings.Power = Math.Clamp(power, 0, 100);
        if (int.TryParse(TimeBox.Text?.Trim(), out var seconds))
            _settings.TimeSeconds = Math.Clamp(seconds, 1, 3600);

        _settings.Normalize();
        UvMachineHub.UpdateSettings(_settings);
        UvMachineHub.Service.UpdateChannel(_settings.Channel);
        DialogResult = true;
    }
}
