using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AwgWpf.OpticalSwitch;

namespace AwgWpf.Views;

/// 光开关设置/控制窗口：配置串口、协议、通道与快捷键。
public partial class OpticalSwitchWindow : Window
{
    private readonly OpticalSwitchSettings _settings;
    private int _captureChannel;
    private bool _loading;

    /// 构造窗口并初始化组件。
    public OpticalSwitchWindow()
    {
        InitializeComponent();

        _settings = OpticalSwitchHub.Settings.Clone();
        DataContext = this;

        OpticalSwitchHub.Service.ConnectionChanged += OnServiceChanged;
        OpticalSwitchHub.Service.ChannelChanged += OnServiceChanged;
        Closed += (_, _) =>
        {
            OpticalSwitchHub.Service.ConnectionChanged -= OnServiceChanged;
            OpticalSwitchHub.Service.ChannelChanged -= OnServiceChanged;
        };

        LoadProtocols();
        RefreshPorts(_settings.PortName);
        AutoConnectCheck.IsChecked = _settings.AutoConnect;
        RefreshChannelButtons();
        RefreshHotkeyRows();
        UpdateStatus();
    }

    /// 光开关配置文件路径（界面显示用）。
    public string ConfigPath => OpticalSwitchHub.ConfigPath;

    private void LoadProtocols()
    {
        _loading = true;
        try
        {
            ProtocolCombo.Items.Clear();
            foreach (var protocol in OpticalSwitchProtocols.All)
                ProtocolCombo.Items.Add(protocol);
            ProtocolCombo.SelectedItem = OpticalSwitchProtocols.Normalize(_settings.Protocol);
        }
        finally
        {
            _loading = false;
        }
    }

    private void RefreshPorts(string? preferred = null)
    {
        var current = preferred ?? PortCombo.SelectedItem as string ?? _settings.PortName;
        var ports = OpticalSwitchService.GetPorts().ToList();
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

        _settings.Protocol = OpticalSwitchProtocols.Normalize(protocol);
        var count = OpticalSwitchProtocols.DefaultChannelCount(_settings.Protocol);
        if (_settings.ChannelCount != count)
        {
            _settings.ChannelCount = count;
            _settings.LastChannel = Math.Clamp(_settings.LastChannel, 1, count);
            RefreshChannelButtons();
            RefreshHotkeyRows();
        }
    }

    private async void BtnConnect_Click(object sender, RoutedEventArgs e)
    {
        var port = PortCombo.SelectedItem as string ?? PortCombo.Text;
        if (string.IsNullOrWhiteSpace(port))
        {
            StatusText.Text = "请选择光开关串口。";
            return;
        }

        _settings.PortName = port.Trim();
        _settings.Protocol = OpticalSwitchProtocols.Normalize(ProtocolCombo.SelectedItem as string);
        _settings.ChannelCount = OpticalSwitchProtocols.DefaultChannelCount(_settings.Protocol);
        _settings.LastChannel = Math.Clamp(_settings.LastChannel, 1, _settings.ChannelCount);
        _settings.AutoConnect = AutoConnectCheck.IsChecked == true;

        try
        {
            BtnConnect.IsEnabled = false;
            await OpticalSwitchHub.Service.ConnectAsync(_settings);
            if (_settings.LastChannel > 0)
            {
                try
                {
                    await OpticalSwitchHub.Service.SwitchChannelAsync(_settings.LastChannel);
                }
                catch
                {
                    // 恢复通道失败不影响连接
                }
            }
            OpticalSwitchHub.UpdateSettings(_settings);
            RefreshChannelButtons();
            UpdateStatus();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
            StatusDot.Fill = Brushes.OrangeRed;
        }
        finally
        {
            if (!OpticalSwitchHub.Service.IsConnected)
                BtnConnect.IsEnabled = true;
        }
    }

