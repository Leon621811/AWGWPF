using System.Collections.ObjectModel;
using AwgWpf.Beam;
using AwgWpf.Coupling;
using AwgWpf.Motion;

namespace AwgWpf.ViewModels;

/// <summary>光角度方案列表里的一行。</summary>
public sealed class OpticalAngleRow : ObservableObject
{
    public OpticalAngleRow(OpticalAngleProfile profile) => Model = profile;

    public OpticalAngleProfile Model { get; }

    public string Name
    {
        get => Model.Name;
        set
        {
            if (Model.Name == value)
                return;
            Model.Name = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(Tooltip));
        }
    }

    public bool Enabled
    {
        get => Model.Enabled;
        set
        {
            if (Model.Enabled == value)
                return;
            Model.Enabled = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StateText));
        }
    }

    /// State 的显示文本。
    public string StateText => Model.Enabled ? "" : "已停用";

    public string Summary => Model.Describe();

    public string Tooltip
    {
        get
        {
            var note = string.IsNullOrWhiteSpace(Model.Note) ? "" : $"\n备注：{Model.Note}";
            return $"{Model.Name}{note}\n{Model.Describe()}";
        }
    }

    /// 刷新列表/状态。
    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Tooltip));
    }
}

/// <summary>「光角度/发散角计算设置」窗口的 ViewModel。</summary>
public sealed class OpticalAngleViewModel : ObservableObject
{
    private OpticalAngleRow? _selected;
    private string _statusText = "";
    private string _conclusionText = "还没有结果：选好方案后点「采集并计算」";
    private string _summaryText = "";
    private bool _isBusy;
    private bool _isDirty;
    private CancellationTokenSource? _cts;

    public OpticalAngleViewModel()
    {
        foreach (var p in OpticalAngleHub.Profiles)
            Profiles.Add(new OpticalAngleRow(p));

        if (Profiles.Count == 0)
            Profiles.Add(new OpticalAngleRow(OpticalAngleProfile.CreateDefault(1)));

        foreach (var row in Profiles)
        {
            EnsureAxes(row.Model);
            NormalizeAxisNames(row.Model);
        }
        Selected = Profiles[0];
        StatusText = $"已载入 {Profiles.Count} 个方案（{OpticalAngleHub.ConfigPath}）";

        foreach (var row in Profiles)
        {
            Selected ??= row;
        }

        var axisIssue = CheckAxisMapping();
        if (!string.IsNullOrEmpty(axisIssue))
            StatusText = axisIssue;
    }

    public ObservableCollection<OpticalAngleRow> Profiles { get; } = new();

    /// <summary>最近一次计算出来的各通道结果（表格绑定）。</summary>
    public ObservableCollection<ChannelAngleResult> Results { get; } = new();

    public string ConfigPath => OpticalAngleHub.ConfigPath;

