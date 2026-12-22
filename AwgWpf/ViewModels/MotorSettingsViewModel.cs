using System.Collections.ObjectModel;
using System.Windows.Input;
using AwgWpf.Motor;
using AwgWpf.Coupling;
using AwgWpf.Motion;

namespace AwgWpf.ViewModels;

/// <summary>马达设置表格中的一行（可编辑），映射到一个 AxisConfig。</summary>
public sealed class AxisConfigRow : ObservableObject
{
    private string _key = "";
    private string _displayName = "";
    private string _group = "";
    private int _channel;
    private string _model = "";
    private double _stepAngle = 1.8;
    private int _subdivision = 8;
    private double _leadMicron;
    private double _gearRatio;
    private bool _invertDirection;
    private HomeMethod _homeMethod = HomeMethod.Origin;
    private int _homeDirection = -1;
    private int _homeMode;
    private double _homeOffset;
    private int _homeOrder;
    private double _homeMaxTravel;
    private bool _homeZeroOnLimit;
    private bool _homeDirectionInvert;
    private bool _limitEnabled;
    private double _limitMin;
    private double _limitMax;
    private int _displayOrder;
    private double _defaultStep;
    private double _defaultSpeed;
    private AxisKind _kind = AxisKind.Linear;
    private string _kindText = "直线";

    public AxisConfigRow() { }

    public AxisConfigRow(AxisConfig c)
    {
        _key = c.Key;
        _displayName = c.DisplayName;
        _group = c.Group;
        _channel = c.Channel;
        _model = c.Model;
        _kind = c.Kind;
        _kindText = AxisKinds.StoredText(c.TypeText, c.Kind);
        _stepAngle = c.StepAngleDeg;
        _subdivision = c.Subdivision;
        _leadMicron = c.LeadMicron;
        _gearRatio = c.GearRatio;
        _invertDirection = c.InvertDirection;
        Speeds = c.Speeds;
        _homeMethod = c.HomeMethod;
        _homeDirection = c.HomeDirection;
        _homeMode = c.HomeMode;
        _homeOffset = c.HomeOffset;
        _homeOrder = c.HomeOrder;
        _homeZeroOnLimit = c.HomeZeroOnLimit;
        _homeDirectionInvert = c.HomeDirectionInvert;
        _homeMaxTravel = c.HomeMaxTravel;
        _limitEnabled = c.Limit.Enabled;
        _limitMin = c.Limit.Min;
        _limitMax = c.Limit.Max;
        _displayOrder = c.DisplayOrder;
        _defaultStep = c.DefaultStep;
        _defaultSpeed = c.DefaultSpeed;
    }

    public AxisSpeeds Speeds { get; set; } = new();

    /// <summary>软限位（工程单位）：由下面三个可编辑字段组合而成。</summary>
    public AxisSoftLimit Limit => new() { Enabled = LimitEnabled, Min = LimitMin, Max = LimitMax };

    /// <summary>是否启用软限位（写入 Motor.ini 的 正限位/负限位）。</summary>
    public bool LimitEnabled
    {
        get => _limitEnabled;
        set
        {
            if (SetProperty(ref _limitEnabled, value))
                OnPropertyChanged(nameof(LimitSummary));
        }
    }

    /// <summary>负限位（工程单位，μm / 度）。</summary>
    public double LimitMin
    {
        get => _limitMin;
        set
        {
            if (SetProperty(ref _limitMin, value))
                OnPropertyChanged(nameof(LimitSummary));
        }
    }

    /// <summary>正限位（工程单位，μm / 度）。</summary>
    public double LimitMax
    {
        get => _limitMax;
        set
        {
            if (SetProperty(ref _limitMax, value))
                OnPropertyChanged(nameof(LimitSummary));
        }
    }

    public string LimitSummary
        => !_limitEnabled
            ? "未启用"
            : _limitMin >= _limitMax
                ? $"范围错误：负 {_limitMin:0.###} ≥ 正 {_limitMax:0.###}"
                : $"{_limitMin:0.###} ~ {_limitMax:0.###}";

    // ---------------- 回零设置 ----------------

    public IReadOnlyList<string> HomeMethodOptions { get; } = new[]
    {
        HomeMethods.OriginText, HomeMethods.NegativeLimitText, HomeMethods.PositiveLimitText
    };

    public IReadOnlyList<string> HomeDirectionOptions { get; } = new[] { "负向", "正向" };

    public IReadOnlyList<string> HomeModeOptions { get; } = new[]
    {
        "0 原点信号立即停", "1 原点信号减速停", "2 Z脉冲立即停", "3 原点+Z停"
    };

