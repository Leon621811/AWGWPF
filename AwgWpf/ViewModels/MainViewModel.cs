using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using AwgWpf.Io;
using AwgWpf.Motor;
using AwgWpf.Motion;
using AwgWpf.Sensor;
using AwgWpf.Services;

namespace AwgWpf.ViewModels;

/// <summary>
/// 主界面 ViewModel：维护运行状态、页签集合和各工具栏命令。
/// 目前各命令为占位实现（写入状态栏），后续逐个接入真实流程。
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly DispatcherTimer _clock;
    private readonly DispatcherTimer _safety;
    private readonly IDeviceService _device;
    private readonly IMotionCardService? _motionCard;

    private DateTime _startedAt = DateTime.Now;
    private bool _isRunning;
    private bool _homingAll;
    private bool _softwareEmergencyStop;

    // 安全轮询：C-ALM / 轴报警 → 红灯闪烁 + 状态提示
    private bool _flashOn;
    private bool _alarmLightActive;
    private string _lastAlarmText = "";
    private int _safetyBusy;
    private int _positionPollBusy;

    private string _stationName = "一号耦合台";
    private string _operatorName = AwgWpf.Authentication.AuthSessionManager.Current is { } session
        ? $"{session.DisplayName}（{session.Role}）"
        : "未登录";
    private string _statusText = "系统初始化中…";
    private string _clockText = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
    private string _startTimeText = "--";
    private string _elapsedText = "00:00:00";
    private string _connectionText = "未连接";
    private bool _isConnected;
    private string _motionCardText = "模拟模式（未连接运动卡）";
    private string _pressureText = "—";
    private string _pressureSensorName = "";
    private bool _pressureOk;
    private bool _pressureRefreshed;
    private CouplingFlowViewModel? _flowPanel;

    public MainViewModel()
        : this(null)
    {
    }

    public MainViewModel(IMotionCardService? motionCard)
    {
        _motionCard = motionCard;
        if (motionCard?.Result is { Success: true } cardResult)
        {
            _motionCardText =
                $"{motionCard.DisplayName} · {cardResult.BoardCount} 板 / {cardResult.AxisCount} 轴";
        }

        _device = new MockDeviceService();

        AxisGroups.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasAxes));
        MotionHub.AxesChanged += OnAxesChanged;
        BuildAxes();


        ResetMotorCommand = new AsyncRelayCommand(ResetAllAxesAsync);
        OpenPermissionCommand = new RelayCommand(() =>
            Notify("权限由当前登录角色自动分配，不能通过按钮临时开启。"));
        ClosePermissionCommand = new RelayCommand(() =>
            Notify("权限由当前登录角色自动分配，不能通过按钮临时关闭。"));
        EmergencyStopCommand = new AsyncRelayCommand(EmergencyStopAsync);
        ResetEmergencyCommand = new AsyncRelayCommand(ResetEmergencyAsync);
        LargeScanCommand = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.StartTest, "大范围找光"));
        OutputClimbCommand = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.StartTest, "输出爬山"));
        Climb1Command = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.StartTest, "一通道爬山"));
        Climb2Command = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.StartTest, "二通道爬山"));
        Climb3Command = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.StartTest, "三通道爬山"));
        Climb4Command = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.StartTest, "四通道爬山"));
        IOSettingsCommand = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.ModifyDeviceConfig, "IO设置"));
        SensorSettingsCommand = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.ModifyDeviceConfig, "传感器设置"));
        DeviceParamCommand = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.ModifyDeviceConfig, "设备参数设置"));
        MotorParamCommand = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.ModifyDeviceConfig, "马达参数设置"));
        FlowSettingsCommand = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.ModifyProcessConfig, "流程设置"));
        ScanParamCommand = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.ModifyProcessConfig, "扫描参数设置"));
        RefreshSpecCommand = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.StartTest, "刷新规格"));
        RetestCommand = new RelayCommand(() => NotifyIfAllowed(
            AwgWpf.Authentication.AppPermission.StartTest, "重测产品"));
        StartCommand = new RelayCommand(StartRun);
        StopCommand = new RelayCommand(StopRun);
        VerifyLinearCommand = new AsyncRelayCommand(() => VerifyAsync(false));
        VerifyRotaryCommand = new AsyncRelayCommand(() => VerifyAsync(true));

        _clock = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        _clock.Tick += (_, _) => OnClockTick();
        _clock.Start();

        // 安全轮询：500ms 查 C-ALM / 轴报警；报警时红灯闪烁
        _safety = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _safety.Tick += async (_, _) => await OnSafetyTickAsync();
        _safety.Start();

        StartPressurePolling();
        _ = InitializeAsync();

        // 启动后默认待机：黄灯（三色灯未配置时静默跳过）
        _ = SetTowerLightAsync(TowerLightState.Standby, silent: true);
    }


    /// <summary>左侧电动控制区：按组划分的各轴控制项。</summary>
    public ObservableCollection<AxisGroupViewModel> AxisGroups { get; } = new();

    public string StationName
    {
        get => _stationName;
        set => SetProperty(ref _stationName, value);
    }

    public string OperatorName
    {
        get => _operatorName;
        set => SetProperty(ref _operatorName, value);
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public string ClockText
    {
        get => _clockText;
        set => SetProperty(ref _clockText, value);
    }

    public string StartTimeText
    {
        get => _startTimeText;
        set => SetProperty(ref _startTimeText, value);
    }

    public string ElapsedText
    {
        get => _elapsedText;
        set => SetProperty(ref _elapsedText, value);
    }

    public string ConnectionText
    {
        get => _connectionText;
        set => SetProperty(ref _connectionText, value);
    }

    public bool IsConnected
    {
        get => _isConnected;
        set => SetProperty(ref _isConnected, value);
    }

    /// <summary>运动控制卡状态描述。</summary>
    public string MotionCardText
    {
        get => _motionCardText;
        set => SetProperty(ref _motionCardText, value);
    }

    /// 「ResetMotor」命令。
    public ICommand ResetMotorCommand { get; }
    /// 「OpenPermission」命令。
    public ICommand OpenPermissionCommand { get; }
    /// 「ClosePermission」命令。
    public ICommand ClosePermissionCommand { get; }
    /// 「EmergencyStop」命令。
    public ICommand EmergencyStopCommand { get; }
    /// 「ResetEmergency」命令。
    public ICommand ResetEmergencyCommand { get; }
    /// 「LargeScan」命令。
    public ICommand LargeScanCommand { get; }
    /// 「OutputClimb」命令。
    public ICommand OutputClimbCommand { get; }
    /// 「Climb1」命令。
    public ICommand Climb1Command { get; }
    /// 「Climb2」命令。
    public ICommand Climb2Command { get; }
    /// 「Climb3」命令。
    public ICommand Climb3Command { get; }
    /// 「Climb4」命令。
    public ICommand Climb4Command { get; }
    /// 「IOSettings」命令。
    public ICommand IOSettingsCommand { get; }
    /// 「SensorSettings」命令。
    public ICommand SensorSettingsCommand { get; }
    /// 「DeviceParam」命令。
    public ICommand DeviceParamCommand { get; }
    /// 「MotorParam」命令。
    public ICommand MotorParamCommand { get; }
    /// 「FlowSettings」命令。
    public ICommand FlowSettingsCommand { get; }
    /// 「ScanParam」命令。
    public ICommand ScanParamCommand { get; }
    /// 「RefreshSpec」命令。
    public ICommand RefreshSpecCommand { get; }
    /// 「Retest」命令。
    public ICommand RetestCommand { get; }
    /// 「Start」命令。
    public ICommand StartCommand { get; }
    /// 「Stop」命令。
    public ICommand StopCommand { get; }
    /// 「VerifyLinear」命令。
    public ICommand VerifyLinearCommand { get; }
    /// 「VerifyRotary」命令。
    public ICommand VerifyRotaryCommand { get; }

    /// <summary>已与真实轴配置关联的轴（供位置轮询刷新）。</summary>
    private readonly List<AxisControlViewModel> _liveAxes = new();

    private readonly Dispatcher _dispatcher = Dispatcher.CurrentDispatcher;
    private bool _pollingStarted;
    private DispatcherTimer? _pressureTimer;
    private int _pressureBusy;

    /// <summary>电动控制区是否有轴（无配置时显示提示文字）。</summary>
    public bool HasAxes => AxisGroups.Count > 0;

    /// <summary>状态条上的压力读数（如 "12.5 kPa"）。</summary>
    public string PressureText
    {
        get => _pressureText;
        private set => SetProperty(ref _pressureText, value);
    }

    /// <summary>读的是哪个传感器（放在 ToolTip 里）。</summary>
    public string PressureSensorName
    {
        get => _pressureSensorName;
        private set => SetProperty(ref _pressureSensorName, value);
    }

    public bool PressureOk
    {
        get => _pressureOk;
        private set => SetProperty(ref _pressureOk, value);
    }

    public string PressureHint => !_pressureRefreshed
        ? $"正在读取压力…（按传感器设置每 {SensorHub.RefreshIntervalMs} ms 刷新）"
        : string.IsNullOrWhiteSpace(_pressureSensorName)
            ? "没有启用中的压力传感器（到「参数设置 → 传感器参数设置」里加一个，类型选「压力」）"
            : $"压力传感器：{_pressureSensorName}（{(_pressureOk ? "正常" : "读不到，检查卡号/通道/接线")}；每 {SensorHub.RefreshIntervalMs} ms 刷新）";

    /// <summary>主界面「流程」页签用的耦合流程面板（和数据是同一个 CouplingFlowHub）。</summary>
    public CouplingFlowViewModel FlowPanel => _flowPanel ??= new CouplingFlowViewModel();

    /// <summary>Motor.ini 重新载入后，在主线程重建电动控制区。</summary>
    private void OnAxesChanged()
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(new Action(RebuildAxesFromConfig));
            return;
        }

        RebuildAxesFromConfig();
    }

    private void RebuildAxesFromConfig()
    {
        BuildAxes();
        AppendStatus($"电动控制已按 Motor.ini 刷新：{_liveAxes.Count} 个轴");
    }

    /// <summary>
    /// 电动控制区完全由 Motor.ini 的轴配置生成：
    ///   分组名取每轴的“分组”，留空按 直线轴/旋转轴；
    ///   组内按轴号排序，组按组内最小轴号排序；
    ///   新增/删除/改名轴后，保存马达设置会触发 MotionHub.AxesChanged → 这里重建。
    /// </summary>
    private void BuildAxes()
    {
        // 保留界面上已改过的步距/速度/坐标，避免刷新时被重置
        var previous = _liveAxes
            .Where(a => !string.IsNullOrEmpty(a.AxisKey))
            .GroupBy(a => a.AxisKey, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last(), StringComparer.Ordinal);

        _liveAxes.Clear();
        AxisGroups.Clear();

        // 排序：先按「主界面显示序号」（马达设置里配，小的在前），没填的按轴号排在后面。
        var configured = MotionHub.Axes
            .Where(a => a.Enabled && a.Channel is >= 1 and <= MotorConfigValidator.MaxChannel)
            .OrderBy(a => a.SortOrder)
            .ThenBy(a => a.Channel)
            .ToList();

        if (configured.Count == 0)
        {
            AppendStatus("电动控制：未从 Motor.ini 读到轴配置，请到「马达参数设置」里添加轴并保存");
            return;
        }

        foreach (var group in configured.GroupBy(GroupNameOf))
        {
            var items = group.Select(a => CreateAxisVm(a, previous)).ToList();
            AxisGroups.Add(new AxisGroupViewModel($"{group.Key}（{items.Count} 轴）", items));
        }

        StartPositionPolling();
    }

    private static string GroupNameOf(AxisConfig axis)
        => string.IsNullOrWhiteSpace(axis.Group)
            ? (axis.Kind == AxisKind.Rotary ? "旋转轴" : "直线轴")
            : axis.Group.Trim();

    private AxisControlViewModel CreateAxisVm(
        AxisConfig axis, IReadOnlyDictionary<string, AxisControlViewModel> previous)
    {
        var name = string.IsNullOrWhiteSpace(axis.DisplayName) ? axis.Key : axis.DisplayName;

        // 主界面只显示轴名，不再带 “#轴号”（轴号只在马达设置里看）
        // 步距/速度优先用方案里配的「主界面默认步距 / 默认速度」，没配就按老规则推导
        var defaultStep = axis.DefaultStep > 0
            ? axis.DefaultStep
            : Math.Max(0.001, axis.Speeds.StepLow / 1000.0);
        var defaultSpeed = axis.DefaultSpeed > 0
            ? axis.DefaultSpeed
            : Math.Max(1, axis.Speeds.StepHigh);

        var vm = new AxisControlViewModel(
            name,
            axis.UnitText,
            0,
            defaultStep,
            (int)defaultSpeed,
            AppendStatus)
        {
            AxisKey = axis.Key
        };

        if (previous.TryGetValue(axis.Key, out var old))
        {
            vm.Position = old.Position;
            vm.Step = old.Step;
            vm.Speed = old.Speed;
        }

        _liveAxes.Add(vm);
        return vm;
    }

    /// <summary>
    /// 读一次状态条上的压力值：用第一个**启用中的压力传感器**（没有就用第一个启用的传感器）。
    /// 读不到就把原因写进 ToolTip，不会弹框、不打断操作。
    /// </summary>
    private async Task RefreshPressureAsync()
    {
        if (Interlocked.Exchange(ref _pressureBusy, 1) != 0)
            return;

        try
        {
            var sensor = SensorHub.EnabledSensors.FirstOrDefault(s =>
                             string.Equals(s.Kind, SensorKinds.Pressure, StringComparison.OrdinalIgnoreCase))
                         ?? SensorHub.EnabledSensors.FirstOrDefault();

            if (sensor is null)
            {
                PressureSensorName = "";
                PressureOk = false;
                _pressureRefreshed = true;
                PressureText = "—（未配置）";
                OnPropertyChanged(nameof(PressureHint));
                return;
            }

            PressureSensorName = sensor.Name;
            var reading = await SensorService.ReadAsync(sensor).ConfigureAwait(true);
            PressureOk = reading.Ok;
            _pressureRefreshed = true;
            PressureText = reading.Ok
                ? $"{reading.Value:0.##} {sensor.Unit}"
                : "—（读不到）";
            OnPropertyChanged(nameof(PressureHint));
        }
        catch
        {
            PressureOk = false;
            _pressureRefreshed = true;
            PressureText = "—（读不到）";
            OnPropertyChanged(nameof(PressureHint));
        }
        finally
        {
            Interlocked.Exchange(ref _pressureBusy, 0);
        }
    }

    /// <summary>
    /// 主界面压力读数使用「传感器参数设置」里的刷新间隔；保存新间隔后立即调整定时器。
    /// </summary>
    private void StartPressurePolling()
    {
        if (_pressureTimer is not null)
            return;

        _pressureTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(SensorConfig.ClampRefreshInterval(SensorHub.RefreshIntervalMs))
        };
        _pressureTimer.Tick += async (_, _) => await RefreshPressureAsync();
        SensorHub.RefreshIntervalChanged += OnSensorRefreshIntervalChanged;
        _ = RefreshPressureAsync();
        _pressureTimer.Start();
    }

    private void OnSensorRefreshIntervalChanged(int intervalMs)
    {
        if (!_dispatcher.CheckAccess())
        {
            _dispatcher.BeginInvoke(new Action(() => ApplyPressureRefreshInterval(intervalMs)));
            return;
        }

        ApplyPressureRefreshInterval(intervalMs);
    }

    private void ApplyPressureRefreshInterval(int intervalMs)
    {
        var interval = SensorConfig.ClampRefreshInterval(intervalMs);
        if (_pressureTimer is not null)
            _pressureTimer.Interval = TimeSpan.FromMilliseconds(interval);
        OnPropertyChanged(nameof(PressureHint));
    }

    /// <summary>300ms 轮询一次真实位置与限位状态（仅卡就绪时），把点动的乐观显示校正为回读值。</summary>
    private void StartPositionPolling()
    {
        if (_pollingStarted)
            return;

        _pollingStarted = true;
        var timer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(300)
        };

        timer.Tick += async (_, _) =>
        {
            if (Interlocked.Exchange(ref _positionPollBusy, 1) != 0)
                return;

            try
            {
                if (!MotionHub.Ready)
                    return;

                // 配置刷新时 _liveAxes 会被整体替换，用快照避免遍历中集合被修改
                var snapshot = _liveAxes.ToArray();
                if (snapshot.Length == 0)
                    return;

                foreach (var axis in snapshot)
                {
                    if (string.IsNullOrEmpty(axis.AxisKey))
                        continue;

                    var (ok, position) = await MotionHub.Service.ReadPositionAsync(axis.AxisKey);
                    if (ok)
                        axis.Position = position;

                    // 限位状态按正/负分开显示：点动被拒时一眼能看出是哪一侧压住了
                    axis.LimitState = await MotionHub.Service.ReadLimitStateAsync(axis.AxisKey);
                }
            }
            finally
            {
                Interlocked.Exchange(ref _positionPollBusy, 0);
            }
        };

        timer.Start();
    }

    private void NotifyIfAllowed(AwgWpf.Authentication.AppPermission permission, string action)
    {
        if (!AwgWpf.Authentication.PermissionService.Demand(permission, out var denied))
        {
            Notify(denied);
            return;
        }

        Notify(action);
    }

    private void AppendStatus(string message)
        => StatusText = $"{DateTime.Now:HH:mm:ss}  {message}";

    /// <summary>
    /// 马达复位：按轴号顺序依次回零，每轴的“回零方式”（原点/负限位/正限位）取 Motor.ini 配置。
    /// </summary>
    private async Task ResetAllAxesAsync()
    {
        if (!AwgWpf.Authentication.PermissionService.Demand(
                AwgWpf.Authentication.AppPermission.ManualMotion, out var denied))
        {
            AppendStatus(denied);
            return;
        }

        if (_homingAll)
            return;

        if (!MotionHub.Ready)
        {
            AppendStatus("马达复位：运动控制卡未就绪（模拟模式），未下发");
            return;
        }

        // 回零顺序：先按「回零顺序」（马达设置 → 回零设置，小的先回零），没填的按轴号。
        // 现场最常见的用法：Z 填 1 先抬起来，X/Y 填 2/3 再动，避免回零时撞工件/夹具。
        var axes = HomingPlanner.Plan(MotionHub.Axes);

        if (axes.Count == 0)
        {
            AppendStatus("马达复位：没有可回零的轴（请检查 Motor.ini）");
            return;
        }

        var plan = HomingPlanner.Describe(axes);

        // 门禁必须在弹确认框之前置位：MessageBox 会启动嵌套消息循环，
        // 期间用户再点「马达复位」会重入本方法，确认两遍后同一轴被并发回零。
        _homingAll = true;
        var confirm = MessageBox.Show(
            $"将按「回零顺序」对 {axes.Count} 个轴依次回零（顺序可在「马达设置 → 回零设置」里改）：\n{plan}\n\n请确认各轴行程内无人/无异物。是否继续？",
            "马达复位", MessageBoxButton.OKCancel, MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.OK)
        {
            _homingAll = false;
            return;
        }

        if (!MachineOperationCoordinator.TryAcquire("马达复位", MachineOperationKind.Homing,
                out var operation, out var busyReason))
        {
            _homingAll = false;
            AppendStatus("马达复位未执行：" + busyReason);
            return;
        }
        using var operationScope = operation!;

        try
        {
            for (var i = 0; i < axes.Count; i++)
            {
                if (MotionHub.IsEmergencyStop || _softwareEmergencyStop)
                {
                    AppendStatus("马达复位已中断：软件急停生效");
                    return;
                }

                var axis = axes[i];
                AppendStatus($"马达复位 {i + 1}/{axes.Count}：{axis.DisplayName}（{axis.HomeMethodText}）…");

                var result = await MotionHub.Service.HomeAsync(axis.Key);
                if (!result.Success)
                {
                    AppendStatus($"马达复位中断（{axis.DisplayName}）：{result.Message}");
                    return;
                }
            }

            AppendStatus("马达复位完成（全部轴回零成功）");
        }
        finally
        {
            _homingAll = false;
        }
    }

    /// <summary>
    /// 上线验收：直线轴下发 10000（期望实际走 1cm）、旋转轴下发 1（期望实际转 1 度）。
    /// </summary>
    private async Task VerifyAsync(bool rotary)
    {
        if (!AwgWpf.Authentication.PermissionService.Demand(
                AwgWpf.Authentication.AppPermission.ManualMotion, out var denied))
        {
            AppendStatus(denied);
            return;
        }

        var label = rotary ? "旋转轴" : "直线轴";
        var axis = MotionHub.Axes.FirstOrDefault(a => (a.Kind == AxisKind.Rotary) == rotary);
        if (axis is null)
        {
            AppendStatus($"验收：未找到{label}（可能未读取到 Motor.ini 配置）");
            return;
        }

        var value = rotary ? 1.0 : 10000.0;
        var expect = rotary ? "1 度" : "1 cm";
        AppendStatus($"验收开始：{axis.DisplayName}(#{axis.Channel}) 下发 {value:0.###} {axis.UnitText}，期望实际走 {expect}");

        var result = await MotionHub.Service.JogAsync(axis.Key, value, Math.Max(axis.Speeds.StepHigh, 1000));
        AppendStatus(result.Success
            ? $"验收结果 ✔ {result.Message}"
            : $"验收结果 ✖ {result.Message}");
    }

    private async Task InitializeAsync()
    {
        StatusText = "正在连接设备…";
        StartTimeText = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss");
        _startedAt = DateTime.Now;

        var ok = await _device.ConnectAsync().ConfigureAwait(true);
        IsConnected = ok;
        ConnectionText = ok ? "已连接（模拟）" : "未连接";
        StatusText = ok ? "设备就绪" : "设备连接失败";
    }

    private void StartRun()
    {
        if (!AwgWpf.Authentication.PermissionService.Demand(
                AwgWpf.Authentication.AppPermission.StartTest, out var denied))
        {
            AppendStatus(denied);
            return;
        }

        if (_softwareEmergencyStop)
        {
            AppendStatus("软件急停未复位，不能开始");
            return;
        }

        if (_isRunning)
            return;

        _isRunning = true;
        _startedAt = DateTime.Now;
        StartTimeText = _startedAt.ToString("yyyy-MM-dd HH:mm:ss");
        StatusText = "运行中…";
        _ = SetTowerLightAsync(TowerLightState.Running, silent: false);
    }

    private void StopRun()
    {
        if (!_isRunning)
            return;

        _isRunning = false;
        StatusText = "已停止";
        if (!_softwareEmergencyStop)
            _ = SetTowerLightAsync(TowerLightState.Standby, silent: false);
    }

    /// <summary>
    /// 软件急停：立即停止所有轴，锁定点动/回零/定位，三色灯切红灯。
    /// 注意：这是软件层停止，不切断伺服驱动/接触器电源；真正的安全急停必须由硬件安全回路完成。
    /// </summary>
    private async Task EmergencyStopAsync()
    {
        if (_softwareEmergencyStop)
            return;

        _softwareEmergencyStop = true;
        _isRunning = false;
        _alarmLightActive = true;
        MotionHub.SetEmergencyStop(true);
        AppendStatus("软件急停：正在立即停止所有轴…");

        if (MotionHub.CardReady || MotionHub.Ready)
        {
            var stopReport = await MotionStopCoordinator.StopAllImmediateAsync(emergency: true);
            if (!stopReport.Success)
            {
                MotorSafetyHub.WriteLog("!!! " + stopReport.Message + "——请立即拍硬件急停");
                AppendStatus("!!! " + stopReport.Message + "——请立即断硬件电源/拍硬件急停！");
            }
        }

        var lightOk = await SetTowerLightAsync(TowerLightState.Alarm, silent: true);
        AppendStatus("软件急停已生效（轴已急停，运动指令已锁定）" +
                     (lightOk ? "，红灯闪烁（蜂鸣器如已配置则同步响）" : "") +
                     "；排除故障后点「急停复位」");
    }

    /// <summary>解除软件急停：确认安全后恢复运动权限，三色灯回待机（黄）。</summary>
    private async Task ResetEmergencyAsync()
    {
        if (!AwgWpf.Authentication.PermissionService.Demand(
                AwgWpf.Authentication.AppPermission.ResetEmergency, out var denied))
        {
            AppendStatus(denied);
            return;
        }

        if (!_softwareEmergencyStop)
        {
            AppendStatus("当前没有软件急停");
            return;
        }

        var confirm = MessageBox.Show(
            "请确认现场已排除故障、人员已离开危险区域。\n解除软件急停后允许重新点动/回零，是否继续？",
            "急停复位", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
            return;

        _softwareEmergencyStop = false;
        _alarmLightActive = false;
        _flashOn = false;
        _lastAlarmText = "";
        MotionHub.SetEmergencyStop(false);
        await SetTowerLightAsync(TowerLightState.Standby, silent: false);
        AppendStatus("软件急停已复位；请确认各轴状态后再操作");
    }

    /// <summary>切换三色灯；silent=true 时未配置/未就绪不写状态栏。</summary>
    private async Task<bool> SetTowerLightAsync(TowerLightState state, bool silent)
    {
        try
        {
            var result = await IoHub.TowerLight.SetStateAsync(state);
            if (!silent || result.Success)
                AppendStatus(result.Success ? result.Message : $"三色灯：{result.Message}");
            return result.Success;
        }
        catch (Exception ex)
        {
            if (!silent)
                AppendStatus($"三色灯异常：{ex.GetType().Name} - {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// C-ALM / 轴 A-ALM 轮询（500ms）：有报警或软件急停时红灯闪烁并提示；
    /// 报警解除后按运行/停止恢复绿灯/黄灯。
    /// </summary>
    private async Task OnSafetyTickAsync()
    {
        if (Interlocked.Exchange(ref _safetyBusy, 1) != 0)
            return;

        if (!MotionHub.CardReady)
        {
            Interlocked.Exchange(ref _safetyBusy, 0);
            return;
        }

        try
        {
            var alarms = await CollectAlarmsAsync();
            var text = string.Join("；", alarms);

            if (!string.Equals(text, _lastAlarmText, StringComparison.Ordinal))
            {
                if (text.Length > 0)
                    AppendStatus($"检测到报警：{text}（红灯闪烁，蜂鸣器如已配置则同步响）；排除后自动恢复");
                else if (_lastAlarmText.Length > 0 && !_softwareEmergencyStop)
                    AppendStatus("报警已解除");
                _lastAlarmText = text;
            }

            var alarmActive = _softwareEmergencyStop || alarms.Count > 0;
            if (alarmActive)
            {
                _alarmLightActive = true;
                _flashOn = !_flashOn;

                // 闪红：亮/灭交替；Alarm/Off 状态里黄、绿都是灭的
                await IoHub.TowerLight.SetStateAsync(_flashOn ? TowerLightState.Alarm : TowerLightState.Off);
                return;
            }

            if (_alarmLightActive)
            {
                _alarmLightActive = false;
                _flashOn = false;
                await SetTowerLightAsync(_isRunning ? TowerLightState.Running : TowerLightState.Standby, silent: false);
            }
        }
        catch
        {
            // 安全轮询失败不影响主界面
        }
        finally
        {
            Interlocked.Exchange(ref _safetyBusy, 0);
        }
    }

    private async Task<List<string>> CollectAlarmsAsync()
    {
        var alarms = new List<string>();

        // C-ALM：只查有已配置轴的卡
        var cards = MotionHub.Axes
            .Where(a => a.Channel is >= 1 and <= MotorConfigValidator.MaxChannel)
            .Select(a => a.CardNo)
            .Where(c => c > 0)
            .Distinct()
            .OrderBy(c => c);

        foreach (var card in cards)
        {
            var cardAlarm = await IoHub.Service.ReadCardAlarmAsync(card);
            if (cardAlarm == true)
                alarms.Add($"C-ALM 卡{card}");
        }

        // A-ALM：逐轴查询
        foreach (var axis in MotionHub.Axes
                     .Where(a => a.Channel is >= 1 and <= MotorConfigValidator.MaxChannel)
                     .OrderBy(a => a.Channel))
        {
            var axisAlarm = await MotionHub.Service.ReadAlarmAsync(axis.Key);
            if (axisAlarm == true)
                alarms.Add($"{axis.DisplayName} 报警");
        }

        return alarms;
    }

    private void Notify(string action)
        => StatusText = $"{DateTime.Now:HH:mm:ss}  {action}（功能待实现）";

    private void OnClockTick()
    {
        var now = DateTime.Now;
        ClockText = now.ToString("yyyy-MM-dd HH:mm:ss");

        var elapsed = now - _startedAt;
        if (elapsed < TimeSpan.Zero)
            elapsed = TimeSpan.Zero;
        ElapsedText = $"{(int)elapsed.TotalHours:00}:{elapsed.Minutes:00}:{elapsed.Seconds:00}";
    }
}
