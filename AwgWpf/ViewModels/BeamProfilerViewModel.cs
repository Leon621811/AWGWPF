using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AwgWpf.Beam;
using Microsoft.Win32;

namespace AwgWpf.ViewModels;

/// <summary>光束分析结果表中的一行（或一个分组标题）。</summary>
public sealed class BeamResultItem : ObservableObject
{
    private string _value = "—";

    /// 唯一标识。
    public required string Id { get; init; }

    /// 名称。
    public required string Name { get; init; }

    /// 单位。
    public string Unit { get; init; } = "";

    /// 分组名。
    public string Group { get; init; } = "";

    /// 是否为分组标题行（而非数据行）。
    public bool IsHeader { get; init; }

    public string Value
    {
        get => _value;
        set => SetProperty(ref _value, value);
    }

    /// 构造一个分组标题结果项。
    public static BeamResultItem Header(string title) => new()
    {
        Id = $"header:{title}",
        Name = title,
        IsHeader = true
    };
}

/// <summary>
/// 主界面「光束分析仪」页：连接/采集 BP209，按 Thorlabs Beam 的版式显示
/// 2D 光强投影、3D 光强曲面、X/Y 截面和计算参数。
/// </summary>
public sealed class BeamProfilerViewModel : ObservableObject
{
    private readonly BeamProfilerService _service;
    private readonly Dispatcher _dispatcher;
    private readonly Dictionary<string, BeamResultItem> _rows = new(StringComparer.Ordinal);

    private BeamProfilerSettings _settings;
    private CancellationTokenSource? _cts;
    private Task? _acquisitionTask;
    private DateTime _lastFrameAt;
    private DateTime _lastImageAt;
    private DateTime _startedAt = DateTime.Now;
    private int _frameCount;
    private double _fps;
    private bool _isDemo;
    private bool _isViewLoaded;

    private BeamPresentation? _presentation;
    private string _statusText = "未连接 BP209";
    private string _warningText = "";
    private string _deviceNameText = "未连接 BP209";
    private string _serialText = "—";
    private string _wavelengthText = "—";
    private string _drumSpeedText = "—";
    private string _slitText = "25 µm";
    private string _averageText = "1×";
    private string _frameRateText = "0.0 fps";
    private string _frameInfoText = "帧 0";
    private bool _isConnected;
    private bool _isAcquiring;

    public BeamProfilerViewModel()
    {
        _service = BeamProfilerHub.Service;
        _settings = BeamProfilerHub.Settings;
        _dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        _service.ConnectionChanged += OnServiceConnectionChanged;

        BuildResultRows();

        StartCommand = new AsyncRelayCommand(StartAsync, () => CanStart);
        StopCommand = new AsyncRelayCommand(() => StopAsync(), () => CanStop);
        SingleShotCommand = new AsyncRelayCommand(SingleShotAsync, () => CanStart);
        SelectDeviceCommand = new AsyncRelayCommand(SelectDeviceAsync);
        SettingsCommand = new RelayCommand(() => SettingsRequested?.Invoke(this, EventArgs.Empty));
        SaveCommand = new RelayCommand(Save, () => CanSave);
        ToggleDemoCommand = new AsyncRelayCommand(ToggleDemoAsync);
        RefreshConnectionCommand = new RelayCommand(RefreshConnectionState);

        UpdateMetaTexts();
    }

    /// SelectDeviceRequested 事件（界面响应）。
    public event EventHandler? SelectDeviceRequested;

    /// SettingsRequested 事件（界面响应）。
    public event EventHandler? SettingsRequested;

    /// 结果项集合（绑定到界面列表）。
    public ObservableCollection<BeamResultItem> Results { get; } = new();

