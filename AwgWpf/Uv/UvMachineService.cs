using System.IO;
using System.IO.Ports;

namespace AwgWpf.Uv;

/// UV 机操作异常：串口连接/命令失败时对外抛出。
public sealed class UvMachineException : Exception
{
    public UvMachineException(string message, Exception? inner = null) : base(message, inner)
    {
    }
}

/// <summary>
/// UV 机串口服务。杜莎/UVLED/FTX/UVATA 为持续 ON/OFF，通用/USB通用 按旧工程发送脉冲命令。
/// </summary>
public sealed class UvMachineService : IDisposable
{
    private readonly object _gate = new();
    private readonly object _timerGate = new();
    private SerialPort? _port;
    private string _protocol = UvProtocols.DuSha;
    private int _channel = 1;
    private bool _isOn;
    private volatile bool _connected;
    private CancellationTokenSource? _timerCts;

    /// 串口是否已连接。
    public bool IsConnected => _connected;

    /// 当前连接的串口名。
    public string PortName { get; private set; } = "";

    /// 当前使用的 UV 协议。
    public string Protocol => _protocol;

    /// 当前 UV 通道号。
    public int Channel => _channel;

    /// UV 灯当前是否点亮。
    public bool IsOn => _isOn;

    /// 连接状态变化时触发。
    public event EventHandler? ConnectionChanged;

    /// UV 灯开/关状态变化时触发。
    public event EventHandler? StateChanged;

    /// 枚举本机可用串口。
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

    /// 异步连接 UV 机（后台线程执行）。
    public Task ConnectAsync(UvMachineSettings settings, CancellationToken cancellationToken = default)
        => Task.Run(() => ConnectCore(settings), cancellationToken);

    /// 异步断开并释放串口。
    public Task DisconnectAsync() => Task.Run(DisconnectCore);

    /// 异步点亮/熄灭 UV 灯。
    public Task SetStateAsync(bool on, CancellationToken cancellationToken = default)
        => Task.Run(() => SetStateCore(on), cancellationToken);

    /// <summary>点亮指定秒数后自动熄灭；重复调用会取消上一次计时。</summary>
    public async Task TurnOnForAsync(int seconds, CancellationToken cancellationToken = default)
    {
        var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationTokenSource? previous;
        lock (_timerGate)
        {
            previous = _timerCts;
            _timerCts = cts;
        }
        TryCancel(previous);

        try
        {
            await SetStateAsync(true, cts.Token).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(seconds, 1, 3600)), cts.Token)
                .ConfigureAwait(false);