    /// <summary>回零方式（下拉框绑定字符串）。</summary>
    public string HomeMethodText
    {
        get => HomeMethods.ToText(_homeMethod);
        set
        {
            var method = HomeMethods.Parse(value);
            if (_homeMethod == method)
                return;

            _homeMethod = method;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsOriginHoming));
            OnPropertyChanged(nameof(HomeSummary));
        }
    }

    /// <summary>只有“走原点”才需要回零方向 / 回原点模式。</summary>
    public bool IsOriginHoming => _homeMethod == HomeMethod.Origin;

    /// <summary>原点回零方向（下拉框绑定字符串）。</summary>
    public string HomeDirectionText
    {
        get => HomeMethods.DirectionToText(_homeDirection);
        set
        {
            var direction = HomeMethods.DirectionFromText(value);
            if (_homeDirection == direction)
                return;

            _homeDirection = direction;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HomeSummary));
        }
    }

    /// <summary>卡的回原点模式 0~3（下拉框绑定字符串）。</summary>
    public string HomeModeOption
    {
        get => HomeModeOptions[Math.Clamp(_homeMode, 0, HomeModeOptions.Count - 1)];
        set
        {
            var index = HomeModeOptions.ToList().IndexOf(value);
            if (index < 0 || _homeMode == index)
                return;

            _homeMode = index;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HomeSummary));
        }
    }

    /// <summary>回零速度（pps），落到 ini 的“复位速度_高速”。</summary>
    public double HomeSpeed
    {
        get => Speeds.HomeHigh;
        set
        {
            if (Math.Abs(Speeds.HomeHigh - value) < 1e-9)
                return;

            Speeds = Speeds with { HomeHigh = value };
            OnPropertyChanged();
            OnPropertyChanged(nameof(HomeSummary));
        }
    }
    /// <summary>
    /// 马达复位（全部回零）的执行顺序：小的先回零，0 = 按轴号。
    /// 把 Z 填 1、X/Y 填 2/3，就能先抬 Z 再动 XY，避免撞机。
    /// </summary>
    public int HomeOrder
    {
        get => _homeOrder;
        set
        {
            var order = value < 0 ? 0 : value;
            if (SetProperty(ref _homeOrder, order))
                OnPropertyChanged(nameof(HomeSummary));
        }
    }

    /// <summary>回限位时已经压在该侧限位上：直接清零（true）还是先反向退开再压（false）。</summary>
    public bool HomeZeroOnLimit
    {
        get => _homeZeroOnLimit;
        set
        {
            if (SetProperty(ref _homeZeroOnLimit, value))
                OnPropertyChanged(nameof(HomeSummary));
        }
    }

    /// <summary>回零方向再反一次（只影响回零，不影响点动/定位）。</summary>
    public bool HomeDirectionInvert
    {
        get => _homeDirectionInvert;
        set
        {
            if (SetProperty(ref _homeDirectionInvert, value))
                OnPropertyChanged(nameof(HomeSummary));
        }
    }

    /// <summary>找到 Home 后相对位移（正负号=方向）。</summary>
    public double HomeOffset
    {
        get => _homeOffset;
        set
        {
            if (Math.Abs(_homeOffset - value) < 1e-9)
                return;

            _homeOffset = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HomeSummary));
        }
    }

    /// <summary>本轴回零行程保护（0 = 默认：直线 60mm、旋转 720°）。</summary>
    public double HomeMaxTravel
    {
        get => _homeMaxTravel;
        set
        {
            if (Math.Abs(_homeMaxTravel - value) < 1e-9)
                return;

            _homeMaxTravel = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(HomeSummary));
        }
    }

    private string TravelText() => _homeMaxTravel > 0 ? $"，行程保护 {_homeMaxTravel:0.###}" : "";
    /// <summary>回零说明（只读列）。</summary>
    public string HomeSummary => _homeMethod switch
    {
        HomeMethod.NegativeLimit => $"回负限位后清零（起步压着负限位就直接清零），偏移 {_homeOffset:0.###}" + TravelText() + (_homeOrder > 0 ? $"，第 {_homeOrder} 个回零" : ""),
        HomeMethod.PositiveLimit => $"回正限位后清零（起步压着正限位就直接清零），偏移 {_homeOffset:0.###}" + TravelText() + (_homeOrder > 0 ? $"，第 {_homeOrder} 个回零" : ""),
        _ => $"走原点（{HomeMethods.DirectionToText(_homeDirection)}），模式 {Math.Clamp(_homeMode, 0, 3)}，偏移 {_homeOffset:0.###}" + TravelText() + (_homeOrder > 0 ? $"，第 {_homeOrder} 个回零" : "")
    };

    public IReadOnlyList<string> ModelOptions => AxisModelPresets.All.Select(p => p.Model).ToList();

    public string Key
    {
        get => _key;
        set => SetProperty(ref _key, value);
    }

    public string DisplayName
    {
        get => _displayName;
        set { if (SetProperty(ref _displayName, value)) OnPropertyChanged(nameof(RowTitle)); }
    }

    /// <summary>主界面电动控制区的分组名；留空按 直线轴 / 旋转轴 自动分组。</summary>
    public string Group
    {
        get => _group;
        set => SetProperty(ref _group, value);
    }

    public string RowTitle => string.IsNullOrWhiteSpace(DisplayName) ? Key : DisplayName;

    // ---------------- 主界面显示 ----------------

    /// <summary>主界面「电动控制」区的显示序号：小的排前面；0 = 按轴号排。</summary>
    public int DisplayOrder
    {
        get => _displayOrder;
        set => SetProperty(ref _displayOrder, value < 0 ? 0 : value);
    }

    /// <summary>主界面点动默认步距（工程单位 μm / 度）；0 = 自动（步进_低速÷1000）。</summary>
    public double DefaultStep
    {
        get => _defaultStep;
        set => SetProperty(ref _defaultStep, value < 0 ? 0 : value);
    }

    /// <summary>主界面点动默认速度（pps）；0 = 自动（步进_高速）。</summary>
    public double DefaultSpeed
    {
        get => _defaultSpeed;
        set => SetProperty(ref _defaultSpeed, value < 0 ? 0 : value);
    }

    public int Channel
    {
        get => _channel;
        set { if (SetProperty(ref _channel, value)) RaiseDerived(); }
    }

    /// <summary>选择型号 → 自动带出步距角 / 默认细分 / 类型。</summary>
    public string Model
    {
        get => _model;
        set
        {
            if (!SetProperty(ref _model, value))
                return;

            var preset = AxisModelPresets.Find(value);
            if (preset is not null)
            {
                if (string.IsNullOrWhiteSpace(_kindText) || _kindText is "直线" or "旋转")
                    SetKind(preset.Kind, AxisKinds.DefaultText(preset.Kind));
                StepAngleDeg = preset.StepAngleDeg;
                Subdivision = preset.Subdivision;
                if (preset.LeadMicron > 0) LeadMicron = preset.LeadMicron;
                if (preset.GearRatio > 0) GearRatio = preset.GearRatio;
            }

            RaiseDerived();
        }
    }

    public double StepAngleDeg
    {
        get => _stepAngle;
        set { if (SetProperty(ref _stepAngle, value)) RaiseDerived(); }
    }

    public int Subdivision
    {
        get => _subdivision;
        set { if (SetProperty(ref _subdivision, value)) RaiseDerived(); }
    }

    public double LeadMicron
    {
        get => _leadMicron;
        set { if (SetProperty(ref _leadMicron, value)) RaiseDerived(); }
    }

    public double GearRatio
    {
        get => _gearRatio;
        set { if (SetProperty(ref _gearRatio, value)) RaiseDerived(); }
    }

    public bool InvertDirection
    {
        get => _invertDirection;
        set => SetProperty(ref _invertDirection, value);
    }

    public AxisConfig ToConfig() => new()
    {
        Key = Key,
        DisplayName = string.IsNullOrWhiteSpace(DisplayName) ? Key : DisplayName,
        Group = Group?.Trim() ?? "",
        Channel = Channel,
        InvertDirection = InvertDirection,
        Model = Model,
        Kind = _kind,
        TypeText = KindText,
        StepAngleDeg = StepAngleDeg,
        Subdivision = Subdivision <= 0 ? 1 : Subdivision,
        LeadMicron = LeadMicron,
        GearRatio = GearRatio,
        Speeds = Speeds,
        HomeMethod = _homeMethod,
        HomeDirection = _homeDirection,
        HomeMode = _homeMode,
        HomeOffset = _homeOffset,
        HomeOrder = _homeOrder,
        HomeZeroOnLimit = _homeZeroOnLimit,
        HomeDirectionInvert = _homeDirectionInvert,
        HomeMaxTravel = _homeMaxTravel,
        DisplayOrder = _displayOrder,
        DefaultStep = _defaultStep,
        DefaultSpeed = _defaultSpeed,
        Limit = Limit
    };

    public IReadOnlyList<string> KindOptions { get; } = new[] { "直线", "旋转" };

    /// <summary>内部运动语义：直线/旋转，由自由填写的类型文本解析得到。</summary>
    public AxisKind Kind => _kind;

    /// <summary>可自由编辑的类型文本；包含“旋转/角度/θ”等时按旋转轴处理，包含“直线/线性”等时按直线轴处理。</summary>
    public string KindText
    {
        get => _kindText;
        set
        {
            var text = value ?? "";
            if (!SetProperty(ref _kindText, text))
                return;

            _kind = AxisKinds.Resolve(text, _kind);
            RaiseDerived();
        }
    }

    private void SetKind(AxisKind kind, string text)
    {
        var changed = _kind != kind || !string.Equals(_kindText, text, StringComparison.Ordinal);
        _kind = kind;
        _kindText = text;
        if (!changed)
            return;

        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(KindText));
        RaiseDerived();
    }

    /// <summary>工程单位：直线 μm / 旋转 度。</summary>
    public string UnitText => Kind == AxisKind.Rotary ? "度" : "μm";

    public string PrecisionText
    {
        get
        {
            var c = ToConfig();
            return c.IsCalibrated ? $"{c.PulsePerUnit:0.#####} {c.UnitText}/脉冲" : "未标定";
        }
    }

    /// 状态栏文本。
    public string StatusText => ToConfig().IsCalibrated ? "已标定" : "未标定";

    /// <summary>型号库变化后刷新“型号下拉 / 类型 / 精度”。</summary>
    public void RefreshModelDependent()
    {
        OnPropertyChanged(nameof(ModelOptions));
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(KindText));
        RaiseDerived();
    }

    private void RaiseDerived()
    {
        OnPropertyChanged(nameof(PrecisionText));
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(Kind));
        OnPropertyChanged(nameof(KindText));
        OnPropertyChanged(nameof(UnitText));
    }
}