    private async void BtnDisconnect_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await OpticalSwitchHub.Service.DisconnectAsync();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
        UpdateStatus();
    }

    private async void ChannelButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: int channel })
            return;

        if (!OpticalSwitchHub.Service.IsConnected)
        {
            StatusText.Text = "光开关未连接，请先连接串口。";
            return;
        }

        try
        {
            await OpticalSwitchHub.Service.SwitchChannelAsync(channel);
            _settings.LastChannel = channel;
            OpticalSwitchHub.UpdateSettings(_settings);
            RefreshChannelButtons();
            UpdateStatus();
        }
        catch (Exception ex)
        {
            StatusText.Text = ex.Message;
        }
    }

    private void RefreshChannelButtons()
    {
        ChannelPanel.Children.Clear();
        for (var channel = 1; channel <= _settings.ChannelCount; channel++)
        {
            var current = OpticalSwitchHub.Service.IsConnected
                          && OpticalSwitchHub.Service.CurrentChannel == channel;
            var button = new Button
            {
                Content = $"通道 {channel}",
                Tag = channel,
                MinWidth = 86,
                Height = 34,
                Margin = new Thickness(0, 0, 8, 8),
                Padding = new Thickness(10, 4, 10, 4),
                FontSize = 12,
                Cursor = Cursors.Hand,
                Background = current
                    ? new SolidColorBrush(Color.FromRgb(0x2C, 0x52, 0x82))
                    : new SolidColorBrush(Color.FromRgb(0xED, 0xF2, 0xF7)),
                Foreground = current ? Brushes.White : new SolidColorBrush(Color.FromRgb(0x2D, 0x3E, 0x50)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(0xC9, 0xD6, 0xE2)),
                BorderThickness = new Thickness(1)
            };
            button.Click += ChannelButton_Click;
            ChannelPanel.Children.Add(button);
        }
    }

    private void RefreshHotkeyRows()
    {
        HotkeyPanel.Children.Clear();
        for (var channel = 1; channel <= _settings.ChannelCount; channel++)
        {
            var row = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(76) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var label = new TextBlock
            {
                Text = $"通道 {channel}",
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = (Brush)FindResource("TextPrimaryBrush")
            };
            Grid.SetColumn(label, 0);
            row.Children.Add(label);

            var hotkey = new TextBlock
            {
                Text = string.IsNullOrWhiteSpace(_settings.Hotkeys[channel - 1])
                    ? "（未设置）"
                    : _settings.Hotkeys[channel - 1],
                FontSize = 11.5,
                VerticalAlignment = VerticalAlignment.Center,
                Foreground = string.IsNullOrWhiteSpace(_settings.Hotkeys[channel - 1])
                    ? (Brush)FindResource("TextSecondaryBrush")
                    : (Brush)FindResource("AccentBrush"),
                Margin = new Thickness(4, 0, 10, 0)
            };
            Grid.SetColumn(hotkey, 1);
            row.Children.Add(hotkey);

            var capture = new Button
            {
                Content = "录入",
                Tag = channel,
                MinWidth = 58,
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 10.5,
                Cursor = Cursors.Hand
            };
            capture.Click += CaptureButton_Click;
            Grid.SetColumn(capture, 2);
            row.Children.Add(capture);

            var clear = new Button
            {
                Content = "清除",
                Tag = channel,
                MinWidth = 52,
                Padding = new Thickness(8, 3, 8, 3),
                FontSize = 10.5,
                Margin = new Thickness(6, 0, 0, 0),
                Cursor = Cursors.Hand
            };
            clear.Click += ClearButton_Click;
            Grid.SetColumn(clear, 3);
            row.Children.Add(clear);

            HotkeyPanel.Children.Add(row);
        }
    }

    private void CaptureButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: int channel })
            return;

        _captureChannel = channel;
        CaptureHint.Text = $"请按下通道 {channel} 的新快捷键（需包含 Ctrl/Alt/Shift；Esc 取消）";
        Focus();
    }

    private void ClearButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: int channel })
            return;

        _settings.Hotkeys[channel - 1] = "";
        OpticalSwitchHub.UpdateSettings(_settings);
        RefreshHotkeyRows();
        CaptureHint.Text = $"已清除通道 {channel} 的快捷键。";
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_captureChannel <= 0)
            return;

        if (e.Key == Key.Escape)
        {
            _captureChannel = 0;
            CaptureHint.Text = "已取消录入。";
            e.Handled = true;
            return;
        }

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt
            or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin
            or Key.None)
            return;

        var modifiers = Keyboard.Modifiers;
        if (modifiers == ModifierKeys.None)
        {
            CaptureHint.Text = "快捷键至少需要 Ctrl、Alt 或 Shift 中的一个。";
            e.Handled = true;
            return;
        }

        var text = OpticalSwitchHotkey.Format(modifiers, key);
        for (var i = 0; i < _settings.Hotkeys.Length; i++)
        {
            if (i == _captureChannel - 1)
                continue;
            if (string.Equals(_settings.Hotkeys[i], text, StringComparison.OrdinalIgnoreCase))
            {
                CaptureHint.Text = $"快捷键 {text} 已被通道 {i + 1} 使用。";
                e.Handled = true;
                return;
            }
        }

        _settings.Hotkeys[_captureChannel - 1] = text;
        OpticalSwitchHub.UpdateSettings(_settings);
        CaptureHint.Text = $"通道 {_captureChannel} 已设为 {text}。";
        _captureChannel = 0;
        RefreshHotkeyRows();
        e.Handled = true;
    }

    private void OnServiceChanged(object? sender, EventArgs e)
    {
        if (Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished)
            return;

        try
        {
            Dispatcher.BeginInvoke(new Action(() =>
            {
                RefreshChannelButtons();
                UpdateStatus();
            }));
        }
        catch
        {
            // ignore
        }
    }

    private void UpdateStatus()
    {
        var service = OpticalSwitchHub.Service;
        if (service.IsConnected)
        {
            StatusText.Text = $"已连接 {service.PortName}（{service.Protocol}）" +
                              (service.CurrentChannel > 0 ? $"，当前通道 {service.CurrentChannel}" : "");
            StatusDot.Fill = FindResource("SuccessBrush") as Brush ?? Brushes.LimeGreen;
            BtnConnect.IsEnabled = false;
            BtnDisconnect.IsEnabled = true;
        }
        else
        {
            StatusText.Text = "未连接";
            StatusDot.Fill = new SolidColorBrush(Color.FromRgb(0xA0, 0xAE, 0xC0));
            BtnConnect.IsEnabled = true;
            BtnDisconnect.IsEnabled = false;
        }
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        _settings.PortName = PortCombo.SelectedItem as string ?? _settings.PortName;
        _settings.Protocol = OpticalSwitchProtocols.Normalize(ProtocolCombo.SelectedItem as string);
        _settings.ChannelCount = OpticalSwitchProtocols.DefaultChannelCount(_settings.Protocol);
        _settings.LastChannel = Math.Clamp(_settings.LastChannel, 1, _settings.ChannelCount);
        _settings.AutoConnect = AutoConnectCheck.IsChecked == true;
        OpticalSwitchHub.UpdateSettings(_settings);
        DialogResult = true;
    }
}