            // 与新计时的登记互斥：旧计时不能在新计时点亮后再把灯关掉。
            lock (_timerGate)
            {
                if (ReferenceEquals(_timerCts, cts))
                    SetStateCore(false);
            }
        }
        catch (OperationCanceledException)
        {
            lock (_timerGate)
            {
                if (ReferenceEquals(_timerCts, cts))
                {
                    // 外部取消（流程停止/操作员停止/断开）时先尽力熄灯。
                    try
                    {
                        if (IsConnected)
                            SetStateCore(false);
                    }
                    catch (Exception ex)
                    {
                        UvMachineLog.Write($"计时取消后熄灯失败：{ex.GetType().Name} - {ex.Message}");
                    }
                }
            }

            // 即使被新计时替换，流程自身取消也必须继续向上报告。
            bool stillCurrent;
            lock (_timerGate)
                stillCurrent = ReferenceEquals(_timerCts, cts);
            if (stillCurrent || cancellationToken.IsCancellationRequested)
                throw;
        }
        finally
        {
            lock (_timerGate)
            {
                if (ReferenceEquals(_timerCts, cts))
                    _timerCts = null;
            }
            cts.Dispose();
        }
    }

    private void ConnectCore(UvMachineSettings settings)
    {
        settings = settings.Clone();
        settings.Normalize();
        CancelTimer();

        lock (_gate)
        {
            DisconnectCoreLocked();
            if (string.IsNullOrWhiteSpace(settings.PortName))
                throw new UvMachineException("没有选择 UV 机串口。");

            SerialPort? port = null;
            try
            {
                port = new SerialPort(settings.PortName, 9600, Parity.None, 8, StopBits.One)
                {
                    ReadBufferSize = 1024 * 1024,
                    ReadTimeout = 1000,
                    WriteTimeout = 1000,
                    NewLine = "\r\n"
                };
                port.Open();
                Thread.Sleep(100);
                DiscardInput(port);

                _port = port;
                PortName = settings.PortName;
                _protocol = settings.Protocol;
                _channel = settings.Channel;
                _isOn = false;
                _connected = true;
                UvMachineLog.Write($"已连接 {PortName}，协议={_protocol}，通道={_channel}");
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
                _isOn = false;
                UvMachineLog.Write($"连接 {settings.PortName} 失败：{ex.GetType().Name} - {ex.Message}");
                throw ex as UvMachineException ?? new UvMachineException(Translate(ex), ex);
            }
        }
    }

    private void SetStateCore(bool on)
    {
        lock (_gate)
        {
            var port = _port;
            if (port is null || !port.IsOpen)
                throw new UvMachineException("UV 机未连接。");

            try
            {
                DiscardInput(port);
                var channel = Math.Clamp(_channel, 1, 8);

                switch (_protocol)
                {
                    case UvProtocols.DuSha:
                        WriteBytes(port, (byte)(on
                            ? (channel <= 4 ? 0x10 + channel : 0x30 + channel)
                            : (channel <= 4 ? 0x00 + channel : 0x20 + channel)));
                        break;

                    case UvProtocols.UvLed:
                        WriteBytes(port,
                            0x75, 0x76, 0x6c, 0x65, 0x64, 0x23, 0x0E,
                            (byte)(channel - 1), 0x00, (byte)(on ? 0x01 : 0x00));
                        break;

                    case UvProtocols.Ftx:
                        WriteBytes(port, 0xA5, 0x5A, (byte)(on ? 0xFF : 0x00));
                        break;

                    case UvProtocols.UvAta:
                        WriteBytes(port, (byte)(on ? 0x13 : 0x03));
                        break;

                    case UvProtocols.Generic:
                        // 旧工程“通用”是脉冲触发：ON 后短暂 OFF
                        TryWrite(port, "AT+OUT1+1=ON\r\n");
                        Thread.Sleep(100);
                        TryWrite(port, "AT+OUT1+1=OFF\r\n");
                        break;

                    case UvProtocols.UsbGeneric:
                        // 旧工程“USB通用”同样是 ON/OFF 脉冲
                        WriteBytes(port, 0xA0, 0x01, 0x01, 0xA2);
                        Thread.Sleep(100);
                        WriteBytes(port, 0xA0, 0x01, 0x00, 0xA1);
                        break;
                }

                Thread.Sleep(150);
                try
                {
                    _ = port.ReadExisting();
                }
                catch
                {
                    // 有些 UV 机不回读
                }

                var pulse = _protocol is UvProtocols.Generic or UvProtocols.UsbGeneric;
                _isOn = !pulse && on;
                UvMachineLog.Write($"{(pulse ? "触发" : (on ? "点亮" : "熄灭"))}通道 {channel}（{_protocol}）");
                RaiseStateChanged();
            }
            catch (Exception ex)
            {
                UvMachineLog.Write($"UV 通道 {_channel} {(on ? "点亮" : "熄灭")}失败：{ex.GetType().Name} - {ex.Message}");
                throw ex as UvMachineException ?? new UvMachineException(Translate(ex), ex);
            }
        }
    }

    /// 更新当前 UV 通道并同步到设备。
    public void UpdateChannel(int channel)
    {
        lock (_gate)
        {
            _channel = Math.Clamp(channel, 1, 8);
        }
    }

    private static void WriteBytes(SerialPort port, params byte[] bytes)
    {
        if (!port.IsOpen)
            throw new UvMachineException("UV 机串口已关闭。");
        port.Write(bytes, 0, bytes.Length);
    }

    private static void TryWrite(SerialPort port, string text)
    {
        if (!port.IsOpen)
            throw new UvMachineException("UV 机串口已关闭。");
        port.Write(text);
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

    private void DisconnectCore()
    {
        CancelTimer();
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
        _isOn = false;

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
            UvMachineLog.Write("已断开 UV 机");
            RaiseConnectionChanged();
        }
    }

    private void CancelTimer()
    {
        CancellationTokenSource? timer;
        lock (_timerGate)
        {
            timer = _timerCts;
            _timerCts = null;
        }
        TryCancel(timer);
    }

    private void RaiseConnectionChanged()
    {
        try
        {
            ConnectionChanged?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            // ignore
        }
    }

    private static void TryCancel(CancellationTokenSource? source)
    {
        if (source is null)
            return;

        try
        {
            source.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // 计时可能刚好自然结束并释放自己的 CTS。
        }
    }

    private void RaiseStateChanged()
    {
        try
        {
            StateChanged?.Invoke(this, EventArgs.Empty);
        }
        catch
        {
            // ignore
        }
    }

    private static string Translate(Exception ex)
    {
        if (ex is UnauthorizedAccessException)
            return "UV 机串口被占用，请关闭其它串口工具后重试。";
        if (ex is IOException)
            return $"UV 机串口通信失败：{ex.Message}";
        if (ex is ArgumentException)
            return $"UV 机串口参数不正确：{ex.Message}";
        return $"UV 机操作失败：{ex.Message}";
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
