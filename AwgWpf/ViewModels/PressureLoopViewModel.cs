using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AwgWpf.Coupling;
using AwgWpf.Io;
using AwgWpf.Motion;
using AwgWpf.Sensor;

namespace AwgWpf.ViewModels;

/// <summary>压胶方案列表里的一行（包一层是为了改名能实时反映到列表上）。</summary>
public sealed class PressureLoopRow : ObservableObject
{
    public PressureLoopRow(PressureLoopProfile profile) => Model = profile;

    public PressureLoopProfile Model { get; }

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

/// <summary>压胶方案设置窗口的 ViewModel。</summary>
public sealed class PressureLoopViewModel : ObservableObject
{
    private PressureLoopRow? _selected;
    private string _statusText = "";
    private string _livePressureText = "—";
    private string _liveGapText = "—";
    private bool _isBusy;
    private bool _isDirty;
    private CancellationTokenSource? _cts;

    public PressureLoopViewModel()
    {
        LoadFromHub();
    }

    public ObservableCollection<PressureLoopRow> Profiles { get; } = new();

    public string ConfigPath => PressureLoopHub.ConfigPath;

    public PressureLoopRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value))
                return;

            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(SelectedProfile));
            OnPropertyChanged(nameof(Summary));
        }
    }

    public PressureLoopProfile? SelectedProfile => _selected?.Model;

    /// 是否有Selection。
    public bool HasSelection => _selected is not null;

    public string Summary => _selected?.Model.Describe() ?? "";

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public string LivePressureText
    {
        get => _livePressureText;
        set => SetProperty(ref _livePressureText, value);
    }

    /// <summary>当前间隙（间隙闭环 / 触零退距时显示）。</summary>
    public string LiveGapText
    {
        get => _liveGapText;
        set => SetProperty(ref _liveGapText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (SetProperty(ref _isDirty, value))
                OnPropertyChanged(nameof(DirtyText));
        }
    }

    /// Dirty 的显示文本。
    public string DirtyText => IsDirty ? "● 有未保存修改" : "";

    // ---------------- 候选值 ----------------

    public IReadOnlyList<string> SensorOptions
        => SensorHub.Sensors.Select(s => s.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToArray();

    public IReadOnlyList<string> AxisOptions
        => MotionHub.Axes.Select(a => a.DisplayName).ToArray();

    public IReadOnlyList<string> DirectionOptions { get; } = new[] { "正方向", "负方向" };

    /// <summary>控制方式候选（压力闭环 / 间隙闭环 / 触零退距）。</summary>
    public IReadOnlyList<string> ControlModeOptions => PressureControlModes.All;

    /// <summary>间隙传感器候选：优先列出类型=距离/位移的传感器。</summary>
    public IReadOnlyList<string> GapSensorOptions
    {
        get
        {
            var all = SensorHub.Sensors.Where(s => !string.IsNullOrWhiteSpace(s.Name)).ToList();
            var preferred = all.Where(s =>
                s.Kind is SensorKinds.Distance or SensorKinds.Displacement).Select(s => s.Name).ToList();
            preferred.AddRange(all.Select(s => s.Name).Where(n => !preferred.Contains(n)));
            return preferred;
        }
    }

    public IReadOnlyList<string> OutputOptions
    {
        get
        {
            var list = new List<string> { "" };
            try
            {
                list.AddRange(IoHub.Store.Load()
                    .Where(f => f.IsOutput)
                    .Select(f => f.Name)
                    .Distinct(StringComparer.OrdinalIgnoreCase));
            }
            catch
            {
                // 读 IO.ini 失败就当没候选
            }

            return list;
        }
    }

    // ---------------- 载入 / 增删 / 保存 ----------------

    /// 加载FromHub。
    public void LoadFromHub()
    {
        Profiles.Clear();
        foreach (var profile in PressureLoopHub.Profiles)
            Profiles.Add(Track(new PressureLoopRow(profile.Clone())));

        IsDirty = false;
        Selected = Profiles.FirstOrDefault();

        if (Profiles.Count == 0)
        {
            StatusText = "还没有压胶方案：点「新增方案」，选传感器和轴，填目标压力/允差就能用" +
                         "（流程里用「压力闭环压胶」动作 + 方案名引用）。";
        }
        else
        {
            StatusText = $"已载入 {Profiles.Count} 个压胶方案（{PressureLoopHub.ConfigPath}）";
        }
    }

    public PressureLoopRow AddProfile(string? name = null)
    {
        var profile = PressureLoopProfile.CreateDefault(Profiles.Count + 1);
        if (!string.IsNullOrWhiteSpace(name))
            profile.Name = name;
        else
            profile.Name = UniqueName(profile.Name);

        // 默认带一个压力传感器/轴，省得漏选
        var sensor = SensorHub.Sensors.FirstOrDefault(s =>
            string.Equals(s.Kind, SensorKinds.Pressure, StringComparison.OrdinalIgnoreCase));
        if (sensor is not null)
        {
            profile.SensorName = sensor.Name;
            profile.TargetPressure = 10;
            profile.Tolerance = Math.Max(0.1, Math.Round(10 * 0.05, 3));
        }
        else if (SensorHub.Sensors.Count > 0 && string.IsNullOrWhiteSpace(profile.SensorName))
        {
            profile.SensorName = SensorHub.Sensors[0].Name;
        }

        var axis = MotionHub.Axes.FirstOrDefault(a => a.DisplayName.Contains('Z'))
                   ?? MotionHub.Axes.FirstOrDefault();
        if (axis is not null)
            profile.AxisName = axis.DisplayName;

        var row = Track(new PressureLoopRow(profile));
        Profiles.Add(row);
        Selected = row;
        MarkDirty($"已新增「{profile.Name}」，请确认传感器 / 轴 / 目标压力");
        return row;
    }

    public void DuplicateSelected()
    {
        if (_selected is null)
            return;

        var clone = _selected.Model.Clone();
        clone.Name = UniqueName($"{clone.Name}-副本");
        var row = Track(new PressureLoopRow(clone));
        var index = Profiles.IndexOf(_selected);
        Profiles.Insert(index + 1, row);
        Selected = row;
        MarkDirty($"已复制为「{clone.Name}」");
    }

    public void RemoveSelected()
    {
        if (_selected is null)
            return;

        var removed = _selected;
        var index = Profiles.IndexOf(removed);
        Profiles.Remove(removed);
        Selected = Profiles.Count == 0 ? null : Profiles[Math.Min(index, Profiles.Count - 1)];
        MarkDirty($"已删除「{removed.Name}」");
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
        MarkDirty();
    }

    /// <summary>保存到 PressureLoops.ini；有错就把原因写进 StatusText 并返回 false。</summary>
    public bool Save()
    {
        if (!Validate(out var error))
        {
            StatusText = error;
            return false;
        }

        try
        {
            PressureLoopHub.Update(Profiles.Select(p => p.Model));
            IsDirty = false;
            StatusText = $"已保存 {Profiles.Count} 个压胶方案到 {PressureLoopHub.ConfigPath}（流程里立即可用）";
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
        if (Profiles.Count == 0)
        {
            error = "至少需要一个压胶方案";
            return false;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Profiles)
        {
            var p = row.Model;
            var name = (p.Name ?? "").Trim();
            if (name.Length == 0)
            {
                error = "有方案名称为空";
                return false;
            }

            if (!names.Add(name))
            {
                error = $"方案名称重复：「{name}」";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(p.SensorName) && SensorHub.Find(p.SensorName) is null)
            {
                error = $"方案「{name}」的传感器「{p.SensorName}」不存在（请先到「传感器参数设置」里建）";
                return false;
            }

            if (!string.IsNullOrWhiteSpace(p.AxisName) && FindAxis(p.AxisName) is null)
            {
                error = $"方案「{name}」的轴「{p.AxisName}」不在 Motor.ini 中";
                return false;
            }

            if (p.IsTouchRetract && !p.ProbeEnabled)
            {
                error = $"方案「{name}」是「触零退距」：必须勾选「启用接触探测」，否则不知道“间隙 0”在哪";
                return false;
            }

            // 间隙/触零退距：间隙传感器不能和压力传感器是同一个，否则“实测间隙”其实是压力
            if ((p.IsGapControl || p.IsTouchRetract)
                && !string.IsNullOrWhiteSpace(p.GapSensorName)
                && !string.IsNullOrWhiteSpace(p.SensorName))
            {
                var gapSensor = SensorHub.Find(p.GapSensorName);
                var same = string.Equals(p.GapSensorName?.Trim(), p.SensorName?.Trim(), StringComparison.OrdinalIgnoreCase)
                           || (gapSensor is not null &&
                               (string.Equals(gapSensor.Key, p.SensorName, StringComparison.OrdinalIgnoreCase)
                                || string.Equals(gapSensor.Name, p.SensorName, StringComparison.OrdinalIgnoreCase)));
                if (same)
                {
                    error = $"方案「{name}」：间隙传感器和压力传感器不能是同一个「{p.GapSensorName}」" +
                            "（间隙要量位移，压力表量不出来）";
                    return false;
                }

                if (gapSensor is not null && gapSensor.Kind is not (SensorKinds.Distance or SensorKinds.Displacement))
                {
                    error = $"方案「{name}」：间隙传感器「{gapSensor.Name}」类型是「{gapSensor.Kind}」，" +
                            "做间隙闭环请用 类型=距离/位移 的传感器（触零退距只做参考则无妨）";
                    return false;
                }
            }

            if (p.IsGapControl)
            {
                if (string.IsNullOrWhiteSpace(p.GapSensorName))
                {
                    error = $"方案「{name}」是「间隙闭环」：必须选间隙传感器（类型=距离/位移）";
                    return false;
                }

                if (SensorHub.Find(p.GapSensorName) is null)
                {
                    error = $"方案「{name}」的间隙传感器「{p.GapSensorName}」不存在（请到「传感器参数设置」里建）";
                    return false;
                }

                if (p.TargetGap <= 0)
                {
                    error = $"方案「{name}」目标间隙必须大于 0（如 10 μm）";
                    return false;
                }

                if (p.GapTolerance <= 0 || p.GapTolerance >= p.TargetGap)
                {
                    error = $"方案「{name}」间隙允差必须大于 0 且小于目标间隙（10 μm 的间隙一般给 ±0.5~1）";
                    return false;
                }

                if (p.GapStepGain <= 0 || p.GapStepGain > 3)
                {
                    error = $"方案「{name}」间隙步长增益需在 0~3（建议 0.5~1；大了会在目标间隙附近来回过冲）";
                    return false;
                }

                if (p.OverPressure <= 0)
                {
                    error = $"方案「{name}」是「间隙闭环」：请设「超压保护」作为力上限，否则压到硬停也没人管";
                    return false;
                }
            }

            if (p.IsTouchRetract)
            {
                if (p.TargetGap <= 0)
                {
                    error = $"方案「{name}」目标间隙（退回距离）必须大于 0";
                    return false;
                }

                if (Math.Abs(p.RetractCompensation) > 100)
                {
                    error = $"方案「{name}」弹性补偿绝对值过大（>100），请确认单位（μm / 度）";
                    return false;
                }
            }

            if (p.IsPressureControl && p.TargetPressure <= 0)
            {
                error = $"方案「{name}」目标压力必须大于 0";
                return false;
            }

            if (p.IsPressureControl && (p.Tolerance <= 0 || p.Tolerance >= p.TargetPressure))
            {
                error = $"方案「{name}」允差必须大于 0 且小于目标压力（建议取目标值的 2%~10%）";
                return false;
            }

            if (p.MaxTravel <= 0)
            {
                error = $"方案「{name}」最大行程必须大于 0（建议 1~5 mm）";
                return false;
            }

            if (p.TimeoutSeconds <= 0)
            {
                error = $"方案「{name}」超时秒数必须大于 0";
                return false;
            }

            if (p.ApproachSpeed <= 0 || p.PressSpeed <= 0 || p.BackoffSpeed <= 0)
            {
                error = $"方案「{name}」快进/细压/退让速度都必须大于 0";
                return false;
            }

            if (p.MinStep <= 0 || p.MaxStep < p.MinStep)
            {
                error = $"方案「{name}」最小步长必须大于 0，且最大步长 ≥ 最小步长";
                return false;
            }

            if (p.StepGain <= 0)
            {
                error = $"方案「{name}」步长增益必须大于 0";
                return false;
            }

            if (p.ContactDelta <= 0 && p.NoiseMultiplier <= 0)
            {
                error = $"方案「{name}」接触阈值必须大于 0（或者把「噪声倍数」设成 > 0，让它按噪声自动取阈值）";
                return false;
            }

            if (p.FilterSamples is < 1 or > 21)
            {
                error = $"方案「{name}」滤波样本数需在 1~21（1 = 不滤波）";
                return false;
            }

            if (p.NoiseMultiplier is < 0 or > 50)
            {
                error = $"方案「{name}」噪声倍数需在 0~50（0 = 不做自适应，建议 5~10）";
                return false;
            }

            if (p.ProbeEnabled)
            {
                if (p.LiftDistance < 0)
                {
                    error = $"方案「{name}」上抬距离不能为负";
                    return false;
                }

                if (p.LiftSpeed <= 0)
                {
                    error = $"方案「{name}」上抬速度必须大于 0";
                    return false;
                }

                if (p.LiftSettleMs is < 0 or > 5000)
                {
                    error = $"方案「{name}」上抬停留需在 0~5000 ms";
                    return false;
                }

                if (p.ContactConfirmMs is < 0 or > 5000)
                {
                    error = $"方案「{name}」接触确认需在 0~5000 ms（0 = 不确认，不建议）";
                    return false;
                }

                if (p.ProbeMaxTravel <= 0)
                {
                    error = $"方案「{name}」探测最大行程必须大于 0（建议 1~5 mm）";
                    return false;
                }

                if (p.ProbeStep < 0 || p.BackoffAfterContact < 0)
                {
                    error = $"方案「{name}」探测步长 / 接触后回退不能为负";
                    return false;
                }

                if (p.ContinuousTriggerRatio is < 0.05 or > 1.0)
                {
                    error = $"方案「{name}」连续靠近触发比例需在 0.05~1（建议 0.2：到阈值 20% 就缓停）";
                    return false;
                }

                if (p.StopSettleMs is < 0 or > 3000)
                {
                    error = $"方案「{name}」缓停后停留需在 0~3000 ms";
                    return false;
                }

                if (p.ClearBackoffStep < 0 || p.ClearBackoffStep > 5000)
                {
                    error = $"方案「{name}」脱离后退步长需在 0~5000（0 = 用探测步长）";
                    return false;
                }

                if (p.CreepSpeed is < 0 or > 20000)
                {
                    error = $"方案「{name}」慢爬速度需在 0~20000 pps（0 = 不慢爬，直接在阈值处停）";
                    return false;
                }

                if (p.ContinuousApproach && p.ApproachSpeed <= 0)
                {
                    error = $"方案「{name}」开了连续靠近：快进速度必须大于 0";
                    return false;
                }
            }

            if (!string.IsNullOrWhiteSpace(p.OnTargetIo)
                && FindOutput(p.OnTargetIo) is null)
            {
                error = $"方案「{name}」的到位 IO「{p.OnTargetIo}」不在 IO 设置里";
                return false;
            }
        }

        error = "";
        return true;
    }

    // ---------------- 实时压力 / 试压 ----------------

    /// <summary>读一次所选方案的传感器（界面每秒刷新 / 试压前看一眼）。</summary>
    public async Task RefreshLiveAsync()
    {
        var profile = SelectedProfile;
        if (profile is null)
        {
            LivePressureText = "—";
            return;
        }

        var sensor = SensorHub.Find(profile.SensorName);
        if (sensor is null)
        {
            LivePressureText = string.IsNullOrWhiteSpace(profile.SensorName)
                ? "未选传感器"
                : $"传感器「{profile.SensorName}」不存在";
            return;
        }

        try
        {
            var reading = await SensorService.ReadAsync(sensor).ConfigureAwait(true);
            LivePressureText = reading.Ok ? reading.Text : $"读不到（{reading.Error}）";
        }
        catch (Exception ex)
        {
            LivePressureText = $"读不到（{ex.Message}）";
        }

        await RefreshLiveGapAsync(profile).ConfigureAwait(true);
    }

    /// <summary>读一次所选方案的间隙传感器（没有配置就显示 —）。</summary>
    private async Task RefreshLiveGapAsync(PressureLoopProfile profile)
    {
        if (string.IsNullOrWhiteSpace(profile.GapSensorName))
        {
            LiveGapText = "—（方案里没填间隙传感器）";
            return;
        }

        var gapSensor = SensorHub.Find(profile.GapSensorName);
        if (gapSensor is null)
        {
            LiveGapText = $"传感器「{profile.GapSensorName}」不存在";
            return;
        }

        try
        {
            var reading = await SensorService.ReadAsync(gapSensor).ConfigureAwait(true);
            LiveGapText = reading.Ok ? reading.Text : $"读不到（{reading.Error}）";
        }
        catch (Exception ex)
        {
            LiveGapText = $"读不到（{ex.Message}）";
        }
    }

    /// <summary>按当前方案真的压一次（危险动作，调用方负责确认框）。</summary>
    public async Task TestAsync()
    {
        var profile = SelectedProfile;
        if (profile is null)
        {
            StatusText = "请先选择一个压胶方案";
            return;
        }

        if (!Validate(out var error))
        {
            StatusText = error;
            return;
        }

        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        IsBusy = true;
        StatusText = "压胶中…";

        var progress = new Progress<string>(message => StatusText = message);
        try
        {
            var report = await PressureLoopRunner.RunAsync(profile.Clone(), progress, _cts.Token)
                .ConfigureAwait(true);

            StatusText = report.Message;
        }
        catch (OperationCanceledException)
        {
            StatusText = "已取消压胶";
        }
        catch (Exception ex)
        {
            StatusText = $"压胶异常：{ex.GetType().Name} - {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            await RefreshLiveAsync().ConfigureAwait(true);
        }
    }

    public void CancelTest() => _cts?.Cancel();

    /// <summary>直接停轴（急停用 sudden_stop），比取消循环更硬。</summary>
    public async Task StopAxisAsync()
    {
        var axis = SelectedProfile is null ? null : FindAxis(SelectedProfile.AxisName);
        _cts?.Cancel();

        if (axis is null)
        {
            StatusText = "没有可停止的轴（未选轴或轴不存在）";
            return;
        }

        try
        {
            var result = await MotionHub.Service.StopAsync(axis.Key, emergency: true).ConfigureAwait(true);
            StatusText = $"已停止「{axis.DisplayName}」：{result.Message}";
        }
        catch (Exception ex)
        {
            StatusText = $"停止失败：{ex.Message}";
        }
    }

    // ---------------- 内部 ----------------

    private Motor.AxisConfig? FindAxis(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        return MotionHub.Service.Get(text.Trim())
               ?? MotionHub.Axes.FirstOrDefault(a =>
                   string.Equals(a.DisplayName, text.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static IoFunctionConfig? FindOutput(string name)
    {
        try
        {
            return IoHub.Store.Load().FirstOrDefault(f =>
                f.IsOutput && string.Equals(f.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
        }
        catch
        {
            return null;
        }
    }

    private PressureLoopRow Track(PressureLoopRow row)
    {
        row.PropertyChanged += OnRowChanged;
        return row;
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(PressureLoopRow.Name)
            or nameof(PressureLoopRow.Enabled))
        {
            MarkDirty();
        }
    }

    private void MarkDirty(string? status = null)
    {
        IsDirty = true;
        if (!string.IsNullOrWhiteSpace(status))
            StatusText = status;
    }

    private string UniqueName(string baseName)
    {
        var name = (baseName ?? "压胶方案").Trim();
        if (name.Length == 0)
            name = "压胶方案";

        if (!Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            return name;

        var index = 2;
        while (Profiles.Any(p => string.Equals(p.Name, $"{name}{index}", StringComparison.OrdinalIgnoreCase)))
            index++;

        return $"{name}{index}";
    }

    /// <summary>界面上的数字框失焦后才写回，这里给「摘要」一次刷新机会。</summary>
    public void RefreshSummary()
    {
        OnPropertyChanged(nameof(Summary));
        _selected?.Refresh();
    }

    internal static bool TryNumber(string? text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
           || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
