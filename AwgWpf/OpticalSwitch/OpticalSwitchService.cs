using System.IO;
using System.IO.Ports;

namespace AwgWpf.OpticalSwitch;

/// 光开关操作异常：串口打开失败、切换失败等对外抛出的错误。
public sealed class OpticalSwitchException : Exception
{
    public OpticalSwitchException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>
/// 串口光开关服务。所有串口读写在同一把锁内执行，UI 通过异步方法调用，避免串口异常卡界面。
/// 协议命令与旧工程 RyPublic.SetOSWCH 一致。
/// </summary>
public sealed class OpticalSwitchService : IDisposable
{
    private readonly object _gate = new();
    private SerialPort? _port;
    private string _protocol = OpticalSwitchProtocols.GuangTai1x4;
    private int _channelCount = 4;
    private int _currentChannel;
    private volatile bool _connected;

    /// 串口是否已连接。
    public bool IsConnected => _connected;

    /// 当前连接的串口名，未连接时为空串。
    public string PortName { get; private set; } = "";

    /// 当前使用的光开关协议。
    public string Protocol => _protocol;

    /// 当前配置的通道数。
    public int ChannelCount => _channelCount;

    /// 当前所在通道（0 表示尚未切换过）。
    public int CurrentChannel => _currentChannel;

    /// 连接状态变化时触发（UI 据此刷新指示灯）。
    public event EventHandler? ConnectionChanged;

    /// 通道切换成功后触发。
    public event EventHandler? ChannelChanged;