/// <summary>马达设置窗口的 ViewModel。</summary>
public sealed class MotorSettingsViewModel : ObservableObject
{
    private readonly MotorConfigStore _store;
    private AxisConfigRow? _selectedRow;
    private string _validationText = "";

    public MotorSettingsViewModel()
        : this(new MotorConfigStore(MotorConfigStore.DefaultPath)) { }

    public MotorSettingsViewModel(MotorConfigStore store)
    {
        _store = store;
        AddAxisCommand = new RelayCommand(AddAxis);
        DeleteAxisCommand = new RelayCommand(DeleteAxis, () => SelectedRow is not null);
        SaveCommand = new RelayCommand(() => Save());
        ReloadCommand = new RelayCommand(Load);
        Load();
        LoadSafety();
        LoadModelRows();
        LoadInterlockRows();
    }

    private MotionDebugViewModel? _debug;

    /// <summary>「调试」页：只试速度模式，不写配置。第一次切到该页时才创建。</summary>
    public MotionDebugViewModel Debug => _debug ??= new MotionDebugViewModel();

    // ---------------- 安全设置：移动到指定耦合位置前先顶 Z 限位 ----------------

    private bool _zLiftEnabled;
    private string _zPositionScopeText = "除了下列位置都生效";
    private string _zPositionsText = "光斑仪耦合位";
    private double _zLiftSpeedPps = 3000;
    private int _zLiftTimeoutMs = 15000;
    private string _zLiftStatus = "";

    public ObservableCollection<ZLiftAxisRow> ZLiftAxisRows { get; } = new();

    public IReadOnlyList<string> ZPositionScopeOptions { get; } = new[] { "所有耦合位置都生效", "只在下列位置生效", "除了下列位置都生效" };

    public IReadOnlyList<string> ZAxisDirectionOptions { get; } = new[] { "正限位", "负限位" };

    public IReadOnlyList<string> SafetyAxisOptions => Rows.Select(r => r.DisplayName).ToList();

    /// <summary>启用 Z 轴抬升。</summary>
    public bool ZLiftEnabled
    {
        get => _zLiftEnabled;
        set
        {
            if (!SetProperty(ref _zLiftEnabled, value))
                return;
            OnPropertyChanged(nameof(ZLiftSummary));
        }
    }

    /// <summary>作用范围：全部 / 只在下列 / 除了下列。</summary>
    public string ZPositionScopeText
    {
        get => _zPositionScopeText;
        set
        {
            if (!SetProperty(ref _zPositionScopeText, value))
                return;
            OnPropertyChanged(nameof(ZLiftSummary));
        }
    }

    /// <summary>位置名单（分号分隔）。</summary>
    public string ZPositionsText
    {
        get => _zPositionsText;
        set
        {
            if (!SetProperty(ref _zPositionsText, value ?? ""))
                return;
            OnPropertyChanged(nameof(ZLiftSummary));
        }
    }

    public double ZLiftSpeedPps
    {
        get => _zLiftSpeedPps;
        set => SetProperty(ref _zLiftSpeedPps, value);
    }

    public int ZLiftTimeoutMs
    {
        get => _zLiftTimeoutMs;
        set => SetProperty(ref _zLiftTimeoutMs, value);
    }

    public string ZLiftStatus
    {
        get => _zLiftStatus;
        set => SetProperty(ref _zLiftStatus, value);
    }

    public string ZLiftSummary => MotorSafetyHub.Config.Summary;

    public string SafetyConfigPath => MotorSafetyHub.ConfigPath;

    /// <summary>位置名单勾选项（来自系统里已有的耦合位置，不用手打）。</summary>
    public ObservableCollection<PositionChoiceRow> PositionChoices { get; } = new();

    /// <summary>从系统耦合位置重新加载勾选项（保留当前勾选状态）。</summary>
    public void RefreshPositionChoices()
    {
        var selected = SplitPositions(ZPositionsText);

        PositionChoices.Clear();

        foreach (var position in CouplingHub.Positions)
        {
            var row = new PositionChoiceRow(position.Name,
                selected.Contains(position.Name, StringComparer.OrdinalIgnoreCase));
            row.SelectionChanged = OnPositionChoiceChanged;
            PositionChoices.Add(row);
        }

        // 配置里有、但系统里已经没有的位置也列出来（标出来，避免“静默失效”）
        foreach (var name in selected.Where(n => !PositionChoices.Any(c =>
                     string.Equals(c.Name, n, StringComparison.OrdinalIgnoreCase))))
        {
            var row = new PositionChoiceRow(name, true) { Missing = true };
            row.SelectionChanged = OnPositionChoiceChanged;
            PositionChoices.Add(row);
        }

        OnPropertyChanged(nameof(PositionChoices));
        OnPropertyChanged(nameof(ZPositionPickSummary));
    }