    public BeamPresentation? Presentation
    {
        get => _presentation;
        private set
        {
            if (SetProperty(ref _presentation, value))
            {
                OnPropertyChanged(nameof(HasImage));
                OnPropertyChanged(nameof(CanSave));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    /// 是否已有可显示的光斑图像。
    public bool HasImage => _presentation?.HasImage == true;

    public string StatusText
    {
        get => _statusText;
        private set
        {
            if (SetProperty(ref _statusText, value))
                OnPropertyChanged(nameof(PlotEmptyText));
        }
    }

    public string WarningText
    {
        get => _warningText;
        private set
        {
            if (SetProperty(ref _warningText, value))
                OnPropertyChanged(nameof(HasWarning));
        }
    }

    /// 是否存在警告。
    public bool HasWarning => !string.IsNullOrWhiteSpace(WarningText);

    public string DeviceNameText
    {
        get => _deviceNameText;
        private set => SetProperty(ref _deviceNameText, value);
    }

    public string SerialText
    {
        get => _serialText;
        private set => SetProperty(ref _serialText, value);
    }

    public string WavelengthText
    {
        get => _wavelengthText;
        private set => SetProperty(ref _wavelengthText, value);
    }

    public string DrumSpeedText
    {
        get => _drumSpeedText;
        private set => SetProperty(ref _drumSpeedText, value);
    }

    public string SlitText
    {
        get => _slitText;
        private set => SetProperty(ref _slitText, value);
    }

    public string AverageText
    {
        get => _averageText;
        private set => SetProperty(ref _averageText, value);
    }

    public string FrameRateText
    {
        get => _frameRateText;
        private set => SetProperty(ref _frameRateText, value);
    }

    public string FrameInfoText
    {
        get => _frameInfoText;
        private set => SetProperty(ref _frameInfoText, value);
    }

    public bool IsConnected
    {
        get => _isConnected;
        private set
        {
            if (SetProperty(ref _isConnected, value))
                OnConnectionRelatedChanged();
        }
    }

    public bool IsDemo
    {
        get => _isDemo;
        private set
        {
            if (SetProperty(ref _isDemo, value))
                OnConnectionRelatedChanged();
        }
    }

    public bool IsAcquiring
    {
        get => _isAcquiring;
        private set
        {
            if (SetProperty(ref _isAcquiring, value))
            {
                OnPropertyChanged(nameof(PlotEmptyText));
                OnPropertyChanged(nameof(CanStart));
                OnPropertyChanged(nameof(CanStop));
                CommandManager.InvalidateRequerySuggested();
            }
        }
    }

    /// 连接状态文本。
    public string ConnectionText => IsDemo ? "演示模式" : IsConnected ? "已连接" : "未连接";

    public string PlotEmptyText
    {
        get
        {
            if (IsDemo)
                return "演示数据准备中…";
            if (!IsAcquiring)
                return IsConnected ? "已连接 · 请点「开始」采集" : "未连接 BP209";

            var text = string.IsNullOrWhiteSpace(StatusText) ? "等待扫描数据…" : StatusText.Trim();
            return text.Length > 42 ? text[..42] + "…" : text;
        }
    }

    /// 演示按钮文本。
    public string DemoButtonText => IsDemo ? "退出演示" : "演示";

    /// <summary>2D/3D 当前显示半宽，0=自动按曲线范围。</summary>
    public string DisplayRangeText => _settings.DisplayRangeMicrons > 0
        ? $"显示范围 ±{_settings.DisplayRangeMicrons:0} µm · 固定刻度"
        : "显示范围自动 → 全孔径固定 ±4500";

    /// 是否可以Start（用于命令 CanExecute）。
    public bool CanStart => (IsConnected || IsDemo) && !IsAcquiring;

    /// 是否可以Stop（用于命令 CanExecute）。
    public bool CanStop => IsAcquiring;

    /// 是否可以Save（用于命令 CanExecute）。
    public bool CanSave => HasImage;

    /// 「Start」命令。
    public ICommand StartCommand { get; }
    /// 「Stop」命令。
    public ICommand StopCommand { get; }
    /// 「SingleShot」命令。
    public ICommand SingleShotCommand { get; }
    /// 「SelectDevice」命令。
    public ICommand SelectDeviceCommand { get; }
    /// 「Settings」命令。
    public ICommand SettingsCommand { get; }
    /// 「Save」命令。
    public ICommand SaveCommand { get; }
    /// 「ToggleDemo」命令。
    public ICommand ToggleDemoCommand { get; }
    /// 「RefreshConnection」命令。
    public ICommand RefreshConnectionCommand { get; }

    /// 视图加载时调用（开始订阅/轮询）。
    public void OnLoaded()
    {
        _isViewLoaded = true;
        RefreshConnectionState();
        if (IsConnected && _settings.AutoStart && !IsAcquiring)
            _ = StartAsync();
    }

    /// 视图卸载时调用（退订/停止轮询）。
    public void OnUnloaded()
    {
        _isViewLoaded = false;
        _ = StopAsync(silent: true);
    }

    /// 设备选择窗口关闭后的回调。
    public void OnDeviceSelectionClosed()
    {
        RefreshConnectionState();
        if (IsConnected)
        {
            IsDemo = false;
            if (_settings.AutoStart && !IsAcquiring)
            {
                _ = StartAsync();
            }
            else
            {
                StatusText = "已连接 BP209，点「开始」采集";
            }
        }
        else
        {
            _ = StopAsync(silent: true);
            if (IsDemo)
            {
                _ = StartAsync();
                StatusText = "演示模式";
            }
            else
            {
                Presentation = null;
                ClearResults();
                StatusText = "未连接 BP209，请点「选择 BP209」";
            }
        }
    }

    /// 重新加载配置。
    public void ReloadSettings()
    {
        _settings = BeamProfilerHub.Settings;
        UpdateMetaTexts();
        if (IsAcquiring)
            return;

        if (IsConnected && _settings.AutoStart)
            _ = StartAsync();
        else
            StatusText = IsConnected ? "设置已更新" : StatusText;
    }

    /// 刷新连接状态。
    public void RefreshConnectionState()
    {
        var info = _service.DeviceInfo;
        IsConnected = _service.IsConnected;

        DeviceNameText = info?.DisplayName ?? (IsDemo ? "BP209（演示）" : "未连接 BP209");
        SerialText = string.IsNullOrWhiteSpace(info?.SerialNumber) ? "—" : info!.SerialNumber;
        WavelengthText = info is { WavelengthNm: > 0 } ? $"{info.WavelengthNm:0} nm" : "—";
        DrumSpeedText = info is { DrumSpeedRps: > 0 }
            ? $"{info.DrumSpeedRps:0.0} rps"
            : (IsDemo ? "10.0 rps" : "—");

        if (!IsAcquiring)
            StatusText = IsConnected ? "已连接 BP209，等待开始" : "未连接 BP209，请点「选择 BP209」";
        CommandManager.InvalidateRequerySuggested();
    }

    private void UpdateMetaTexts()
    {
        SlitText = $"{_settings.SlitWidthMicrons} µm";
        AverageText = _settings.AverageCount <= 1 ? "1×" : $"{_settings.AverageCount}×";
        OnPropertyChanged(nameof(DisplayRangeText));
        OnPropertyChanged(nameof(CanStart));
    }

    private async Task SelectDeviceAsync()
    {
        if (IsAcquiring)
            await StopAsync(silent: true);

        SelectDeviceRequested?.Invoke(this, EventArgs.Empty);
    }

    private async Task StartAsync()
    {
        try
        {
            if (IsAcquiring)
                return;

            if (!_service.IsConnected && !IsDemo)
            {
                StatusText = "未连接 BP209，请先选择设备";
                return;
            }

            _cts?.Dispose();
            var cts = new CancellationTokenSource();
            _cts = cts;
            _startedAt = DateTime.Now;
            _lastFrameAt = default;
            _fps = 0;
            _frameCount = 0;
            IsAcquiring = true;
            StatusText = IsDemo
                ? "演示模式 · 正在生成模拟光斑"
                : Math.Abs(_settings.DrumSpeedRps - 10.0) > 0.05
                    ? $"正在采集 BP209…（当前 {_settings.DrumSpeedRps:0.##} rps；官方截图是 10.00 rps，同步对比请改 10）"
                    : "正在采集 BP209…";
            WarningText = "";
            BeamProfilerLog.Write($"开始采集：demo={IsDemo}, connected={_service.IsConnected}, 速度={_settings.DrumSpeedRps:0.##} rps, 狭缝={_settings.SlitWidthMicrons}µm");

            // 每次「开始」都重新下发扫描速度/平均/增益等设置：
            // 设备空闲或刚上电时，重新 set_drum_speed_ex 可确保转鼓启动。
            if (!IsDemo && _service.IsConnected)
            {
                try
                {
                    await _service.ApplySettingsAsync(_settings);
                }
                catch (Exception ex)
                {
                    WarningText = $"下发 BP209 扫描设置失败：{ex.Message}";
                    BeamProfilerLog.Write($"开始采集时下发设置失败：{ex.GetType().Name} - {ex.Message}");
                }
            }

            // 下发设置期间用户可能已经点了「停止」或又开始了新一轮
            if (cts.IsCancellationRequested || !ReferenceEquals(_cts, cts))
            {
                if (ReferenceEquals(_cts, cts))
                    IsAcquiring = false;
                return;
            }

            var token = cts.Token;
            _acquisitionTask = Task.Run(() => AcquisitionLoopAsync(token), token);
            await Task.CompletedTask;
        }
        catch (Exception ex)
        {
            IsAcquiring = false;
            StatusText = $"启动采集失败：{ex.Message}";
        }
    }

    private async Task AcquisitionLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            BeamFrame? frame;
            try
            {
                frame = IsDemo
                    ? BeamSimulator.CreateFrame((DateTime.Now - _startedAt).TotalSeconds)
                    : await _service.AcquireAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                BeamProfilerLog.Write($"采集停止：{ex.GetType().Name} - {ex.Message}");
                await _dispatcher.InvokeAsync(() =>
                {
                    StatusText = $"采集停止：{ex.Message}";
                    WarningText = ex.Message;
                    IsAcquiring = false;
                });
                return;
            }

            if (frame is not null)
            {
                var settings = _settings;
                var presentation = BeamPresentationBuilder.Build(
                    frame, settings.SlitWidthMicrons, BeamColors.ParseMap(settings.ColorMap),
                    settings.DisplayRangeMicrons);
                await _dispatcher.InvokeAsync(() => ApplyFrame(frame, presentation));
            }

            try
            {
                var interval = IsDemo ? 100 : Math.Clamp(_settings.PollMs, 50, 1000);
                await Task.Delay(interval, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task StopAsync(bool silent = false)
    {
        var hadLoop = _acquisitionTask is not null;
        var cts = _cts;
        var task = _acquisitionTask;
        _cts = null;
        _acquisitionTask = null;
        IsAcquiring = false;
        if (hadLoop)
            BeamProfilerLog.Write("停止采集");

        var completed = true;
        try
        {
            cts?.Cancel();
            if (task is not null)
                await task.WaitAsync(TimeSpan.FromSeconds(2));
        }
        catch (TimeoutException)
        {
            completed = false;
        }
        catch
        {
            // 取消/异常不影响停止状态
        }

        if (completed)
            cts?.Dispose();

        if (!silent && hadLoop)
            StatusText = IsDemo ? "演示已停止" : "采集已停止";
    }

    private async Task SingleShotAsync()
    {
        if (!_service.IsConnected && !IsDemo)
        {
            StatusText = "未连接 BP209，请先选择设备";
            return;
        }

        try
        {
            var frame = IsDemo
                ? BeamSimulator.CreateFrame((DateTime.Now - _startedAt).TotalSeconds)
                : await _service.AcquireAsync();
            if (frame is null)
            {
                StatusText = "当前没有新的扫描数据（可能转鼓尚未稳定）";
                return;
            }

            var settings = _settings;
            var presentation = BeamPresentationBuilder.Build(
                frame, settings.SlitWidthMicrons, BeamColors.ParseMap(settings.ColorMap),
                settings.DisplayRangeMicrons);
            ApplyFrame(frame, presentation);
            StatusText = IsDemo ? "演示：单帧已更新" : "单帧采集完成";
        }
        catch (Exception ex)
        {
            StatusText = $"单帧采集失败：{ex.Message}";
            WarningText = ex.Message;
        }
    }

    private async Task ToggleDemoAsync()
    {
        if (IsAcquiring)
            await StopAsync(silent: true);

        IsDemo = !IsDemo;
        OnPropertyChanged(nameof(DemoButtonText));
        OnPropertyChanged(nameof(ConnectionText));
        OnPropertyChanged(nameof(CanStart));

        if (IsDemo)
        {
            IsConnected = false;
            DeviceNameText = "BP209（演示）";
            SerialText = "DEMO";
            WavelengthText = "850 nm";
            DrumSpeedText = "10.0 rps";
            Presentation = null;
            ClearResults();
            StatusText = "演示模式：使用模拟高斯光斑预览界面";
            await StartAsync();
        }
        else
        {
            await StopAsync(silent: true);
            Presentation = null;
            ClearResults();
            RefreshConnectionState();
            StatusText = "已退出演示模式";
        }

        OnPropertyChanged(nameof(ConnectionText));
    }

    private void ApplyFrame(BeamFrame frame, BeamPresentation presentation)
    {
        // 原工程只有在 get_slit_scan_data 成功时才 DataBindXY，失败时保持上一帧曲线。
        // 但“保持上一帧”必须限时：关光源后 150 ms 内没有有效帧就清空，
        // 不能像之前那样一直保留亮斑，造成关光后迟迟不消失。
        const double holdLastImageMs = 150.0;
        var now = DateTime.Now;
        var hasNewImage = presentation.HasImage;
        if (hasNewImage)
            _lastImageAt = now;

        var keepLastImage = !hasNewImage
                            && Presentation is { HasImage: true }
                            && _lastImageAt != default
                            && (now - _lastImageAt).TotalMilliseconds < holdLastImageMs;

        if (!keepLastImage)
        {
            Presentation = presentation;
            UpdateResults(presentation.Metrics);
            if (presentation.XProfile is { } xProfile)
                SlitText = $"{xProfile.WidthMicrons} µm";
        }

        var info = frame.Device ?? _service.DeviceInfo;
        if (info is not null)
        {
            DeviceNameText = info.IsSimulated ? "BP209（演示）" : info.DisplayName;
            SerialText = string.IsNullOrWhiteSpace(info.SerialNumber) ? "—" : info.SerialNumber;
            WavelengthText = info.WavelengthNm > 0 ? $"{info.WavelengthNm:0} nm" : WavelengthText;
        }

        // 官方 Beam 同时显示“实际扫描速率 / 目标扫描速率”；这里也显示两者，便于确认
        // 数值差异是不是由转速没跟上目标值造成的。
        DrumSpeedText = frame.DrumSpeedDetail;

        if (presentation.HasImage)
        {
            if (_lastFrameAt != default)
            {
                var delta = (now - _lastFrameAt).TotalSeconds;
                if (delta > 0.001)
                    _fps = _fps <= 0 ? 1 / delta : _fps * 0.8 + (1 / delta) * 0.2;
            }

            _lastFrameAt = now;
            _frameCount++;
            FrameRateText = $"{_fps:0.0} fps";
            FrameInfoText = $"帧 {_frameCount} · {now:HH:mm:ss.fff}";
        }

        if (IsDemo)
        {
            StatusText = "演示模式 · 模拟光斑";
            WarningText = "";
        }
        else
        {
            StatusText = presentation.HasImage
                ? frame.Status
                : (string.IsNullOrWhiteSpace(frame.Status)
                    ? "没有有效光斑"
                    : frame.Status.Contains("等待") || frame.Status.Contains("没有") || frame.Status.Contains("无")
                        ? frame.Status
                        : "没有有效光斑（当前狭缝信号太弱/计算无效）");

            // 现场统一使用 25 µm，不再显示狭缝/ROI/官方对比等提示，保持和官方一样干净。
            WarningText = "";
        }

        if (!presentation.HasImage)
        {
            FrameRateText = "0.0 fps";
            FrameInfoText = $"等待数据 · {now:HH:mm:ss}";
        }
    }

    private void BuildResultRows()
    {
        Results.Clear();
        _rows.Clear();

        AddHeader("计算结果（与 Thorlabs Beam 对应）");
        Add("peakx", "峰值位置 X", "µm");
        Add("peaky", "峰值位置 Y", "µm");
        Add("centroidx", "强度中心位置 X", "µm");
        Add("centroidy", "强度中心位置 Y", "µm");
        Add("adsat", "图像饱和度", "%");
        Add("power", "总功率", "dBm");

        AddHeader("轮廓测量");
        Add("clipx", "光束宽度限幅 X (13.5%)", "µm");
        Add("clipy", "光束宽度限幅 Y (13.5%)", "µm");

        AddHeader("拟合测量");
        Add("gaussqx", "高斯强度 X", "%");
        Add("gaussqy", "高斯强度 Y", "%");
        Add("gaussx", "高斯直径 X", "µm");
        Add("gaussy", "高斯直径 Y", "µm");
    }

    private void AddHeader(string title)
    {
        Results.Add(BeamResultItem.Header(title));
    }

    private void Add(string id, string name, string unit)
    {
        var row = new BeamResultItem { Id = id, Name = name, Unit = unit };
        _rows[id] = row;
        Results.Add(row);
    }

    private void UpdateResults(BeamMetrics m)
    {
        Set("peakx", F(m.PeakX));
        Set("peaky", F(m.PeakY));
        Set("centroidx", F(m.CentroidX));
        Set("centroidy", F(m.CentroidY));
        Set("adsat", F(m.AdSaturation));
        Set("power", F(m.PowerDbm, "0.00"));
        Set("clipx", F(m.ClipWidthX));
        Set("clipy", F(m.ClipWidthY));
        Set("gaussqx", F(m.GaussianFitPercentageX));
        Set("gaussqy", F(m.GaussianFitPercentageY));
        Set("gaussx", F(m.GaussianFitX));
        Set("gaussy", F(m.GaussianFitY));
    }

    private void Set(string id, string value)
    {
        if (_rows.TryGetValue(id, out var row))
            row.Value = value;
    }

    private void ClearResults()
    {
        foreach (var row in _rows.Values)
            row.Value = "—";
        FrameRateText = "0.0 fps";
        FrameInfoText = "帧 0";
        WarningText = "";
    }

    private static string F(double value, string format = "0.0")
        => double.IsFinite(value) ? value.ToString(format, CultureInfo.CurrentCulture) : "—";

    private void Save()
    {
        var presentation = Presentation;
        if (presentation?.Texture is null)
        {
            MessageBox.Show("当前没有可保存的光斑图像。", "保存", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        try
        {
            var dir = Path.Combine(AppContext.BaseDirectory, "Data");
            Directory.CreateDirectory(dir);
            var dialog = new SaveFileDialog
            {
                Title = "保存光束分析结果",
                Filter = "PNG 图片 (*.png)|*.png",
                InitialDirectory = dir,
                FileName = $"BeamProfile_{DateTime.Now:yyyyMMdd_HHmmss}.png",
                AddExtension = true,
                DefaultExt = ".png"
            };

            if (dialog.ShowDialog() != true)
                return;

            var pngPath = dialog.FileName;
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(presentation.Texture));
            using (var stream = File.Create(pngPath))
            {
                encoder.Save(stream);
            }

            var csvPath = Path.ChangeExtension(pngPath, ".csv");
            var sb = new StringBuilder();
            sb.AppendLine("Parameter,Value,Unit");
            foreach (var row in Results.Where(r => !r.IsHeader))
                sb.AppendLine($"{Escape(row.Name)},{Escape(row.Value)},{Escape(row.Unit)}");

            sb.AppendLine();
            sb.AppendLine("X position (µm),X intensity (normalized)");
            for (var i = 0; i < presentation.XPositions.Length && i < presentation.XValues.Length; i++)
                sb.AppendLine($"{presentation.XPositions[i]:0.###},{presentation.XValues[i]:0.######}");

            sb.AppendLine();
            sb.AppendLine("Y position (µm),Y intensity (normalized)");
            for (var i = 0; i < presentation.YPositions.Length && i < presentation.YValues.Length; i++)
                sb.AppendLine($"{presentation.YPositions[i]:0.###},{presentation.YValues[i]:0.######}");

            AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(
                csvPath, sb.ToString(), new UTF8Encoding(true));
            StatusText = $"已保存：{Path.GetFileName(pngPath)} / {Path.GetFileName(csvPath)}";
        }
        catch (Exception ex)
        {
            MessageBox.Show($"保存失败：{ex.Message}", "保存", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private static string Escape(string text)
        => text.Contains(',') || text.Contains('"')
            ? $"\"{text.Replace("\"", "\"\"")}\""
            : text;

    private void OnServiceConnectionChanged(object? sender, EventArgs e)
    {
        if (_dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
            return;

        try
        {
            _dispatcher.BeginInvoke(new Action(() =>
            {
                if (_dispatcher.HasShutdownStarted)
                    return;

                var wasConnected = IsConnected;
                RefreshConnectionState();

                if (IsDemo)
                    return;

                if (IsConnected && !wasConnected)
                {
                    if (_isViewLoaded && _settings.AutoStart && !IsAcquiring)
                        _ = StartAsync();
                    else if (!IsAcquiring)
                        StatusText = "BP209 已连接，点「开始」采集";
                }
                else if (!IsConnected && wasConnected)
                {
                    if (IsAcquiring)
                        _ = StopAsync(silent: true);
                    Presentation = null;
                    ClearResults();
                    StatusText = "BP209 已断开";
                }
            }));
        }
        catch
        {
            // 程序退出 / Dispatcher 已关闭时忽略
        }
    }

    private void OnConnectionRelatedChanged()
    {
        OnPropertyChanged(nameof(ConnectionText));
        OnPropertyChanged(nameof(PlotEmptyText));
        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        CommandManager.InvalidateRequerySuggested();
    }
}