    public OpticalAngleRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value))
                return;

            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(MetricText));
            OnPropertyChanged(nameof(AnalyzerXLabel));
            OnPropertyChanged(nameof(AnalyzerYLabel));
            OnPropertyChanged(nameof(AnalyzerZLabel));
            OnPropertyChanged(nameof(FarAxisLabel));
            OnPropertyChanged(nameof(PositionSourceText));
            OnPropertyChanged(nameof(AxisMappingText));
            OnPropertyChanged(nameof(FarAxisName));
            OnPropertyChanged(nameof(MetricOptions));
            OnPropertyChanged(nameof(AxisOptions));
        }
    }

    /// 是否有Selection。
    public bool HasSelection => _selected is not null;

    public string Summary => _selected?.Model.Describe() ?? "";

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    /// <summary>结论（首尾角度差、是否超差）。</summary>
    public string ConclusionText
    {
        get => _conclusionText;
        private set => SetProperty(ref _conclusionText, value);
    }

    /// <summary>结果摘要（一行）。</summary>
    public string ResultSummary
    {
        get => _summaryText;
        private set => SetProperty(ref _summaryText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public bool IsDirty
    {
        get => _isDirty;
        private set => SetProperty(ref _isDirty, value);
    }

    // ---------------- 下拉选项 ----------------

    public IReadOnlyList<string> MetricOptions => BeamSpotMetrics.All;

    /// <summary>
    /// 轴下拉只显示系统里的轴名（显示名），例如「输出X」。
    /// Motor.ini 的段名（Output θY 这类旧名）只在 ToolTip 里出现，免得看着像另一根轴。
    /// </summary>
    public IReadOnlyList<string> AxisOptions => MotionHub.Axes
        .Where(a => a.Enabled)
        .Select(AxisLabel)
        .ToList();

    /// <summary>下拉里只显示显示名；段名只出现在 ToolTip 里。</summary>
    public static string AxisLabel(AwgWpf.Motor.AxisConfig axis) => axis.DisplayName;

    /// <summary>轴的长描述（日志/提示用）。</summary>
    public static string AxisDetail(AwgWpf.Motor.AxisConfig? axis)
        => axis is null ? "?" : $"{axis.DisplayName}（段名 {axis.Key}）";

    /// <summary>把「显示名」或「显示名（段名）」解析成真实轴。</summary>
    public static AwgWpf.Motor.AxisConfig? ResolveAxis(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var value = text.Trim();
        var open = value.LastIndexOf('（');
        var close = value.LastIndexOf('）');
        if (open >= 0 && close > open)
            value = value[(open + 1)..close].Trim();

        return MotionHub.Axes.FirstOrDefault(a => string.Equals(a.DisplayName, value, StringComparison.OrdinalIgnoreCase))
               ?? MotionHub.Axes.FirstOrDefault(a => string.Equals(a.Key, value, StringComparison.OrdinalIgnoreCase))
               ?? BeamSpotRunner.FindAxis(value)
               ?? BeamSpotRunner.FindAxis(text.Trim());
    }

    /// <summary>
    /// 把方案里的轴名统一成**系统配置名（显示名）**：以后一律用「输出X/输出y/输出Z」这种名字，
    /// 不再保留 Motor.ini 里的旧段名（Output θY 之类），免得同一个轴两个叫法。
    /// </summary>
    private static void NormalizeAxisNames(OpticalAngleProfile p)
    {
        static string ToDisplay(string? stored)
        {
            if (string.IsNullOrWhiteSpace(stored))
                return "";

            var axis = ResolveAxis(stored);
            return axis?.DisplayName ?? stored.Trim();
        }

        p.FarAxisName = ToDisplay(p.FarAxisName);
        p.AnalyzerXAxis = ToDisplay(p.AnalyzerXAxis);
        p.AnalyzerYAxis = ToDisplay(p.AnalyzerYAxis);
        p.AnalyzerZAxis = ToDisplay(p.AnalyzerZAxis);
        p.ChannelAxisName = ToDisplay(p.ChannelAxisName);
    }

    /// <summary>把存的轴名转成下拉里能选中的标签（显示名）。</summary>
    private static string AxisLabelOf(string? stored)
    {
        var axis = ResolveAxis(stored);
        return axis is null ? (stored ?? "") : AxisLabel(axis);
    }

    public IReadOnlyList<int> ChannelOptions { get; } = new[] { 1, 2, 3, 4 };

    public string MetricText
    {
        get => _selected?.Model.MetricText ?? BeamSpotMetrics.ClipText;
        set
        {
            if (_selected is null)
                return;
            var metric = BeamSpotMetrics.Parse(value);
            if (_selected.Model.Metric == metric)
                return;
            _selected.Model.Metric = metric;
            NotifyEdited();
        }
    }

    private string GetAxis(string which)
        => _selected is null ? "" : AxisLabelOf(which switch
        {
            "X" => _selected.Model.AnalyzerXAxis,
            "Y" => _selected.Model.AnalyzerYAxis,
            "Z" => _selected.Model.AnalyzerZAxis,
            _ => _selected.Model.FarAxisName
        });

    private void SetAxis(string which, string? label)
    {
        if (_selected is null)
            return;

        var axis = ResolveAxis(label);
        var key = axis?.Key ?? label ?? "";

        var current = which switch
        {
            "X" => _selected.Model.AnalyzerXAxis,
            "Y" => _selected.Model.AnalyzerYAxis,
            "Z" => _selected.Model.AnalyzerZAxis,
            _ => _selected.Model.FarAxisName
        };

        if (string.Equals(current, key, StringComparison.Ordinal))
            return;

        switch (which)
        {
            case "X": _selected.Model.AnalyzerXAxis = key; break;
            case "Y": _selected.Model.AnalyzerYAxis = key; break;
            case "Z": _selected.Model.AnalyzerZAxis = key; break;
            default: _selected.Model.FarAxisName = key; break;
        }

        OnPropertyChanged(which switch
        {
            "X" => nameof(AnalyzerXLabel),
            "Y" => nameof(AnalyzerYLabel),
            "Z" => nameof(AnalyzerZLabel),
            _ => nameof(FarAxisLabel)
        });
        NotifyEdited();
    }

    public string AnalyzerXLabel { get => GetAxis("X"); set => SetAxis("X", value); }

    public string AnalyzerYLabel { get => GetAxis("Y"); set => SetAxis("Y", value); }

    public string AnalyzerZLabel { get => GetAxis("Z"); set => SetAxis("Z", value); }

    public string FarAxisLabel { get => GetAxis("F"); set => SetAxis("F", value); }

    public string FarAxisName => _selected?.Model.FarAxisName ?? "";

    public IReadOnlyList<string> PositionSourceOptions => SpotPositionSourceText.All;

    public IReadOnlyList<string> FarDirectionOptions { get; } = new[] { "正方向", "负方向" };

    public string PositionSourceText
    {
        get => _selected?.Model.PositionSourceText ?? SpotPositionSourceText.PeakText;
        set
        {
            if (_selected is null)
                return;
            var source = SpotPositionSourceText.Parse(value);
            if (_selected.Model.PositionSource == source)
                return;
            _selected.Model.PositionSource = source;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    public string FarDirectionText
    {
        get => _selected?.Model.FarDirectionText ?? "正方向";
        set
        {
            if (_selected is null)
                return;
            var dir = value.StartsWith('负') ? -1 : 1;
            if (_selected.Model.FarDirection == dir)
                return;
            _selected.Model.FarDirection = dir;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    /// <summary>可选耦合位置（CouplingPositions.ini 里的位置名）。</summary>
    public IReadOnlyList<string> CouplingPositionOptions
        => AwgWpf.Coupling.CouplingHub.Positions.Select(p => p.Name).ToList();

    public bool UseCouplingPosition
    {
        get => _selected?.Model.UseCouplingPosition ?? true;
        set
        {
            if (_selected is null || _selected.Model.UseCouplingPosition == value)
                return;
            _selected.Model.UseCouplingPosition = value;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    public string CouplingPositionName
    {
        get => _selected?.Model.CouplingPositionName ?? "";
        set
        {
            if (_selected is null || _selected.Model.CouplingPositionName == value)
                return;
            _selected.Model.CouplingPositionName = value ?? "";
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    public bool SaveCouplingPosition
    {
        get => _selected?.Model.SaveCouplingPosition ?? true;
        set
        {
            if (_selected is null || _selected.Model.SaveCouplingPosition == value)
                return;
            _selected.Model.SaveCouplingPosition = value;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    /// <summary>切通道是否先切光开关。</summary>
    public bool UseOpticalSwitch
    {
        get => _selected?.Model.UseOpticalSwitch ?? true;
        set
        {
            if (_selected is null || _selected.Model.UseOpticalSwitch == value)
                return;
            _selected.Model.UseOpticalSwitch = value;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    /// <summary>切完光开关是否再平移分析仪轴。</summary>
    public bool MoveChannelAxis
    {
        get => _selected?.Model.MoveChannelAxis ?? true;
        set
        {
            if (_selected is null || _selected.Model.MoveChannelAxis == value)
                return;
            _selected.Model.MoveChannelAxis = value;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    public string ChannelAxisLabel
    {
        get => _selected is null ? "" : AxisLabelOf(_selected.Model.ChannelAxisName);
        set
        {
            if (_selected is null)
                return;
            var axis = ResolveAxis(value);
            var key = axis?.Key ?? value ?? "";
            if (string.Equals(_selected.Model.ChannelAxisName, key, StringComparison.Ordinal))
                return;
            _selected.Model.ChannelAxisName = key;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    // ---------------- 测量范围 / 光开关手动切换 ----------------

    public IReadOnlyList<string> RunScopeOptions { get; } = new[] { "首尾都测", "只测首通道", "只测尾通道" };

    /// <summary>测量范围跟着方案走（存在 OpticalAngle.ini 里）。</summary>
    public string RunScopeText
    {
        get => _selected?.Model.RunScopeText ?? "首尾都测";
        set
        {
            if (_selected is null)
                return;

            var scope = value switch
            {
                "只测首通道" => 1,
                "只测尾通道" => 2,
                _ => 0
            };

            if (_selected.Model.RunScope == scope)
                return;

            _selected.Model.RunScope = scope;
            OnPropertyChanged();
            OnPropertyChanged(nameof(RunScopeHint));
            NotifyEdited();
        }
    }

    public string RunScopeHint => RunScopeText;

    public bool OpticalSwitchConnected
    {
        get
        {
            try
            {
                return AwgWpf.OpticalSwitch.OpticalSwitchHub.Service.IsConnected;
            }
            catch
            {
                return false;
            }
        }
    }

    /// OpticalSwitchState 的显示文本。
    public string OpticalSwitchStateText => OpticalSwitchConnected ? "光开关：已连接" : "光开关：未连接";

    /// 刷新OpticalSwitchState。
    public void RefreshOpticalSwitchState()
    {
        OnPropertyChanged(nameof(OpticalSwitchConnected));
        OnPropertyChanged(nameof(OpticalSwitchStateText));
    }

    /// <summary>手动切光开关（页面上调试用）。</summary>
    public async Task<string> SwitchChannelManuallyAsync(int channel)
    {
        try
        {
            await AwgWpf.OpticalSwitch.OpticalSwitchHub.Service
                .SwitchChannelAsync(channel, CancellationToken.None).ConfigureAwait(true);
            RefreshOpticalSwitchState();
            return $"光开关已切到 CH{channel}";
        }
        catch (Exception ex)
        {
            RefreshOpticalSwitchState();
            return $"切光开关 CH{channel} 失败：{ex.Message}";
        }
    }

    // ---------------- 单独测首/尾通道 ----------------

    /// <summary>
    /// 一键把轴换成现场推荐的映射：
    /// 远场 = Output X（靠近/拉远）、光斑 X 方向 = Output Y、光斑 Y 方向 = Output Z、通道轴 = Output Y。
    /// 现场把 输出X/输出y/输出Z 这几个名字给了 θ 轴，手选很容易选到旋转轴上（会撞限位、光斑跑飞）。
    /// </summary>
    public bool ApplyRecommendedAxes(out string report)
    {
        report = "";
        if (_selected is null)
            return false;

        var p = _selected.Model;

        // 现场：远场=输出X（只靠近/拉远）、光斑X方向=输出Y、光斑Y方向=输出Z、通道平移=输出Y
        var far = FindByName("输出X", "Output X");
        var spotX = FindByName("输出Y", "输出y", "Output Y");
        var spotY = FindByName("输出Z", "Output Z");

        if (far is null || spotX is null || spotY is null)
        {
            report = "找不到「输出X / 输出Y / 输出Z」这几根轴，检查 Motor.ini 里的轴名";
            return false;
        }

        p.FarAxisName = far.Key;
        p.AnalyzerXAxis = spotX.Key;      // 控制光斑 X
        p.AnalyzerYAxis = spotY.Key;      // 控制光斑 Y
        p.ChannelAxisName = spotX.Key;    // 通道平移用输出Y
        p.AnalyzerZAxis = "";

        OnPropertyChanged(nameof(AnalyzerXLabel));
        OnPropertyChanged(nameof(AnalyzerYLabel));
        OnPropertyChanged(nameof(AnalyzerZLabel));
        OnPropertyChanged(nameof(FarAxisLabel));
        OnPropertyChanged(nameof(ChannelAxisLabel));
        NotifyEdited();

        report = $"已套用：远场={far.DisplayName}，光斑X方向={spotX.DisplayName}，光斑Y方向={spotY.DisplayName}，" +
                 $"通道轴={spotX.DisplayName}";
        return true;
    }

    /// <summary>按显示名找轴（忽略大小写），找不到再按段名找。</summary>
    private static AwgWpf.Motor.AxisConfig? FindByName(params string[] names)
    {
        foreach (var name in names)
        {
            var axis = MotionHub.Axes.FirstOrDefault(a =>
                a.Enabled && string.Equals(a.DisplayName, name, StringComparison.OrdinalIgnoreCase));
            if (axis is not null)
                return axis;
        }

        foreach (var name in names)
        {
            var axis = MotionHub.Axes.FirstOrDefault(a =>
                a.Enabled && string.Equals(a.Key, name, StringComparison.OrdinalIgnoreCase));
            if (axis is not null)
                return axis;
        }

        return null;
    }
    /// <summary>
    /// 运行时把轴映射纠正到现场正解（远场=输出X、光斑X=输出Y、光斑Y=输出Z、通道=输出Y）。
    /// 会写日志；返回是否改过。任何一次测量开头都调用它，避免“方案里还是旧映射、程序照着跑”。
    /// </summary>
    public bool NormalizeAxes(out string report)
    {
        report = "";
        if (_selected is null)
            return false;

        var p = _selected.Model;
        var far = FindByName("输出X", "Output X");
        var spotX = FindByName("输出Y", "输出y", "Output Y");
        var spotY = FindByName("输出Z", "Output Z");
        if (far is null || spotX is null || spotY is null)
            return false;

        var changes = new List<string>();

        // 返回「统一后的显示名」，并记录变化（映射修错 / 旧段名规范化）
        string Set(string role, string? current, AwgWpf.Motor.AxisConfig target)
        {
            var cur = ResolveAxis(current);

            if (cur is null)
            {
                if (!string.IsNullOrWhiteSpace(current))
                    changes.Add($"{role}「{current}」认不出来 → 「{target.DisplayName}」");
                return target.DisplayName;
            }

            if (!string.Equals(cur.DisplayName, target.DisplayName, StringComparison.OrdinalIgnoreCase))
                changes.Add($"{role}「{cur.DisplayName}」→「{target.DisplayName}」");
            else if (!string.Equals(current, cur.DisplayName, StringComparison.Ordinal))
                changes.Add($"{role}名规范化「{current}」→「{cur.DisplayName}」");

            return target.DisplayName;
        }

        var farName = Set("远场轴", p.FarAxisName, far);
        var xName = Set("光斑X方向轴", p.AnalyzerXAxis, spotX);
        var yName = Set("光斑Y方向轴", p.AnalyzerYAxis, spotY);
        var cName = string.IsNullOrWhiteSpace(p.ChannelAxisName)
            ? spotX.DisplayName
            : Set("通道轴", p.ChannelAxisName, spotX);

        if (changes.Count == 0)
            return false;

        p.FarAxisName = farName;
        p.AnalyzerXAxis = xName;
        p.AnalyzerYAxis = yName;
        p.ChannelAxisName = cName;

        var zAxis = ResolveAxis(p.AnalyzerZAxis);
        if (zAxis is not null)
            p.AnalyzerZAxis = zAxis.DisplayName;

        OnPropertyChanged(nameof(AnalyzerXLabel));
        OnPropertyChanged(nameof(AnalyzerYLabel));
        OnPropertyChanged(nameof(AnalyzerZLabel));
        OnPropertyChanged(nameof(FarAxisLabel));
        OnPropertyChanged(nameof(ChannelAxisLabel));
        OnPropertyChanged(nameof(AxisMappingText));
        OnPropertyChanged(nameof(Summary));
        IsDirty = true;

        report = string.Join("；", changes);
        return true;
    }

    /// <summary>轴映射提醒（为空表示没问题）。</summary>
    public string AxisMappingText => CheckAxisMapping();

    /// <summary>检查轴配置是否用了旋转轴（θ），返回提醒文字（没问题返回空串）。</summary>
    public string CheckAxisMapping()
    {
        if (_selected is null)
            return "";

        var p = _selected.Model;
        var problems = new List<string>();

        void Check(string role, string name)
        {
            var axis = ResolveAxis(name);
            if (axis is null)
            {
                problems.Add($"{role}「{name}」在 Motor.ini 里找不到");
                return;
            }

            if (axis.Kind == AwgWpf.Motor.AxisKind.Rotary)
                problems.Add($"{role}「{axis.DisplayName}」是旋转轴（段名 {axis.Key}）");
        }

        Check("远场轴", p.FarAxisName);
        Check("光斑X方向轴", p.AnalyzerXAxis);
        Check("光斑Y方向轴", p.AnalyzerYAxis);
        Check("通道轴", p.ChannelAxisName);

        // 再和现场推荐映射比一下（按显示名）
        void CheckRole(string role, string current, params string[] expected)
        {
            var axis = ResolveAxis(current);
            var name = axis?.DisplayName ?? current;

            if (expected.Any(e => string.Equals(e, name, StringComparison.OrdinalIgnoreCase)))
                return;

            problems.Add($"{role}应为「{expected[0]}」（当前「{name}」）");
        }

        CheckRole("远场轴", p.FarAxisName, "输出X");
        CheckRole("光斑X方向轴", p.AnalyzerXAxis, "输出Y");
        CheckRole("光斑Y方向轴", p.AnalyzerYAxis, "输出Z");

        return problems.Count == 0
            ? ""
            : "轴映射有问题：" + string.Join("；", problems) +
              " → 点「套用现场推荐轴」一键修正（远场=输出X、光斑X方向=输出Y、光斑Y方向=输出Z）";
    }

    /// <summary>只测首通道。</summary>
    public async Task TestFirstChannelAsync() => await TestSingleChannelAsync(true);

    /// <summary>只测尾通道。</summary>
    public async Task TestLastChannelAsync() => await TestSingleChannelAsync(false);

    private async Task TestSingleChannelAsync(bool first)
    {
        if (_selected is null || IsBusy)
            return;

        if (!Validate(out var error))
        {
            StatusText = error;
            return;
        }

        if (NormalizeAxes(out var axisFix))
        {
            OpticalAngleLog.Write($"   已自动修正轴映射：{axisFix}");
            StatusText = $"已自动修正轴映射：{axisFix}";
        }

        var profile = _selected.Model;
        var channel = first ? Math.Clamp(profile.FirstChannel, 1, 4) : Math.Clamp(profile.LastChannel, 1, 4);

        _cts = new CancellationTokenSource();
        IsBusy = true;
        Results.Clear();
        ConclusionText = "";
        StatusText = $"正在单独测量 CH{channel}…";

        var progress = new Progress<string>(t => StatusText = t);

        try
        {
            var result = await Task.Run(() => OpticalAngleRunner.RunAsync(
                    profile, progress, _cts.Token, null, new[] { channel }))
                .ConfigureAwait(true);

            foreach (var r in result.Channels)
                Results.Add(r);

            ResultSummary = result.Summary;
            StatusText = result.Message;
            ConclusionText = result.Channels.Count > 0
                ? $"CH{channel}：{result.Channels[0].Summary}（{result.Channels[0].CenteredText}）"
                : result.Message;
        }
        catch (Exception ex)
        {
            StatusText = $"测量异常：{ex.GetType().Name} - {ex.Message}";
            ConclusionText = StatusText;
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    // ---------------- 增删改 ----------------

    public OpticalAngleRow AddProfile(string? name = null)
    {
        var profile = OpticalAngleProfile.CreateDefault(Profiles.Count + 1);
        profile.Name = UniqueName(string.IsNullOrWhiteSpace(name) ? profile.Name : name!);

        EnsureAxes(profile);

        var row = new OpticalAngleRow(profile);
        Profiles.Add(row);
        Selected = row;
        NotifyEdited();
        return row;
    }

    public void DuplicateSelected()
    {
        if (_selected is null)
            return;

        var clone = _selected.Model.Clone();
        clone.Name = UniqueName($"{clone.Name}-副本");
        var row = new OpticalAngleRow(clone);
        var index = Profiles.IndexOf(_selected);
        Profiles.Insert(index + 1, row);
        Selected = row;
        NotifyEdited();
    }

    public void RemoveSelected()
    {
        if (_selected is null)
            return;

        var index = Profiles.IndexOf(_selected);
        var removed = _selected;
        Profiles.Remove(removed);
        Selected = Profiles.Count == 0 ? null : Profiles[Math.Min(index, Profiles.Count - 1)];
        StatusText = $"已删除「{removed.Name}」";
        IsDirty = true;
    }

    public void MoveSelected(int delta)
    {
        if (_selected is null)
            return;

        var index = Profiles.IndexOf(_selected);
        var target = index + delta;
        if (target < 0 || target >= Profiles.Count)
            return;

        Profiles.Move(index, target);
        Selected = Profiles[target];
        IsDirty = true;
    }

    /// 保存数据/结果。
    public bool Save()
    {
        if (!Validate(out var error))
        {
            StatusText = error;
            return false;
        }

        try
        {
            OpticalAngleHub.Update(Profiles.Select(p => p.Model));
            IsDirty = false;
            StatusText = $"已保存 {Profiles.Count} 个方案到 {OpticalAngleHub.ConfigPath}";
            foreach (var row in Profiles)
                row.Refresh();
            OnPropertyChanged(nameof(Summary));
            return true;
        }
        catch (Exception ex)
        {
            StatusText = $"保存失败：{ex.Message}";
            return false;
        }
    }

    /// 校验当前配置。
    public bool Validate(out string error)
    {
        error = "";

        if (Profiles.Count == 0)
        {
            error = "至少要有一个方案";
            return false;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Profiles)
        {
            var p = row.Model;
            var name = string.IsNullOrWhiteSpace(p.Name) ? "（未命名）" : p.Name.Trim();

            if (string.IsNullOrWhiteSpace(p.Name))
            {
                error = "有方案没填名称";
                return false;
            }

            if (!names.Add(name))
            {
                error = $"方案名「{name}」重复了";
                return false;
            }

            if (p.FarDistanceMm <= 0 || p.FarDistanceMm > 2000)
            {
                error = $"方案「{name}」的「远近场距离」需在 0~2000mm 之间";
                return false;
            }

            if (p.Frames is < 1 or > 9)
            {
                error = $"方案「{name}」的取帧数需在 1~9";
                return false;
            }

            if (p.SettleMs is < 0 or > 20000)
            {
                error = $"方案「{name}」的稳定等待需在 0~20000ms";
                return false;
            }

            if (p.ChannelPitchMicrons < 0 || p.ChannelPitchMicrons > 10000)
            {
                error = $"方案「{name}」的通道间距需在 0~10000μm（默认 127）";
                return false;
            }

            if (p.ChannelSpacingMicrons < 0 || p.ChannelSpacingMicrons > 100000)
            {
                error = $"方案「{name}」的首尾间距需在 0~100000μm（0 = 用 通道间距×(尾−首) 自动算）";
                return false;
            }

            if (p.UseOpticalSwitch && p.EffectiveSpacingMicrons <= 0)
            {
                error = $"方案「{name}」的首尾间距算出来是 0：填「通道间距」（如 127μm）或直接填「首尾间距」";
                return false;
            }

            if (p.Samples is < 1 or > 20)
            {
                error = $"方案「{name}」的采样次数需在 1~20（建议 3~5）";
                return false;
            }

            if (p.SampleIntervalMs is < 0 or > 5000)
            {
                error = $"方案「{name}」的采样间隔需在 0~5000ms";
                return false;
            }

            if (p.MaxCentroidJitterUm < 0 || p.MaxWidthJitterUm < 0 || p.JitterRetries is < 0 or > 5)
            {
                error = $"方案「{name}」的跳动上限/重试次数不合法（上限 ≥0，重试 0~5）";
                return false;
            }

            if (p.CenterBeforeMeasure)
            {
                if (ResolveAxis(p.AnalyzerXAxis) is null || ResolveAxis(p.AnalyzerYAxis) is null)
                {
                    error = $"方案「{name}」的分析仪 X/Y 轴「{p.AnalyzerXAxis}」「{p.AnalyzerYAxis}」不在 Motor.ini 里";
                    return false;
                }

                if (p.CenterToleranceUm is < 1 or > 5000)
                {
                    error = $"方案「{name}」的居中公差需在 1~5000μm";
                    return false;
                }

                if (p.CenterMaxIterations is < 1 or > 30)
                {
                    error = $"方案「{name}」的居中迭代次数需在 1~30";
                    return false;
                }

                if (p.CenterMaxStepUm is < 20 or > 20000)
                {
                    error = $"方案「{name}」的居中单步需在 20~20000μm";
                    return false;
                }
            }

            if (p.MoveFarAxis)
            {
                if (ResolveAxis(p.FarAxisName) is null)
                {
                    error = $"方案「{name}」的远场轴「{p.FarAxisName}」不在 Motor.ini 里";
                    return false;
                }

                if (p.FarSpeedPps <= 0)
                {
                    error = $"方案「{name}」的远场轴速度必须大于 0";
                    return false;
                }
            }

            if (p.UseOpticalSwitch)
            {
                if (p.FirstChannel is < 1 or > 4 || p.LastChannel is < 1 or > 4)
                {
                    error = $"方案「{name}」的首/尾通道需在 1~4";
                    return false;
                }

                if (p.FirstChannel == p.LastChannel)
                {
                    error = $"方案「{name}」的首通道和尾通道相同：通道一致性就比不出来了（要测两个不同通道）";
                    return false;
                }
            }

            if (p.AngleToleranceDeg < 0)
            {
                error = $"方案「{name}」的允许角度差不能是负数（0 = 不判）";
                return false;
            }
        }

        return true;
    }

    public bool ValidateUniformAngle(out string error)
    {
        if (Selected is null)
        {
            error = "请先选择一个光角度方案";
            return false;
        }

        if (!Validate(out error))
            return false;

        var profile = Selected.Model;
        if (!double.IsFinite(profile.UniformAngleSpanMm) || profile.UniformAngleSpanMm <= 0)
        {
            error = "均匀角度几何跨度必须大于 0 mm";
            return false;
        }

        if (!double.IsFinite(profile.UniformAngleOutputSpacingMicrons) ||
            profile.UniformAngleOutputSpacingMicrons <= 0)
        {
            error = "均匀角度输出间距必须大于 0 μm";
            return false;
        }

        if (!double.IsFinite(profile.UniformAngleCorrectionLimitDeg) ||
            profile.UniformAngleCorrectionLimitDeg <= 0)
        {
            error = "均匀角度修正上限必须大于 0°";
            return false;
        }

        if (profile.UniformAngleTimeoutSeconds is < 1 or > 3600)
        {
            error = "均匀角度超时需在 1~3600 秒之间";
            return false;
        }

        if (profile.FirstChannel == profile.LastChannel)
        {
            error = "均匀角度首尾通道必须不同";
            return false;
        }

        if (!profile.UseOpticalSwitch)
        {
            error = "均匀角度校正需要启用光开关";
            return false;
        }

        if (ResolveAxis(profile.AngleDiffCorrectionAxis) is null)
        {
            error = $"首尾差校正轴「{profile.AngleDiffCorrectionAxis}」不在 Motor.ini 里";
            return false;
        }

        try
        {
            _ = UniformAngleGeometry.CalculateTargetDifferenceDeg(
                profile.UniformAngleSpanMm,
                profile.UniformAngleOutputSpacingMicrons,
                profile.FirstChannel,
                profile.LastChannel);
        }
        catch (ArgumentException ex)
        {
            error = ex.Message;
            return false;
        }

        return true;
    }

    // ---------------- 执行 ----------------

    /// <summary>自动角度耦合：远近场测首/尾角度 → 闭环调校正轴到合格范围。</summary>
    public async Task<OpticalAngleRunner.AutoAngleResult> RunAutoAngleCouplingAsync()
    {
        if (Selected is null || IsBusy)
            return new OpticalAngleRunner.AutoAngleResult(false, "没有选中方案或正在运行", 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        if (!Validate(out var error))
        {
            StatusText = error;
            return new OpticalAngleRunner.AutoAngleResult(false, error, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        var profile = Selected.Model;
        _cts = new CancellationTokenSource();
        IsBusy = true;
        StatusText = $"正在自动角度耦合「{profile.Name}」…";

        var progress = new Progress<string>(text => StatusText = text);

        try
        {
            var result = await Task.Run(() => OpticalAngleRunner.RunAutoAngleCouplingAsync(
                    profile, progress, _cts.Token))
                .ConfigureAwait(true);

            StatusText = result.Summary;
            return result;
        }
        catch (Exception ex)
        {
            StatusText = $"运行异常：{ex.GetType().Name} - {ex.Message}";
            return new OpticalAngleRunner.AutoAngleResult(false, StatusText, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    public async Task<OpticalAngleRunner.UniformAngleResult> RunUniformAngleCorrectionAsync()
    {
        if (Selected is null || IsBusy)
            return new OpticalAngleRunner.UniformAngleResult(false, "没有选中方案或正在运行", 0, 0, 0, 0, 0);

        if (!ValidateUniformAngle(out var error))
        {
            StatusText = error;
            return new OpticalAngleRunner.UniformAngleResult(false, error, 0, 0, 0, 0, 0);
        }

        var profile = Selected.Model;
        _cts = new CancellationTokenSource();
        IsBusy = true;
        StatusText = $"正在执行均匀角度校正「{profile.Name}」…";
        var progress = new Progress<string>(text => StatusText = text);

        try
        {
            var result = await Task.Run(() => OpticalAngleRunner.RunUniformAngleCorrectionAsync(
                    profile, progress, _cts.Token))
                .ConfigureAwait(true);
            StatusText = result.Summary;
            return result;
        }
        catch (Exception ex)
        {
            StatusText = $"均匀角度运行异常：{ex.GetType().Name} - {ex.Message}";
            return new OpticalAngleRunner.UniformAngleResult(false, StatusText, 0, 0, 0, 0, 0);
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    public async Task RunAsync()
    {
        if (_selected is null || IsBusy)
            return;

        if (!Validate(out var error))
        {
            StatusText = error;
            return;
        }

        if (NormalizeAxes(out var axisFix))
        {
            OpticalAngleLog.Write($"   已自动修正轴映射：{axisFix}");
            StatusText = $"已自动修正轴映射：{axisFix}";
        }

        var profile = _selected.Model;
        _cts = new CancellationTokenSource();
        IsBusy = true;
        StatusText = $"正在采集计算「{profile.Name}」…";
        Results.Clear();
        ConclusionText = "";

        var progress = new Progress<string>(t => StatusText = t);


            IReadOnlyList<int>? overrideChannels = profile.RunScope switch
            {
                1 => new[] { Math.Clamp(profile.FirstChannel, 1, 4) },
                2 => new[] { Math.Clamp(profile.LastChannel, 1, 4) },
                _ => null
            };

        try
        {
            var result = await Task.Run(() => OpticalAngleRunner.RunAsync(
                    profile, progress, _cts.Token, null, overrideChannels))
                .ConfigureAwait(true);

            foreach (var r in result.Channels)
                Results.Add(r);

            ResultSummary = result.Summary;
            StatusText = result.Message;

            if (!result.Ok)
            {
                ConclusionText = result.Message;
                return;
            }

            if (result.Channels.Count >= 2)
            {
                var tol = profile.AngleToleranceDeg;
                var dx = Math.Abs(result.DeltaAngleX);
                var dy = Math.Abs(result.DeltaAngleY);
                var bad = tol > 0 && (dx > tol || dy > tol);
                var spacing = profile.EffectiveSpacingMicrons;
                var gradX = result.GradientXmradPerMm;
                var gradY = result.GradientYmradPerMm;

                ConclusionText =
                    $"首尾角度差：X {result.DeltaAngleX:+0.####;-0.####}° / Y {result.DeltaAngleY:+0.####;-0.####}°" +
                    (tol > 0 ? $"（允许 ±{tol:0.####}° → {(bad ? "超差！" : "合格")}）" : "") +
                    (spacing > 0
                        ? $"\n首尾间距 {spacing:0.###}μm → 通道间角度梯度：X {gradX:+0.###;-0.###} / Y {gradY:+0.###;-0.###} mrad/mm"
                        : "\n（没设通道间距/首尾间距，所以不折算角度梯度）") +
                    $"\n首尾发散角差：X {result.DeltaDivergenceX:+0.####;-0.####}° / Y {result.DeltaDivergenceY:+0.####;-0.####}°";

                var notCentered = result.Channels.Count(c => !c.Centered);
                if (profile.CenterBeforeMeasure && notCentered > 0)
                    ConclusionText += $"\n⚠ {notCentered} 个通道没居中到位（光斑偏边时质心会被裁，结果可能偏小）";
            }
            else
            {
                ConclusionText = "只测了一个通道：把「用光开关切换首尾通道」勾上并设不同的首/尾通道，才能比较通道一致性。";
            }
        }
        catch (Exception ex)
        {
            StatusText = $"计算异常：{ex.GetType().Name} - {ex.Message}";
            ConclusionText = StatusText;
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    public void CancelRun() => _cts?.Cancel();

    public void NotifyEdited()
    {
        IsDirty = true;
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(AxisMappingText));
        _selected?.Refresh();
    }

    /// <summary>
    /// 把方案里对不上的轴名换成现场的轴（换了机器/改了显示名时用）：
    /// X 轴取名字带 X 的直线轴，Y 取带 Y 的，Z 取带 Z 的；找不到就留空让用户自己选。
    /// </summary>
    private static void EnsureAxes(OpticalAngleProfile p)
    {
        // 只给**空白**字段填默认值（已保存的轴名一律不动）。
        // 现场：光斑仪挂在 输出X（靠近/拉远）、输出Y（光斑X）、输出Z（光斑Y）上。
        if (string.IsNullOrWhiteSpace(p.FarAxisName))
            p.FarAxisName = FindByName("输出X", "Output X")?.Key ?? "";

        if (string.IsNullOrWhiteSpace(p.AnalyzerXAxis))
            p.AnalyzerXAxis = FindByName("输出Y", "输出y", "Output Y")?.Key ?? "";

        if (string.IsNullOrWhiteSpace(p.AnalyzerYAxis))
            p.AnalyzerYAxis = FindByName("输出Z", "Output Z")?.Key ?? "";

        if (string.IsNullOrWhiteSpace(p.ChannelAxisName))
            p.ChannelAxisName = FindByName("输出Y", "输出y", "Output Y")?.Key ?? "";

        // 耦合位置：名字没填、或者 ini 里没有这个位置，就自动挑一个（优先名字带「光斑」的）
        var positions = AwgWpf.Coupling.CouplingHub.Positions;
        if (positions.Count > 0 &&
            (string.IsNullOrWhiteSpace(p.CouplingPositionName) ||
             AwgWpf.Coupling.CouplingHub.Find(p.CouplingPositionName) is null))
        {
            var pick = positions.FirstOrDefault(x => x.Name.Contains("光斑")) ?? positions[0];
            p.CouplingPositionName = pick.Name;
        }
    }
    private string UniqueName(string baseName)
    {
        var name = baseName.Trim();
        if (!Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            return name;

        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{name}{i}";
            if (!Profiles.Any(p => string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }

        return $"{name}{Guid.NewGuid():N}"[..12];
    }
}