    private void OnPositionChoiceChanged()
    {
        _zPositionsText = string.Join(";", PositionChoices.Where(c => c.IsSelected).Select(c => c.Name));
        OnPropertyChanged(nameof(ZPositionsText));
        OnPropertyChanged(nameof(ZPositionPickSummary));
    }

    /// <summary>勾选后的说明（界面上显示“哪些位置会生效”）。</summary>
    public string ZPositionPickSummary
    {
        get
        {
            var picked = PositionChoices.Where(c => c.IsSelected).Select(c => c.Name).ToList();
            if (picked.Count == 0)
                return "（没有勾选任何位置）";

            return ZPositionScopeText switch
            {
                "只在下列位置生效" => $"只在 {picked.Count} 个位置生效：{string.Join("、", picked)}",
                "除了下列位置都生效" => $"除这 {picked.Count} 个位置外都生效：{string.Join("、", picked)}",
                _ => "所有耦合位置都生效（勾选不影响）"
            };
        }
    }

    private static List<string> SplitPositions(string? text)
        => (text ?? "")
            .Split(new[] { ';', ',', '，', '|' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToList();

    public void AddZLiftAxisRow()
    {
        ZLiftAxisRows.Add(new ZLiftAxisRow("", 1));
        OnPropertyChanged(nameof(ZLiftSummary));
    }

    public void RemoveZLiftAxisRow(ZLiftAxisRow? row)
    {
        if (row is null)
            return;

        ZLiftAxisRows.Remove(row);
        OnPropertyChanged(nameof(ZLiftSummary));
    }

    private void LoadSafety()
    {
        var config = MotorSafetyHub.Config;
        _zLiftEnabled = config.ZLiftEnabled;
        _zPositionScopeText = config.PositionScopeText;
        _zPositionsText = config.PositionsText;
        _zLiftSpeedPps = config.LiftSpeedPps;
        _zLiftTimeoutMs = config.LiftTimeoutMs;

        ZLiftAxisRows.Clear();
        foreach (var axis in config.LiftAxes)
            ZLiftAxisRows.Add(new ZLiftAxisRow(axis.AxisName, axis.Direction){ Enabled = axis.Enabled });

        OnPropertyChanged(nameof(ZLiftEnabled));
        OnPropertyChanged(nameof(ZPositionScopeText));
        OnPropertyChanged(nameof(ZPositionsText));
        OnPropertyChanged(nameof(ZLiftSpeedPps));
        OnPropertyChanged(nameof(ZLiftTimeoutMs));
        OnPropertyChanged(nameof(ZLiftSummary));
        OnPropertyChanged(nameof(SafetyAxisOptions));
        RefreshPositionChoices();
        ZLiftStatus = $"安全配置：{MotorSafetyHub.ConfigPath}";
    }

    /// <summary>保存安全设置。</summary>
    public bool SaveSafety()
    {
        var axes = ZLiftAxisRows
            .Where(r => !string.IsNullOrWhiteSpace(r.AxisNameText))
            .Select(r => new ZLiftAxisSetting
            {
                AxisName = MotorSafetyHub.NormalizeAxisName(r.AxisNameText),
                Direction = r.DirectionText == "负限位" ? -1 : 1,
                Enabled = r.Enabled
            })
            .ToList();

        if (ZLiftEnabled && axes.Count == 0)
        {
            ZLiftStatus = "启用了 Z 轴抬升，但一根 Z 轴都没配";
            return false;
        }

        var scope = ZPositionScopeText switch
        {
            "只在下列位置生效" => 1,
            "除了下列位置都生效" => 2,
            _ => 0
        };

        if (scope != 0 && string.IsNullOrWhiteSpace(ZPositionsText))
        {
            ZLiftStatus = "选了按位置生效，但位置名单是空的";
            return false;
        }

        try
        {
            MotorSafetyHub.Update(new MotorSafetyConfig
            {
                ZLiftEnabled = ZLiftEnabled,
                PositionScope = scope,
                PositionsText = ZPositionsText.Trim(),
                LiftAxes = axes,
                LiftSpeedPps = ZLiftSpeedPps,
                LiftTimeoutMs = ZLiftTimeoutMs,
                RestoreZAfter = false
            });

            LoadSafety();
            ZLiftStatus = $"已保存到 {MotorSafetyHub.ConfigPath}：{MotorSafetyHub.Config.Summary}";
            return true;
        }
        catch (Exception ex)
        {
            ZLiftStatus = $"保存失败：{ex.Message}";
            return false;
        }
    }


    public ObservableCollection<AxisConfigRow> Rows { get; } = new();

    public string ConfigPath => _store.Path;

    public AxisConfigRow? SelectedRow
    {
        get => _selectedRow;
        set => SetProperty(ref _selectedRow, value);
    }

    public string ValidationText
    {
        get => _validationText;
        set => SetProperty(ref _validationText, value);
    }

    /// 「AddAxis」命令。
    public ICommand AddAxisCommand { get; }
    /// 「DeleteAxis」命令。
    public ICommand DeleteAxisCommand { get; }
    /// 「Save」命令。
    public ICommand SaveCommand { get; }
    /// 「Reload」命令。
    public ICommand ReloadCommand { get; }

    /// 加载数据。
    public void Load()
    {
        Rows.Clear();
        foreach (var axis in _store.Load().OrderBy(a => a.Channel))
            Rows.Add(new AxisConfigRow(axis));

        SelectedRow = Rows.FirstOrDefault();
        Validate();
    }

    /// 保存数据/结果。
    public bool Save()
    {
        var report = MotorConfigValidator.Validate(Rows.Select(r => r.ToConfig()).ToList());
        Validate();

        if (report.HasError)
            return false;

        _store.Save(Rows.Select(r => r.ToConfig()));
        return true;
    }

    /// 校验当前配置。
    public void Validate()
    {
        var report = MotorConfigValidator.Validate(Rows.Select(r => r.ToConfig()).ToList());
        var sb = new System.Text.StringBuilder();
        sb.Append($"共 {Rows.Count} 轴  ");
        sb.Append(report.HasError ? $"错误 {report.Errors.Count} 项  " : "校验通过  ");
        sb.Append($"警告 {report.Warnings.Count} 项");
        if (report.Errors.Count > 0)
            sb.Append("\n" + string.Join("\n", report.Errors.Take(3)));
        ValidationText = sb.ToString();
    }

    // ---------------- 型号设置 ----------------

    public ObservableCollection<AxisModelRow> ModelRows { get; } = new();

    private AxisModelRow? _selectedModelRow;

    public AxisModelRow? SelectedModelRow
    {
        get => _selectedModelRow;
        set => SetProperty(ref _selectedModelRow, value);
    }

    private string _modelStatusText = "";

    public string ModelStatusText
    {
        get => _modelStatusText;
        set => SetProperty(ref _modelStatusText, value);
    }

    /// 加载ModelRows。
    public void LoadModelRows()
    {
        ModelRows.Clear();
        foreach (var preset in AxisModelCatalog.All)
            ModelRows.Add(new AxisModelRow(preset));

        SelectedModelRow = ModelRows.FirstOrDefault();
        ModelStatusText = $"共 {ModelRows.Count} 个型号（{AxisModelCatalog.ConfigPath}）";
    }

    public AxisModelRow AddModelRow()
    {
        var index = 1;
        while (ModelRows.Any(r => string.Equals(r.Model, $"新型号{index}", StringComparison.OrdinalIgnoreCase)))
            index++;

        var row = new AxisModelRow(new AxisModelPreset
        {
            Model = $"新型号{index}",
            Kind = AxisKind.Linear,
            PulseFactor = 1,
            StepAngleDeg = 1.8,
            Subdivision = 8
        });
        ModelRows.Add(row);
        SelectedModelRow = row;
        ModelStatusText = $"已新增「{row.Model}」，请填写换算系数（脉冲/单位）后保存";
        return row;
    }

    public void DeleteModelRow()
    {
        if (SelectedModelRow is null)
            return;

        var index = ModelRows.IndexOf(SelectedModelRow);
        ModelRows.Remove(SelectedModelRow);
        SelectedModelRow = ModelRows.Count > 0 ? ModelRows[Math.Min(index, ModelRows.Count - 1)] : null;
        ModelStatusText = "已删除一行，点「保存型号」后生效";
    }

    /// <summary>恢复成内置默认型号表（只改界面，点保存才写文件）。</summary>
    public void ResetModelRows()
    {
        ModelRows.Clear();
        foreach (var preset in AxisModelCatalog.CreateBuiltIn())
            ModelRows.Add(new AxisModelRow(preset));

        SelectedModelRow = ModelRows.FirstOrDefault();
        ModelStatusText = "已载入内置默认型号表，点「保存型号」后生效";
    }

    public bool SaveModels()
    {
        var presets = new List<AxisModelPreset>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var row in ModelRows)
        {
            if (!row.TryToPreset(out var preset, out var error))
            {
                ModelStatusText = error;
                return false;
            }

            if (!names.Add(preset.Model))
            {
                ModelStatusText = $"型号名称重复：「{preset.Model}」（型号名会被 Motor.ini 引用，必须唯一）";
                return false;
            }

            presets.Add(preset);
        }

        if (presets.Count == 0)
        {
            ModelStatusText = "至少需要一个型号";
            return false;
        }

        AxisModelCatalog.Save(presets);

        // 型号/系数改了，轴列表里的“型号下拉 / 精度”要跟着刷新
        foreach (var row in Rows)
            row.RefreshModelDependent();
        Validate();

        ModelStatusText = $"已保存 {presets.Count} 个型号到 {AxisModelCatalog.ConfigPath}";
        return true;
    }

    // ---------------- 逻辑限位 ----------------

    public ObservableCollection<InterlockRuleRow> InterlockRows { get; } = new();

    /// <summary>当前选中规则的条件（且/或 组合，可多条）。</summary>
    public ObservableCollection<InterlockConditionRow> ConditionRows { get; } = new();

    private InterlockRuleRow? _selectedInterlockRow;

    public InterlockRuleRow? SelectedInterlockRow
    {
        get => _selectedInterlockRow;
        set
        {
            if (!SetProperty(ref _selectedInterlockRow, value))
                return;

            LoadConditionRows();
        }
    }

    private string _interlockStatusText = "";

    public string InterlockStatusText
    {
        get => _interlockStatusText;
        set => SetProperty(ref _interlockStatusText, value);
    }

    /// 加载InterlockRows。
    public void LoadInterlockRows()
    {
        InterlockRows.Clear();
        foreach (var rule in AxisInterlockHub.Rules)
            InterlockRows.Add(new InterlockRuleRow(rule.Clone()));

        SelectedInterlockRow = InterlockRows.FirstOrDefault();
        InterlockStatusText = InterlockRows.Count == 0
            ? "还没有逻辑限位。例：相机不在上点胶位时，禁止 IO 输出「点胶气缸上」"
            : $"共 {InterlockRows.Count} 条规则（{AxisInterlockHub.ConfigPath}）";
    }

    /// <summary>把选中规则的条件载入子表。</summary>
    public void LoadConditionRows()
    {
        ConditionRows.Clear();
        if (_selectedInterlockRow is null)
            return;

        foreach (var condition in _selectedInterlockRow.Rule.Conditions)
            ConditionRows.Add(new InterlockConditionRow(condition));
    }

    public InterlockConditionRow? AddCondition()
    {
        if (_selectedInterlockRow is null)
            return null;

        var condition = new InterlockConditionItem
        {
            Condition = InterlockCondition.InRange,
            Tolerance = 100,
            RangeMin = -500,
            RangeMax = 500
        };

        // 默认带上第一根轴，省得全空
        var firstAxis = Motion.MotionHub.Axes.FirstOrDefault();
        if (firstAxis is not null)
            condition.AxisKey = firstAxis.Key;

        _selectedInterlockRow.Rule.AddCondition(condition);
        LoadConditionRows();
        _selectedInterlockRow.Refresh();
        InterlockStatusText = "已新增一个条件，选条件轴/条件类型并填参数后点「保存规则」";
        return ConditionRows.LastOrDefault();
    }

    public void RemoveCondition(InterlockConditionRow? row)
    {
        if (_selectedInterlockRow is null || row is null)
            return;

        var index = ConditionRows.IndexOf(row);
        _selectedInterlockRow.Rule.RemoveConditionAt(index);
        LoadConditionRows();
        _selectedInterlockRow.Refresh();
        InterlockStatusText = "已删除一个条件，点「保存规则」后生效";
    }

    public void MoveCondition(InterlockConditionRow? row, int delta)
    {
        if (_selectedInterlockRow is null || row is null)
            return;

        var index = ConditionRows.IndexOf(row);
        var target = index + delta;
        if (target < 0 || target >= ConditionRows.Count)
            return;

        var items = _selectedInterlockRow.Rule.Conditions.ToList();
        var condition = items[index];
        items.RemoveAt(index);
        items.Insert(target, condition);

        _selectedInterlockRow.Rule.ClearConditions();
        foreach (var item in items)
            _selectedInterlockRow.Rule.AddCondition(item);

        LoadConditionRows();
        _selectedInterlockRow.Refresh();
    }

    public InterlockRuleRow AddInterlockRow()
    {
        var rule = new AxisInterlockRule
        {
            Name = "新逻辑限位",
            Enabled = true,
            Combine = InterlockCombine.All,
            TargetKind = InterlockTargetKind.IoOutput
        };

        // 先给一个空条件，省得用户找不到“条件”在哪
        rule.AddCondition(new InterlockConditionItem { Condition = InterlockCondition.AtPosition, Tolerance = 100 });

        var row = new InterlockRuleRow(rule);
        InterlockRows.Add(row);
        SelectedInterlockRow = row;
        InterlockStatusText = "已新增一条规则：在下方条件表里选条件轴/条件并填参数，再选保护对象后保存";
        return row;
    }

    public void DeleteInterlockRow()
    {
        if (SelectedInterlockRow is null)
            return;

        var index = InterlockRows.IndexOf(SelectedInterlockRow);
        InterlockRows.Remove(SelectedInterlockRow);
        SelectedInterlockRow = InterlockRows.Count > 0
            ? InterlockRows[Math.Min(index, InterlockRows.Count - 1)]
            : null;
        InterlockStatusText = "已删除一条规则，点「保存规则」后生效";
    }

    public bool SaveInterlocks()
    {
        var rules = new List<AxisInterlockRule>();
        foreach (var row in InterlockRows)
        {
            var rule = row.Rule;
            if (string.IsNullOrWhiteSpace(rule.TargetName))
            {
                InterlockStatusText = $"规则「{rule.Name}」没有选择保护对象（IO 输出/轴）";
                return false;
            }

            if (rule.ConditionCount == 0)
            {
                InterlockStatusText = $"规则「{rule.Name}」没有配置任何条件（至少一条）";
                return false;
            }

            for (var i = 0; i < rule.Conditions.Count; i++)
            {
                var condition = rule.Conditions[i];
                var prefix = $"规则「{rule.Name}」条件 {i + 1}";

                if (string.IsNullOrWhiteSpace(condition.AxisKey))
                {
                    InterlockStatusText = prefix + "：没有选择条件轴";
                    return false;
                }

                if (rule.TargetKind == InterlockTargetKind.Axis &&
                    string.Equals(condition.AxisKey, rule.TargetName, StringComparison.OrdinalIgnoreCase))
                {
                    InterlockStatusText = prefix + $"：用「{condition.AxisDisplayName}」自己保护自己，没有意义";
                    return false;
                }

                if (condition.IsRangeCondition)
                {
                    if (!double.IsFinite(condition.RangeMin) || !double.IsFinite(condition.RangeMax))
                    {
                        InterlockStatusText = prefix + "：坐标区间下限/上限不是有效数字";
                        return false;
                    }

                    // 下限比上限大时自动对调，避免存进去一条永远不成立/永远成立的规则
                    if (condition.RangeMin > condition.RangeMax)
                        (condition.RangeMin, condition.RangeMax) = (condition.RangeMax, condition.RangeMin);
                }
                else if (!string.IsNullOrWhiteSpace(condition.PositionName) &&
                         !Coupling.CouplingHub.Positions.Any(p =>
                             string.Equals(p.Name, condition.PositionName, StringComparison.OrdinalIgnoreCase)))
                {
                    InterlockStatusText = prefix + $"：参考位置「{condition.PositionName}」已不存在，请重新选择";
                    return false;
                }
            }

            rules.Add(rule.Clone());
            row.Refresh();
        }

        AxisInterlockHub.Update(rules);
        InterlockStatusText = $"已保存 {rules.Count} 条逻辑限位到 {AxisInterlockHub.ConfigPath}";
        return true;
    }

    private void AddAxis()
    {
        var used = Rows.Select(r => r.Channel).ToHashSet();
        var free = Enumerable.Range(1, MotorConfigValidator.MaxChannel).FirstOrDefault(c => !used.Contains(c));

        // 段名（Key）不能重复，否则写回 Motor.ini 会出现两个同名段
        var index = 1;
        while (Rows.Any(r => string.Equals(r.Key, $"Axis {index}", StringComparison.Ordinal)))
            index++;

        var row = new AxisConfigRow(new AxisConfig
        {
            Key = $"Axis {index}",
            DisplayName = $"自定义{index}",
            Channel = free,
            Model = "2相",
            StepAngleDeg = 1.8,
            Subdivision = 8
        });
        Rows.Add(row);
        SelectedRow = row;
        Validate();
    }

    private void DeleteAxis()
    {
        if (SelectedRow is null)
            return;

        var index = Rows.IndexOf(SelectedRow);
        Rows.Remove(SelectedRow);
        SelectedRow = Rows.Count > 0 ? Rows[Math.Min(index, Rows.Count - 1)] : null;
        Validate();
    }
}

/// <summary>「型号设置」表格的一行（型号 + 换算系数等）。</summary>
public sealed class AxisModelRow : ObservableObject
{
    private string _model = "";
    private string _kind = "直线";
    private string _pulseFactor = "1";
    private string _stepAngle = "1.8";
    private string _subdivision = "8";
    private string _lead = "0";
    private string _gear = "0";
    private string _note = "";

