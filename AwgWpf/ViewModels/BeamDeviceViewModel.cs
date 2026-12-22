using System.Collections.ObjectModel;
using System.Windows.Input;
using AwgWpf.Beam;

namespace AwgWpf.ViewModels;

/// <summary>设备选择窗口：枚举本机 BP209、连接/断开，显示驱动提示。</summary>
public sealed class BeamDeviceViewModel : ObservableObject
{
    private readonly BeamProfilerService _service = BeamProfilerHub.Service;

    private BeamDeviceDescriptor? _selectedDevice;
    private string _statusText = "正在搜索 BP209…";
    private bool _isBusy;
    private bool _isConnected;

    public BeamDeviceViewModel()
    {
        RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
        ConnectCommand = new AsyncRelayCommand(ConnectAsync, () => CanConnect);
        DisconnectCommand = new AsyncRelayCommand(DisconnectAsync, () => CanDisconnect);

        IsConnected = _service.IsConnected;
        var info = _service.DeviceInfo;
        if (info is not null)
            StatusText = $"当前已连接：{info.DisplayName}";
    }

    /// Accepted 事件（界面响应）。
    public event EventHandler? Accepted;

    public ObservableCollection<BeamDeviceDescriptor> Devices { get; } = new();

    public BeamDeviceDescriptor? SelectedDevice
    {
        get => _selectedDevice;
        set
        {
            if (SetProperty(ref _selectedDevice, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetProperty(ref _isConnected, value))
            {
                OnPropertyChanged(nameof(ConnectionText));
                OnPropertyChanged(nameof(CanConnect));
                OnPropertyChanged(nameof(CanDisconnect));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    /// 连接状态文本。
    public string ConnectionText => IsConnected ? "已连接" : "未连接";

    /// 是否可以Connect（用于命令 CanExecute）。
    public bool CanConnect => !IsBusy && !IsConnected && SelectedDevice is not null;

    /// 是否可以Disconnect（用于命令 CanExecute）。
    public bool CanDisconnect => !IsBusy && IsConnected;

    /// Hint 的显示文本。
    public string HintText =>
        "连接前请确认：① BP209 已用 USB 连接并安装 Thorlabs Beam 驱动；② 关闭 Thorlabs Beam 软件（同一台设备不能被两个程序同时打开）；" +
        "③ 若提示找不到 TLBP2 驱动 DLL，请重新安装 Thorlabs Beam，并确认程序位宽（x86/x64）与驱动一致。";

    /// 「Refresh」命令。
    public ICommand RefreshCommand { get; }
    /// 「Connect」命令。
    public ICommand ConnectCommand { get; }
    /// 「Disconnect」命令。
    public ICommand DisconnectCommand { get; }

    /// 刷新Async。
    public async Task RefreshAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        StatusText = "正在搜索 BP209…";
        try
        {
            if (_service.IsConnected && _service.DeviceInfo is { } currentInfo)
            {
                Devices.Clear();
                Devices.Add(new BeamDeviceDescriptor(currentInfo.ResourceString));
                SelectedDevice = Devices[0];
                IsConnected = true;
                StatusText = $"当前已连接：{currentInfo.DisplayName}。断开后可重新搜索其它设备。";
                return;
            }

            var resources = await _service.EnumerateAsync();
            var current = _service.DeviceInfo?.ResourceString;

            Devices.Clear();
            foreach (var resource in resources)
                Devices.Add(new BeamDeviceDescriptor(resource));

            if (!string.IsNullOrWhiteSpace(current) && Devices.All(d => !string.Equals(d.ResourceString, current, StringComparison.OrdinalIgnoreCase)))
                Devices.Insert(0, new BeamDeviceDescriptor(current));

            var selected = Devices.FirstOrDefault(d => string.Equals(d.ResourceString, current, StringComparison.OrdinalIgnoreCase))
                           ?? Devices.FirstOrDefault();
            SelectedDevice = selected;

            IsConnected = _service.IsConnected;
            StatusText = Devices.Count > 0
                ? $"找到 {Devices.Count} 台 BP209，选择设备后点「连接」。"
                : "未检测到 BP209。请检查 USB、驱动是否安装，以及 Thorlabs Beam 是否占用了设备。";
        }
        catch (Exception ex)
        {
            Devices.Clear();
            SelectedDevice = null;
            IsConnected = _service.IsConnected;
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task ConnectAsync()
    {
        if (IsBusy || SelectedDevice is null)
            return;

        IsBusy = true;
        StatusText = $"正在连接 {SelectedDevice.ResourceString}…";
        try
        {
            var info = await _service.ConnectAsync(SelectedDevice.ResourceString);
            BeamProfilerHub.RememberResource(info.ResourceString);
            IsConnected = true;
            StatusText = $"连接成功：{info.DisplayName}（{info.DriverVersion}）";
            Accepted?.Invoke(this, EventArgs.Empty);
        }
        catch (Exception ex)
        {
            IsConnected = false;
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }

    public async Task DisconnectAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        try
        {
            await _service.DisconnectAsync();
            IsConnected = false;
            StatusText = "已断开 BP209。";
        }
        catch (Exception ex)
        {
            StatusText = ex.Message;
        }
        finally
        {
            IsBusy = false;
        }
    }
}