    /// 枚举本机可用串口（去重排序），读取失败时返回空数组。
    public static IReadOnlyList<string> GetPorts()
    {
        try
        {
            return SerialPort.GetPortNames()
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// 异步连接光开关（在后台线程执行，避免串口阻塞 UI）。
    public Task ConnectAsync(OpticalSwitchSettings settings, CancellationToken cancellationToken = default)
        => Task.Run(() => ConnectCore(settings), cancellationToken);

    /// 异步断开并释放串口。
    public Task DisconnectAsync()
        => Task.Run(DisconnectCore);

    /// 异步切换到指定通道（1 基）。
    public Task SwitchChannelAsync(int channel, CancellationToken cancellationToken = default)
        => Task.Run(() => SwitchChannelCore(channel), cancellationToken);

    private void ConnectCore(OpticalSwitchSettings settings)
    {
        settings = settings.Clone();
        settings.Normalize();

        lock (_gate)
        {
            DisconnectCoreLocked();

            if (string.IsNullOrWhiteSpace(settings.PortName))
                throw new OpticalSwitchException("没有选择光开关串口。");

            var baud = OpticalSwitchProtocols.BaudRate(settings.Protocol);
            SerialPort? port = null;
            try
            {
                port = new SerialPort(settings.PortName, baud, Parity.None, 8, StopBits.One)
                {
                    ReadTimeout = 300,
                    WriteTimeout = 500,
                    NewLine = "\r\n"
                };
                port.Open();
                Thread.Sleep(100);
                DiscardInput(port);

                _port = port;
                PortName = settings.PortName;
                _protocol = settings.Protocol;
                _channelCount = Math.Clamp(settings.ChannelCount, 1, 8);
                _currentChannel = 0;
                _connected = true;

                if (OpticalSwitchProtocols.IsZwd(_protocol))
                {
                    // 与旧工程一致：先关闭按键/本地面板，避免面板状态覆盖串口通道
                    TryWrite(port, "SOUR:KEY:OFF");
                    Thread.Sleep(100);
                }

                OpticalSwitchLog.Write($"已连接 {PortName}，协议={_protocol}，通道数={_channelCount}");
                RaiseConnectionChanged();
            }
            catch (Exception ex)
            {
                try
                {
                    port?.Close();
                    port?.Dispose();
                }
                catch
                {
                    // ignore
                }

                _port = null;
                _connected = false;
                _currentChannel = 0;
                OpticalSwitchLog.Write($"连接 {settings.PortName} 失败：{ex.GetType().Name} - {ex.Message}");
                throw ex as OpticalSwitchException ?? new OpticalSwitchException(Translate(ex), ex);
            }
        }
    }

    private void SwitchChannelCore(int channel)
    {
        lock (_gate)
        {
            var port = _port;
            if (port is null || !port.IsOpen)
                throw new OpticalSwitchException("光开关未连接。");

            channel = Math.Clamp(channel, 1, Math.Max(1, _channelCount));
            try
            {
                DiscardInput(port);

                if (OpticalSwitchProtocols.IsZwd(_protocol))
                {
                    for (var i = 1; i <= _channelCount; i++)
                    {
                        TryWrite(port, $"OUTP:SW{i}:OFF");
                        Thread.Sleep(80);
                    }

                    TryWrite(port, $"OUTP:SW{channel}:ON");
                    Thread.Sleep(250);
                }
                else if (string.Equals(_protocol, OpticalSwitchProtocols.GuangTaiAA1x4, StringComparison.OrdinalIgnoreCase))
                {
                    TryWrite(port, $"<OSW01_OUT_AA_0{channel}>");
                    Thread.Sleep(300);
                }
                else
                {
                    // 光泰 1x4 / 1x2
                    TryWrite(port, $"<OSW01_OUT_0{channel}>");
                    Thread.Sleep(300);
                }

                try
                {
                    _ = port.ReadExisting();
                }
                catch
                {
                    // 有些光开关不回读，忽略
                }

                _currentChannel = channel;
                OpticalSwitchLog.Write($"切换到通道 {channel}（{_protocol}）");
                RaiseChannelChanged();
            }
            catch (Exception ex)
            {
                OpticalSwitchLog.Write($"切换通道 {channel} 失败：{ex.GetType().Name} - {ex.Message}");
                throw ex as OpticalSwitchException ?? new OpticalSwitchException(Translate(ex), ex);
            }
        }
    }

    private void DisconnectCore()
    {
        lock (_gate)
        {
            DisconnectCoreLocked();
        }
    }

    private void DisconnectCoreLocked()
    {
        var wasConnected = _connected;
        var port = _port;
        _port = null;
        _connected = false;
        _currentChannel = 0;

        if (port is not null)
        {
            try
            {
                if (port.IsOpen)
                    port.Close();
                port.Dispose();
            }
            catch
            {
                // ignore
            }
        }

        if (wasConnected)
        {
            OpticalSwitchLog.Write("已断开光开关");
            RaiseConnectionChanged();
        }
    }

    private static void DiscardInput(SerialPort port)
    {
        try
        {
            port.DiscardInBuffer();
            port.DiscardOutBuffer();
            _ = port.ReadExisting();
        }
        catch
        {
            // ignore
        }
    }

    private static void TryWrite(SerialPort port, string text)
    {
        if (!port.IsOpen)
            throw new OpticalSwitchException("光开关串口已关闭。");
        port.Write(text);
    }

    private void RaiseConnectionChanged()
    {
        try
        {
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            // 界面事件异常不影响串口
        }
    }

    private void RaiseChannelChanged()
    {
        try
        {
            ChannelChanged?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            // 界面事件异常不影响串口
        }
    }

    private static string Translate(Exception ex)
    {
        if (ex is UnauthorizedAccessException)
            return "光开关串口被占用，请关闭其它串口工具后重试。";
        if (ex is IOException)
            return $"光开关串口通信失败：{ex.Message}";
        if (ex is ArgumentException)
            return $"光开关串口参数不正确：{ex.Message}";
        return $"光开关操作失败：{ex.Message}";
    }

    /// 释放串口资源。
    public void Dispose()
    {
        try
        {
            DisconnectCore();
        }
        catch
        {
            // ignore
        }
    }
}