    public AxisModelRow() { }

    public AxisModelRow(AxisModelPreset preset)
    {
        _model = preset.Model;
        _kind = AxisKinds.StoredText(preset.TypeText, preset.Kind);
        _pulseFactor = preset.PulseFactor.ToString("0.########", System.Globalization.CultureInfo.CurrentCulture);
        _stepAngle = preset.StepAngleDeg.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);
        _subdivision = preset.Subdivision.ToString();
        _lead = preset.LeadMicron.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);
        _gear = preset.GearRatio.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);
        _note = preset.Note;
    }

    public IReadOnlyList<string> KindOptions { get; } = new[] { "直线", "旋转" };

    public string Model
    {
        get => _model;
        set => SetProperty(ref _model, value ?? "");
    }

    public string KindText
    {
        get => _kind;
        set => SetProperty(ref _kind, value ?? "");
    }

    /// <summary>换算系数（脉冲/单位）。</summary>
    public string PulseFactorText
    {
        get => _pulseFactor;
        set => SetProperty(ref _pulseFactor, value ?? "");
    }

    public string StepAngleText
    {
        get => _stepAngle;
        set => SetProperty(ref _stepAngle, value ?? "");
    }

    public string SubdivisionText
    {
        get => _subdivision;
        set => SetProperty(ref _subdivision, value ?? "");
    }

    public string LeadText
    {
        get => _lead;
        set => SetProperty(ref _lead, value ?? "");
    }

    public string GearText
    {
        get => _gear;
        set => SetProperty(ref _gear, value ?? "");
    }

    public string Note
    {
        get => _note;
        set => SetProperty(ref _note, value ?? "");
    }

    /// <summary>每脉冲对应的工程单位（只是给人看的参考值）。</summary>
    public string PerPulseText
        => TryParse(PulseFactorText, out var factor) && factor > 0
            ? $"{1 / factor:0.#####} /脉冲"
            : "系数无效";

    public bool TryToPreset(out AxisModelPreset preset, out string error)
    {
        preset = new AxisModelPreset();
        error = "";

        if (string.IsNullOrWhiteSpace(Model))
        {
            error = "型号名称不能为空";
            return false;
        }

        if (!TryParse(PulseFactorText, out var factor) || factor <= 0)
        {
            error = $"「{Model}」换算系数必须是大于 0 的数字（脉冲/单位）";
            return false;
        }

        if (!TryParse(StepAngleText, out var stepAngle) || stepAngle <= 0)
        {
            error = $"「{Model}」步距角必须大于 0";
            return false;
        }

        if (!TryParse(SubdivisionText, out var subdivision) || subdivision < 1)
        {
            error = $"「{Model}」细分必须是 ≥1 的整数";
            return false;
        }

        TryParse(LeadText, out var lead);
        TryParse(GearText, out var gear);

        preset = new AxisModelPreset
        {
            Model = Model.Trim(),
            Kind = AxisKinds.Resolve(KindText, AxisKind.Linear),
            TypeText = AxisKinds.StoredText(KindText, AxisKind.Linear),
            PulseFactor = factor,
            StepAngleDeg = stepAngle,
            Subdivision = (int)Math.Round(subdivision),
            LeadMicron = lead,
            GearRatio = gear,
            Note = Note
        };
        return true;
    }

    private static bool TryParse(string text, out double value)
        => double.TryParse(text, System.Globalization.NumberStyles.Float,
               System.Globalization.CultureInfo.CurrentCulture, out value)
           || double.TryParse(text, System.Globalization.NumberStyles.Float,
               System.Globalization.CultureInfo.InvariantCulture, out value);
}

