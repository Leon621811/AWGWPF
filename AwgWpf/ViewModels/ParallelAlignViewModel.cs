using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AwgWpf.Coupling;
using AwgWpf.Motion;
using AwgWpf.Sensor;

namespace AwgWpf.ViewModels;

/// <summary>调平方案列表里的一行。</summary>
public sealed class ParallelAlignRow : ObservableObject
{
    public ParallelAlignRow(ParallelAlignProfile profile) => Model = profile;

    public ParallelAlignProfile Model { get; }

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

/// <summary>调平方案设置窗口的 ViewModel。</summary>
public sealed class ParallelAlignViewModel : ObservableObject
{
    private ParallelAlignRow? _selected;
    private string _statusText = "";
    private string _livePressureText = "—";
    private bool _isBusy;
    private bool _isDirty;
    private CancellationTokenSource? _cts;

    public ParallelAlignViewModel() => LoadFromHub();

    public ObservableCollection<ParallelAlignRow> Profiles { get; } = new();

    public string ConfigPath => ParallelAlignHub.ConfigPath;

    public ParallelAlignRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value))
                return;
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(CalibrationInfoText));
        }
    }

    public ParallelAlignProfile? SelectedProfile => _selected?.Model;

    /// 是否有Selection。
    public bool HasSelection => _selected is not null;

    public string Summary => _selected?.Model.Describe() ?? "";

    public string CalibrationInfoText
    {
        get
        {
            var p = SelectedProfile;
            if (p is null || !p.IsFourPoint)
                return "";
            if (p.HasCustomMatrix)
                return $"当前使用方案手填 2×2 矩阵：{TiltMatrix.FromProfile(p).Describe()}";
            var key = ParallelAlignCalibrationHub.KeyFor(p);
            if (ParallelAlignCalibrationHub.TryGet(key, out var learned) && learned.Samples > 0)
                return $"自动学习矩阵：{learned.Describe()}；本次四点法会直接使用";
            return "自动标定：尚无样本，本次先用单位阵；首轮修正后根据复测响应自动更新，下次运行直接生效";
        }
    }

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

    /// <summary>判据候选：深度 / 刚度。</summary>
    public IReadOnlyList<string> MeasureModeOptions => ParallelAlignMeasureModes.All;

    public IReadOnlyList<string> SensorOptions
        => SensorHub.Sensors.Select(s => s.Name).Where(n => !string.IsNullOrWhiteSpace(n)).ToArray();

    public IReadOnlyList<string> AxisOptions
        => MotionHub.Axes.Select(a => a.DisplayName).ToArray();

    // ---------------- 载入 / 增删 / 保存 ----------------

    /// 加载FromHub。
    public void LoadFromHub()
    {
        Profiles.Clear();
        foreach (var profile in ParallelAlignHub.Profiles)
            Profiles.Add(Track(new ParallelAlignRow(profile.Clone())));

        IsDirty = false;
        Selected = Profiles.FirstOrDefault();
        StatusText = Profiles.Count == 0
            ? "还没有调平方案：点「新增」，选压力传感器/压轴/θ轴，填目标力和扫描范围就能用" +
              "（流程里用「调平行（压力法）」+ 方案名引用）。"
            : $"已载入 {Profiles.Count} 个调平方案（{ParallelAlignHub.ConfigPath}）";
    }

    public ParallelAlignRow AddProfile(string? name = null)
    {
        var profile = ParallelAlignProfile.CreateDefault(Profiles.Count + 1);
        profile.Name = string.IsNullOrWhiteSpace(name) ? UniqueName(profile.Name) : UniqueName(name!);

        var sensor = SensorHub.Sensors.FirstOrDefault(s =>
            string.Equals(s.Kind, SensorKinds.Pressure, StringComparison.OrdinalIgnoreCase))
            ?? SensorHub.Sensors.FirstOrDefault();
        if (sensor is not null)
            profile.SensorName = sensor.Name;

        var zAxis = MotionHub.Axes.FirstOrDefault(a =>
                        a.Kind == Motor.AxisKind.Linear && a.DisplayName.Contains('Z'))
                    ?? MotionHub.Axes.FirstOrDefault();
        if (zAxis is not null)
            profile.ZAxisName = zAxis.DisplayName;

        var thetaAxes = MotionHub.Axes.Where(a =>
            a.Kind == Motor.AxisKind.Rotary && !IsThetaZAxis(a)).ToList();
        if (thetaAxes.Count > 0)
            profile.ThetaAxisName = thetaAxes[0].DisplayName;
        if (thetaAxes.Count > 1)
            profile.ThetaAxis2Name = thetaAxes[1].DisplayName;
        if (thetaAxes.Count <= 1)
            profile.Rounds = 1;

        // θ 轴常常是几万脉冲/度：默认速度按“1° 约 2 秒”给，否则走 0.75° 要几十秒（日志会报“轴仍在运动中”）
        if (thetaAxes.Count > 0 && thetaAxes[0].ModelFactor > 0)
        {
            var pulsesPerDegree = thetaAxes[0].ModelFactor;
            profile.ThetaSpeedPps = Math.Clamp(pulsesPerDegree * 2.0, 500, 300000);
        }

        // 几何类（四点/间隙三点）的默认轴：X/Y 平移轴、以及“沿 X 由绕 Y 的轴修、沿 Y 由绕 X 的轴修”
        var linear = MotionHub.Axes.Where(a => !a.DisplayName.Contains('θ')).ToList();
        var xAxis = linear.FirstOrDefault(a => a.DisplayName.Contains('X'))
                    ?? linear.FirstOrDefault();
        if (xAxis is not null)
            profile.XAxisName = xAxis.DisplayName;
        var yAxis = linear.FirstOrDefault(a => a.DisplayName.Contains('Y') && a != xAxis)
                    ?? linear.FirstOrDefault(a => a != xAxis);
        if (yAxis is not null)
            profile.YAxisName = yAxis.DisplayName;

        var thetaForX = thetaAxes.FirstOrDefault(a => a.DisplayName.Contains("θY"))
                        ?? thetaAxes.FirstOrDefault();
        if (thetaForX is not null)
            profile.TiltXAxisName = thetaForX.DisplayName;
        var thetaForY = thetaAxes.FirstOrDefault(a => a.DisplayName.Contains("θX") && a != thetaForX)
                        ?? thetaAxes.FirstOrDefault(a => a != thetaForX);
        if (thetaForY is not null)
            profile.TiltYAxisName = thetaForY.DisplayName;

        var gapSensor = SensorHub.Sensors.FirstOrDefault(s =>
                            s.Kind.Contains("位移", StringComparison.OrdinalIgnoreCase)
                            || s.Kind.Contains("间隙", StringComparison.OrdinalIgnoreCase)
                            || s.Kind.Contains("位移", StringComparison.Ordinal)
                            || s.Name.Contains("间隙", StringComparison.Ordinal))
                        ?? SensorHub.Sensors.FirstOrDefault(s => !string.Equals(s.Name, profile.SensorName,
                            StringComparison.OrdinalIgnoreCase));
        if (gapSensor is not null)
            profile.GapSensorName = gapSensor.Name;

        var row = Track(new ParallelAlignRow(profile));
        Profiles.Add(row);
        Selected = row;
        MarkDirty($"已新增「{profile.Name}」，请在「③ 方案类型」里选做法，再确认该页签里的参数");
        return row;
    }

    public void DuplicateSelected()
    {
        if (_selected is null)
            return;

        var clone = _selected.Model.Clone();
        clone.Name = UniqueName($"{clone.Name}-副本");
        var row = Track(new ParallelAlignRow(clone));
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
            ParallelAlignHub.Update(Profiles.Select(p => p.Model));
            IsDirty = false;
            StatusText = $"已保存 {Profiles.Count} 个调平方案到 {ParallelAlignHub.ConfigPath}（流程里立即可用）";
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
            error = "至少需要一个调平方案";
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

            // ---------------- 几何类（四点 / 间隙三点）：只用平面高差，参数完全不同 ----------------
            if (p.IsGeometric)
            {
                if (!ValidateGeometric(p, name, out error))
                    return false;
                continue;
            }

            if (string.IsNullOrWhiteSpace(p.SensorName) || SensorHub.Find(p.SensorName) is null)
            {
                error = $"方案「{name}」的压力传感器「{p.SensorName}」不存在（请到「传感器参数设置」里建）";
                return false;
            }

            if (string.IsNullOrWhiteSpace(p.ZAxisName) || FindAxis(p.ZAxisName) is null)
            {
                error = $"方案「{name}」的压轴「{p.ZAxisName}」不在 Motor.ini 中";
                return false;
            }

            if (string.IsNullOrWhiteSpace(p.ThetaAxisName) || FindAxis(p.ThetaAxisName) is null)
            {
                error = $"方案「{name}」的 θ轴1「{p.ThetaAxisName}」不在 Motor.ini 中";
                return false;
            }

            if (p.IsThetaYDepthPeak)
            {
                var thetaY = FindAxis(p.ThetaAxisName)!;
                if (thetaY.Kind != Motor.AxisKind.Rotary || !IsThetaYAxis(thetaY))
                {
                    error = $"方案「{name}」的单轴最深 Z 方案只能选择输入 θY 旋转轴，不能选 θX/θZ 或直线轴";
                    return false;
                }

                var pressZ = FindAxis(p.ZAxisName)!;
                if (pressZ.Kind != Motor.AxisKind.Linear)
                {
                    error = $"方案「{name}」的压轴必须选择移动上方棱镜的输入 Z 直线轴";
                    return false;
                }

                if (p.ThetaYPivotOffsetXUm is < -20000 or > 20000)
                {
                    error = $"方案「{name}」的 θY 旋转中心 X 偏置需在 ±20000μm 内";
                    return false;
                }

                if (p.ThetaYPivotOffsetZUm is < -20000 or > 20000)
                {
                    error = $"方案「{name}」的 θY 旋转中心 Z 偏置需在 ±20000μm 内";
                    return false;
                }

                if (p.ThetaYContactHalfLengthUm is < 50 or > 20000)
                {
                    error = $"方案「{name}」的接触区 X 半长需在 50~20000μm（按棱镜实际接触尺寸填，宁大勿小）";
                    return false;
                }

                if (p.TargetForce <= 0 || p.ForceLimit <= p.TargetForce)
                {
                    error = $"方案「{name}」的目标力增量必须大于 0，力上限增量必须大于目标力";
                    return false;
                }

                if (p.HasStepDegrees
                    && (int)Math.Floor(p.HalfAngleDegrees / p.StepDegrees + 1e-9) * 2 + 1 < 5)
                {
                    error = $"方案「{name}」的固定扫描步长太大，首轮不足 5 个点，无法分别拟合偏心峰左右两支";
                    return false;
                }
            }

            if (!p.IsThetaYDepthPeak && p.HasSecondAxis)
            {
                if (FindAxis(p.ThetaAxis2Name) is null)
                {
                    error = $"方案「{name}」的 θ轴2「{p.ThetaAxis2Name}」不在 Motor.ini 中";
                    return false;
                }

                if (string.Equals(p.ThetaAxis2Name.Trim(), p.ThetaAxisName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    error = $"方案「{name}」的 θ轴1 和 θ轴2 是同一根，交替调没有意义";
                    return false;
                }
            }

            if (p.Rounds is < 1 or > 5)
            {
                error = $"方案「{name}」轮数需在 1~5（两个 θ 轴一般 2~3 轮）";
                return false;
            }

            if (p.EffectiveLockForce <= 0)
            {
                error = p.IsPressureCurve
                    ? $"方案「{name}」的「阈值压力」必须大于 0（逼近到这股力就锁 Z）"
                    : $"方案「{name}」目标力必须大于 0";
                return false;
            }

            if (p.IsLockedDepth)
            {
                if (p.ForceLimit <= 0)
                {
                    error = $"方案「{name}」用「{p.MeasureModeText}」时必须填「力上限」" +
                            "（Z 锁住后转 θ 时压力会成倍升高，这是唯一保护）";
                    return false;
                }

                if (p.EffectiveLockForce > p.ForceLimit * 0.5)
                {
                    error = $"方案「{name}」锁 Z 的力 {p.EffectiveLockForce:0.###} 已超过力上限的一半 —— " +
                            "定深扫描时压力会随角度成倍变化，很容易中途撞「力上限」。建议设成力上限的 1/5~1/4";
                    return false;
                }

                if (p.PeakDepthUm is < 0 or > 200)
                {
                    error = $"方案「{name}」的「追加压入」需在 0~200μm（一般填 0；曲线太平再给 10~50）";
                    return false;
                }
            }
            else if (p.ForceLimit > 0 && p.ForceLimit <= p.TargetForce)
            {
                error = $"方案「{name}」力上限必须大于目标力（建议 1.5~3 倍），否则一压就停";
                return false;
            }

            if (p.IsStiffness)
            {
                if (p.ForceLow <= 0)
                {
                    error = $"方案「{name}」刚度法需要「低力」大于 0";
                    return false;
                }

                if (p.ForceLow >= p.TargetForce * 0.8)
                {
                    error = $"方案「{name}」刚度法的「低力」要明显低于「目标力」" +
                            $"（建议目标力的 20%~50%），否则两点太近、刚度算不准";
                    return false;
                }
            }

            if (p.HalfAngleDegrees is <= 0 or > 10)
            {
                error = $"方案「{name}」扫描半角需在 0~10 度（建议 1~3）";
                return false;
            }

            if (p.MaxAngleDegrees < p.HalfAngleDegrees)
            {
                error = $"方案「{name}」最大角度必须 ≥ 扫描半角";
                return false;
            }

            // 固定步长：0 = 自动；>0 时必须 ≤ 半角、点数不超 61、且不细于 θ 轴分辨率
            if (p.StepDegrees < 0)
            {
                error = $"方案「{name}」的「扫描步长」不能是负数（0 = 按点数自动分）";
                return false;
            }

            if (p.HasStepDegrees)
            {
                if (p.StepDegrees > p.HalfAngleDegrees)
                {
                    error = $"方案「{name}」的「扫描步长」({p.StepDegrees:0.####}°) 比「扫描半角」({p.HalfAngleDegrees:0.##}°) 还大，" +
                            "这样只会测到中点一个点：把半角加大或步长改小";
                    return false;
                }

                // 先查“太细”——这比“点数太多”更能说明问题
                var theta = FindAxis(p.ThetaAxisName);
                if (theta is { ModelFactor: > 0 } && p.StepDegrees * theta.ModelFactor < 1)
                {
                    error = $"方案「{name}」的步长 {p.StepDegrees:0.#####}° ≈ {p.StepDegrees * theta.ModelFactor:0.###} 脉冲，" +
                            $"比 θ 轴「{theta.DisplayName}」的分辨率还细，发不下去：至少 {1 / theta.ModelFactor:0.#####}°";
                    return false;
                }

                var count = 2 * (int)Math.Floor(p.HalfAngleDegrees / p.StepDegrees) + 1;
                if (count > 61)
                {
                    error = $"方案「{name}」按步长 {p.StepDegrees:0.#####}°、半角 {p.HalfAngleDegrees:0.##}° 要扫 {count} 点，" +
                            "太多（上限 61）：把半角改小或步长改大";
                    return false;
                }

            }

            if (p.FastSweep && p.SweepSettleMs is < 5 or > 500)
            {
                error = $"方案「{name}」的「扫掠停留」需在 5~500ms（建议 20~40）";
                return false;
            }

            if (p.Points is < 3 or > 9)
            {
                error = $"方案「{name}」采样点数需在 3~9（建议 5）";
                return false;
            }

            if (p.ThetaSpeedPps <= 0)
            {
                error = $"方案「{name}」θ 速度必须大于 0";
                return false;
            }

            if (p.ThetaSpeedPps > 500000)
            {
                error = $"方案「{name}」θ 速度过大（>500000 pps），控制卡可能不支持";
                return false;
            }

            if (p.ApproachSpeed <= 0 || p.PressSpeed <= 0 || p.BackoffSpeed <= 0)
            {
                error = $"方案「{name}」快进/细压/退让速度都必须大于 0";
                return false;
            }

            if (p.Clearance <= 0)
            {
                error = $"方案「{name}」退开距离必须大于 0（建议 50~200μm）";
                return false;
            }

            if (p.DwellMs is < 20 or > 3000)
            {
                error = $"方案「{name}」停留需在 20~3000 ms";
                return false;
            }

            if (p.TimeoutSeconds < 30)
            {
                error = $"方案「{name}」超时需 ≥30 秒（多轴多轮会比较久）";
                return false;
            }
        }

        error = "";
        return true;
    }

    /// <summary>
    /// 几何类（四点 / 间隙三点）的校验：只用平面高差算角度，所以**不校验**扫描半角/点数/目标力这些。
    /// </summary>
    private bool ValidateGeometric(ParallelAlignProfile p, string name, out string error)
    {
        error = "";

        if (p.Rounds is < 2 or > 4)
        {
            error = $"方案「{name}」几何类的轮数需在 2~4（最后一轮当复核，所以至少 2）";
            return false;
        }

        var xConfig = FindAxis(p.XAxisName);
        if (string.IsNullOrWhiteSpace(p.XAxisName) || xConfig is null)
        {
            error = $"方案「{name}」的 X 轴「{p.XAxisName}」不在 Motor.ini 中（取点要在 X 上移 ±间距）";
            return false;
        }
        if (xConfig.Kind != Motor.AxisKind.Linear)
        {
            error = $"方案「{name}」的 X 轴「{p.XAxisName}」不是直线轴；这里只能选移动 Lens 的输入 X/Y/Z";
            return false;
        }

        var yConfig = FindAxis(p.YAxisName);
        if (string.IsNullOrWhiteSpace(p.YAxisName) || yConfig is null)
        {
            error = $"方案「{name}」的 Y 轴「{p.YAxisName}」不在 Motor.ini 中";
            return false;
        }
        if (yConfig.Kind != Motor.AxisKind.Linear)
        {
            error = $"方案「{name}」的 Y 轴「{p.YAxisName}」不是直线轴；这里只能选移动 Lens 的输入 X/Y/Z";
            return false;
        }

        if (string.Equals(p.XAxisName.Trim(), p.YAxisName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            error = $"方案「{name}」的 X 轴和 Y 轴是同一根";
            return false;
        }

        var thetaForX = FindAxis(p.TiltXAxisName);
        if (string.IsNullOrWhiteSpace(p.TiltXAxisName) || thetaForX is null)
        {
            error = $"方案「{name}」的「沿 X 倾斜修正轴」「{p.TiltXAxisName}」不在 Motor.ini 中" +
                    "（通常填绕 Y 转的那根 θ 轴）";
            return false;
        }
        if (thetaForX.Kind != Motor.AxisKind.Rotary || IsThetaZAxis(thetaForX))
        {
            error = $"方案「{name}」的「沿 X 倾斜修正轴」「{p.TiltXAxisName}」必须是输入 θX/θY 一类旋转轴；θZ 只调整 Lens 的面内旋转，不参与调平";
            return false;
        }

        var thetaForY = FindAxis(p.TiltYAxisName);
        if (string.IsNullOrWhiteSpace(p.TiltYAxisName) || thetaForY is null)
        {
            error = $"方案「{name}」的「沿 Y 倾斜修正轴」「{p.TiltYAxisName}」不在 Motor.ini 中" +
                    "（通常填绕 X 转的那根 θ 轴）";
            return false;
        }
        if (thetaForY.Kind != Motor.AxisKind.Rotary || IsThetaZAxis(thetaForY))
        {
            error = $"方案「{name}」的「沿 Y 倾斜修正轴」「{p.TiltYAxisName}」必须是输入 θX/θY 一类旋转轴；θZ 只调整 Lens 的面内旋转，不参与调平";
            return false;
        }

        if (string.Equals(p.TiltXAxisName.Trim(), p.TiltYAxisName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            error = $"方案「{name}」的两个方向用了同一根 θ 轴，无法分别修 X/Y 倾斜";
            return false;
        }

        if (p.ProbeSpanUm is < 20 or > 20000)
        {
            error = $"方案「{name}」的「取点间距」需在 20~20000μm（建议 ±(FA 长度的 30~40%)）";
            return false;
        }

        if (p.TiltToleranceDeg is <= 0 or > 1)
        {
            error = $"方案「{name}」的「倾斜公差」需在 0~1°（建议 0.02°）";
            return false;
        }

        if (p.MaxCorrectionDeg is <= 0 or > 30)
        {
            error = $"方案「{name}」的「最大修正角」需在 0~30°（建议 3~5°，防止符号错了把机构转飞）";
            return false;
        }

        if (p.IsFourPoint)
        {
            if (string.IsNullOrWhiteSpace(p.SensorName) || SensorHub.Find(p.SensorName) is null)
            {
                error = $"方案「{name}」的压力传感器「{p.SensorName}」不存在";
                return false;
            }

            var zConfig = FindAxis(p.ZAxisName);
            if (string.IsNullOrWhiteSpace(p.ZAxisName) || zConfig is null)
            {
                error = $"方案「{name}」的压轴「{p.ZAxisName}」不在 Motor.ini 中";
                return false;
            }
            if (zConfig.Kind != Motor.AxisKind.Linear)
            {
                error = $"方案「{name}」的压轴「{p.ZAxisName}」不是直线轴；这里只能选移动 Lens 的输入 Z";
                return false;
            }

            if (p.ProbeForce <= 0)
            {
                error = $"方案「{name}」的「取点力」必须大于 0（建议 1~5）";
                return false;
            }

            if (p.ProbeApproachGapUm is < 20 or > 1000)
            {
                error = $"方案「{name}」的「预测悬停间隙」需在 20~1000μm（建议 80~250）";
                return false;
            }

            if (p.ProbeApproachStepUm is < 1 or > 50)
            {
                error = $"方案「{name}」的「轻触步长」需在 1~50μm（建议 4~10）";
                return false;
            }

            var det = p.MatrixXX * p.MatrixYY - p.MatrixXY * p.MatrixYX;
            if (!double.IsFinite(p.MatrixXX) || !double.IsFinite(p.MatrixXY)
                || !double.IsFinite(p.MatrixYX) || !double.IsFinite(p.MatrixYY)
                || Math.Abs(det) < 0.05)
            {
                error = $"方案「{name}」的 2×2 修正矩阵不可用（元素需有限且行列式不能接近 0）";
                return false;
            }

            // 取点中心：两个都填才生效；只填一个等于没填，容易让人以为已经固定了
            var hasCx = !double.IsNaN(p.ProbeCenterX);
            var hasCy = !double.IsNaN(p.ProbeCenterY);
            if (hasCx != hasCy)
            {
                error = $"方案「{name}」的「取点中心X/Y」只填了一个：要么两个都填（固定取点位置），要么都留空（用当前位置）";
                return false;
            }

            if (hasCx && hasCy)
            {
                if (FindAxis(p.XAxisName) is { Limit.Enabled: true } xl &&
                    (p.ProbeCenterX - p.ProbeSpanUm < xl.Limit.Min || p.ProbeCenterX + p.ProbeSpanUm > xl.Limit.Max))
                {
                    error = $"方案「{name}」的取点中心 X={p.ProbeCenterX:0.###} ±{p.ProbeSpanUm:0} 超出 X 轴软限位 " +
                            $"（{xl.Limit.Min:0.###}~{xl.Limit.Max:0.###}）";
                    return false;
                }

                if (FindAxis(p.YAxisName) is { Limit.Enabled: true } yl &&
                    (p.ProbeCenterY - p.ProbeSpanUm < yl.Limit.Min || p.ProbeCenterY + p.ProbeSpanUm > yl.Limit.Max))
                {
                    error = $"方案「{name}」的取点中心 Y={p.ProbeCenterY:0.###} ±{p.ProbeSpanUm:0} 超出 Y 轴软限位 " +
                            $"（{yl.Limit.Min:0.###}~{yl.Limit.Max:0.###}）";
                    return false;
                }
            }

            if (p.ProbeForceTolerance <= 0 || p.ProbeForceTolerance >= p.ProbeForce)
            {
                error = $"方案「{name}」的「取点力带宽」要在 0~取点力 之间（建议 0.2~0.5；" +
                        "它直接决定 Z 分辨率 = 带宽 ÷ 系统刚度）";
                return false;
            }

            if (p.ForceLimit <= 0)
            {
                error = $"方案「{name}」四点点位法必须填「力上限」（取点时超了立即停，保护工件）";
                return false;
            }

            if (p.ForceLimit <= p.ProbeForce)
            {
                error = $"方案「{name}」力上限必须大于「取点力」，否则一碰就报超压";
                return false;
            }
        }
        else
        {
            // 间隙三点：必须有一个间隙/位移传感器
            if (string.IsNullOrWhiteSpace(p.GapSensorName) || SensorHub.Find(p.GapSensorName) is null)
            {
                error = $"方案「{name}」的间隙传感器「{p.GapSensorName}」不存在" +
                        "（间隙三点法必须有一个能量固定 FA 端面到移动 Lens 面间隙的传感器；没有就改用四点几何）";
                return false;
            }

            if (p.GapSamples is < 1 or > 9)
            {
                error = $"方案「{name}」的「间隙采样」需在 1~9 次";
                return false;
            }
        }

        if (p.ApproachSpeed <= 0 || p.PressSpeed <= 0)
        {
            error = $"方案「{name}」快进/细压速度都必须大于 0";
            return false;
        }

        if (p.Clearance <= 0)
        {
            error = $"方案「{name}」退开距离必须大于 0（建议 ≥100μm）";
            return false;
        }

        if (p.DwellMs is < 20 or > 3000)
        {
            error = $"方案「{name}」停留需在 20~3000 ms";
            return false;
        }

        if (p.TimeoutSeconds < 30)
        {
            error = $"方案「{name}」超时需 ≥30 秒";
            return false;
        }

        return true;
    }

    // ---------------- 实时 / 试调 ----------------

    /// 刷新LiveAsync。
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
    }

    /// <summary>按当前方案真的调一次（会反复压合，调用方负责确认框）。</summary>
    public async Task TestAsync()
    {
        var profile = SelectedProfile;
        if (profile is null)
        {
            StatusText = "请先选择一个调平方案";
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
        StatusText = "调平中…";

        var progress = new Progress<string>(message => StatusText = message);
        try
        {
            var result = await ParallelAlignRunner.RunPlanAsync(profile.Clone(), progress, _cts.Token)
                .ConfigureAwait(true);
            StatusText = result.Message;
        }
        catch (OperationCanceledException)
        {
            StatusText = "已取消调平";
        }
        catch (Exception ex)
        {
            StatusText = $"调平异常：{ex.GetType().Name} - {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            OnPropertyChanged(nameof(CalibrationInfoText));
            await RefreshLiveAsync().ConfigureAwait(true);
        }
    }

    public void CancelTest() => _cts?.Cancel();

    public async Task StopAxisAsync()
    {
        var profile = SelectedProfile;
        _cts?.Cancel();

        if (profile is null)
        {
            StatusText = "没有可停止的轴";
            return;
        }

        try
        {
            if (FindAxis(profile.ZAxisName) is { } zAxis)
                await MotionHub.Service.StopAsync(zAxis.Key, emergency: true).ConfigureAwait(true);
            foreach (var axisName in profile.Axes)
            {
                if (FindAxis(axisName) is { } thetaAxis)
                    await MotionHub.Service.StopAsync(thetaAxis.Key, emergency: true).ConfigureAwait(true);
            }

            StatusText = "已停止（急停本方案的压轴与 θ 轴）";
        }
        catch (Exception ex)
        {
            StatusText = $"停止失败：{ex.Message}";
        }
    }

    /// 刷新Summary。
    public void RefreshSummary()
    {
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(CalibrationInfoText));
        _selected?.Refresh();
    }

    /// <summary>
    /// 界面上的控件直接改了 Model（不走绑定）时，叫这里标脏 + 刷新摘要。
    /// 现在用于「② 方案类型」页签：换页签 = 换这个方案的判据/方法。
    /// </summary>
    public void NotifyEdited()
    {
        MarkDirty();
        RefreshSummary();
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

    private static bool IsThetaZAxis(Motor.AxisConfig axis)
    {
        var normalized = (axis.DisplayName + " " + axis.Key)
            .Replace(" ", "", StringComparison.Ordinal)
            .Replace("\t", "", StringComparison.Ordinal);
        return normalized.Contains("θZ", StringComparison.OrdinalIgnoreCase)
               || normalized.Contains("ThetaZ", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsThetaYAxis(Motor.AxisConfig axis)
    {
        var normalized = (axis.DisplayName + " " + axis.Key)
            .Replace(" ", "", StringComparison.Ordinal)
            .Replace("\t", "", StringComparison.Ordinal);
        return normalized.Contains("θY", StringComparison.OrdinalIgnoreCase)
               || normalized.Contains("ThetaY", StringComparison.OrdinalIgnoreCase);
    }

    private ParallelAlignRow Track(ParallelAlignRow row)
    {
        row.PropertyChanged += OnRowChanged;
        return row;
    }

    private void OnRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ParallelAlignRow.Name) or nameof(ParallelAlignRow.Enabled))
            MarkDirty();
    }

    private void MarkDirty(string? status = null)
    {
        IsDirty = true;
        if (!string.IsNullOrWhiteSpace(status))
            StatusText = status;
    }

    private string UniqueName(string baseName)
    {
        var name = (baseName ?? "调平方案").Trim();
        if (name.Length == 0)
            name = "调平方案";

        if (!Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            return name;

        var index = 2;
        while (Profiles.Any(p => string.Equals(p.Name, $"{name}{index}", StringComparison.OrdinalIgnoreCase)))
            index++;

        return $"{name}{index}";
    }
}