/// <summary>「限位设置 → 逻辑限位」规则表的一行（规则级：关系 + 保护对象 + 条件摘要）。</summary>
public sealed class InterlockRuleRow : ObservableObject
{
    private readonly AxisInterlockRule _rule;

    public InterlockRuleRow(AxisInterlockRule rule) => _rule = rule;

    public AxisInterlockRule Rule => _rule;

    public IReadOnlyList<string> CombineOptions { get; } = new[] { "且", "或" };

    public IReadOnlyList<string> TargetKindOptions { get; } = new[] { "IO 输出", "轴运动" };

    /// <summary>保护对象候选：IO 输出=功能名，轴运动=轴显示名。</summary>
    public IReadOnlyList<string> TargetOptions
        => TargetKindText == "轴运动"
            ? Motion.MotionHub.Axes.Select(a => a.DisplayName).ToArray()
            : Io.IoHub.Store.Load()
                .Where(f => f.IsOutput)
                .Select(f => f.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToArray();

    public bool Enabled
    {
        get => _rule.Enabled;
        set
        {
            if (_rule.Enabled == value)
                return;

            _rule.Enabled = value;
            OnPropertyChanged();
        }
    }

    public string Name
    {
        get => _rule.Name;
        set
        {
            if (_rule.Name == value)
                return;

            _rule.Name = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
        }
    }

    /// <summary>多个条件之间的关系：且 / 或。</summary>
    public string CombineText
    {
        get => _rule.CombineText;
        set
        {
            var combine = value == "或" ? InterlockCombine.Any : InterlockCombine.All;
            if (_rule.Combine == combine)
                return;

            _rule.Combine = combine;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
        }
    }

    /// ConditionCount 的显示文本。
    public string ConditionCountText => $"{_rule.ConditionCount} 条";

    public string ConditionSummary => _rule.ConditionSummary;

    public string TargetKindText
    {
        get => _rule.TargetKind == InterlockTargetKind.Axis ? "轴运动" : "IO 输出";
        set
        {
            var kind = value == "轴运动" ? InterlockTargetKind.Axis : InterlockTargetKind.IoOutput;
            if (_rule.TargetKind == kind)
                return;

            _rule.TargetKind = kind;
            _rule.TargetName = "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(TargetOptions));
            OnPropertyChanged(nameof(TargetText));
            OnPropertyChanged(nameof(Summary));
        }
    }

    /// <summary>保护对象（IO 功能名 / 轴显示名）。</summary>
    public string TargetText
    {
        get
        {
            if (_rule.TargetKind == InterlockTargetKind.Axis)
                return Motion.MotionHub.Axes.FirstOrDefault(a =>
                           string.Equals(a.Key, _rule.TargetName, StringComparison.OrdinalIgnoreCase))?.DisplayName
                       ?? _rule.TargetName;

            return _rule.TargetName;
        }
        set
        {
            var text = value ?? "";
            var name = text;
            if (_rule.TargetKind == InterlockTargetKind.Axis)
            {
                var axis = Motion.MotionHub.Axes.FirstOrDefault(a =>
                    string.Equals(a.DisplayName, text, StringComparison.OrdinalIgnoreCase));
                name = axis?.Key ?? text;
            }

            if (_rule.TargetName == name)
                return;

            _rule.TargetName = name;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
        }
    }

    public string Message
    {
        get => _rule.Message;
        set
        {
            if (_rule.Message == value)
                return;

            _rule.Message = value ?? "";
            OnPropertyChanged();
        }
    }

    public string Summary => _rule.Describe();

    /// 刷新列表/状态。
    public void Refresh()
    {
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(CombineText));
        OnPropertyChanged(nameof(ConditionCountText));
        OnPropertyChanged(nameof(ConditionSummary));
        OnPropertyChanged(nameof(TargetKindText));
        OnPropertyChanged(nameof(TargetOptions));
        OnPropertyChanged(nameof(TargetText));
        OnPropertyChanged(nameof(Message));
        OnPropertyChanged(nameof(Summary));
    }
}

/// <summary>「限位设置 → 逻辑限位 → 条件」子表的一行（单个条件）。</summary>
public sealed class InterlockConditionRow : ObservableObject
{
    private readonly InterlockConditionItem _condition;

    public InterlockConditionRow(InterlockConditionItem condition) => _condition = condition;

    public InterlockConditionItem Model => _condition;

    public IReadOnlyList<string> ConditionOptions { get; } = new[]
    {
        "在位置（参考位置+允差）",
        "不在位置（参考位置+允差）",
        "在范围（下限~上限）",
        "不在范围（下限~上限）"
    };

    public IReadOnlyList<string> AxisOptions
        => Motion.MotionHub.Axes.Select(a => a.DisplayName).ToArray();

    public IReadOnlyList<string> PositionOptions
    {
        get
        {
            var list = new List<string> { "" };
            list.AddRange(Coupling.CouplingHub.Positions.Select(p => p.Name));
            return list;
        }
    }

    /// <summary>条件轴（界面显示名，保存时换成 Motor.ini 的 Key）。</summary>
    public string AxisText
    {
        get => Motion.MotionHub.Axes.FirstOrDefault(a =>
                   string.Equals(a.Key, _condition.AxisKey, StringComparison.OrdinalIgnoreCase))?.DisplayName
               ?? _condition.AxisKey;
        set
        {
            var axis = Motion.MotionHub.Axes.FirstOrDefault(a =>
                string.Equals(a.DisplayName, value, StringComparison.OrdinalIgnoreCase));
            var key = axis?.Key ?? (value ?? "");
            if (_condition.AxisKey == key)
                return;

            _condition.AxisKey = key;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Describe));
        }
    }

    public string ConditionText
    {
        get => _condition.Condition switch
        {
            InterlockCondition.NotAtPosition => "不在位置（参考位置+允差）",
            InterlockCondition.InRange => "在范围（下限~上限）",
            InterlockCondition.OutOfRange => "不在范围（下限~上限）",
            _ => "在位置（参考位置+允差）"
        };
        set
        {
            var condition = InterlockConditionItem.ParseCondition(value);
            if (_condition.Condition == condition)
            {
                OnPropertyChanged();
                return;
            }

            _condition.Condition = condition;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsRangeCondition));
            OnPropertyChanged(nameof(IsPositionCondition));
            OnPropertyChanged(nameof(Describe));
        }
    }

    /// 是否RangeCondition。
    public bool IsRangeCondition => _condition.IsRangeCondition;

    /// 是否PositionCondition。
    public bool IsPositionCondition => !_condition.IsRangeCondition;

    /// <summary>参考位置（耦合位置名称）；留空则用固定值。</summary>
    public string PositionName
    {
        get => _condition.PositionName;
        set
        {
            if (_condition.PositionName == value)
                return;

            _condition.PositionName = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(UsesFixedValue));
            OnPropertyChanged(nameof(Describe));
        }
    }

    public bool UsesFixedValue => string.IsNullOrWhiteSpace(_condition.PositionName);

    public string PositionValueText
    {
        get => _condition.PositionValue.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);
        set
        {
            if (!TryParse(value, out var number))
            {
                OnPropertyChanged();
                return;
            }

            _condition.PositionValue = number;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Describe));
        }
    }

    public string ToleranceText
    {
        get => _condition.Tolerance.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);
        set
        {
            if (!TryParse(value, out var number))
            {
                OnPropertyChanged();
                return;
            }

            _condition.Tolerance = Math.Abs(number);
            OnPropertyChanged();
            OnPropertyChanged(nameof(Describe));
        }
    }

    public string RangeMinText
    {
        get => _condition.RangeMin.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);
        set
        {
            if (!TryParse(value, out var number))
            {
                OnPropertyChanged();
                return;
            }

            _condition.RangeMin = number;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Describe));
        }
    }

    public string RangeMaxText
    {
        get => _condition.RangeMax.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);
        set
        {
            if (!TryParse(value, out var number))
            {
                OnPropertyChanged();
                return;
            }

            _condition.RangeMax = number;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Describe));
        }
    }

    public string Describe => _condition.Describe();

    /// 刷新列表/状态。
    public void Refresh()
    {
        OnPropertyChanged(nameof(AxisText));
        OnPropertyChanged(nameof(AxisOptions));
        OnPropertyChanged(nameof(ConditionText));
        OnPropertyChanged(nameof(IsRangeCondition));
        OnPropertyChanged(nameof(IsPositionCondition));
        OnPropertyChanged(nameof(PositionName));
        OnPropertyChanged(nameof(PositionOptions));
        OnPropertyChanged(nameof(UsesFixedValue));
        OnPropertyChanged(nameof(PositionValueText));
        OnPropertyChanged(nameof(ToleranceText));
        OnPropertyChanged(nameof(RangeMinText));
        OnPropertyChanged(nameof(RangeMaxText));
        OnPropertyChanged(nameof(Describe));
    }

    private static bool TryParse(string? text, out double value)
        => double.TryParse(text, System.Globalization.NumberStyles.Float,
               System.Globalization.CultureInfo.CurrentCulture, out value)
           || double.TryParse(text, System.Globalization.NumberStyles.Float,
               System.Globalization.CultureInfo.InvariantCulture, out value);
}

/// <summary>安全设置里的「Z 轴 / 顶向」一行。</summary>
public sealed class ZLiftAxisRow : ObservableObject
{
    private string _axisNameText;
    private string _directionText;
    private bool _enabled = true;

    public ZLiftAxisRow(string axisName, int direction)
    {
        _axisNameText = axisName;
        _directionText = direction < 0 ? "负限位" : "正限位";
    }

    public string AxisNameText
    {
        get => _axisNameText;
        set => SetProperty(ref _axisNameText, value ?? "");
    }

    public string DirectionText
    {
        get => _directionText;
        set => SetProperty(ref _directionText, value ?? "正限位");
    }

    public bool Enabled
    {
        get => _enabled;
        set => SetProperty(ref _enabled, value);
    }

    public IReadOnlyList<string> DirectionOptions { get; } = new[] { "正限位", "负限位" };
}

/// <summary>安全设置里的「位置名单」勾选项。</summary>
public sealed class PositionChoiceRow : ObservableObject
{
    private bool _isSelected;

    public PositionChoiceRow(string name, bool isSelected)
    {
        Name = name;
        _isSelected = isSelected;
    }

    /// 名称。
    public string Name { get; }

    /// <summary>系统里已经没有这个位置（旧配置残留）。</summary>
    public bool Missing { get; init; }

    /// Display 的显示文本。
    public string DisplayText => Missing ? $"{Name}（系统里没有）" : Name;

    public Action? SelectionChanged { get; set; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (!SetProperty(ref _isSelected, value))
                return;

            SelectionChanged?.Invoke();
        }
    }
}
