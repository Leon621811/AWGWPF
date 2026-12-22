using AwgWpf.Motion;
using AwgWpf.Motor;

namespace AwgWpf.Coupling;

/// <summary>
/// 一个耦合位置（一行一个）：位置名称 + 需要保存点位/移动到的轴及其设定位置 + 每根轴的步序。
/// <para>
/// 轴以 Motor.ini 的轴 Key（段名，如 "Input X"）为键保存，所以马达设置里改名、换轴号后
/// 位置仍然对得上；轴被删掉时位置里的旧值会保留，界面上标成“轴已不存在”可手动删除。
/// </para>
/// <para>
/// 步序：同一位置里可以给轴分先后（1、2、3…）。步序相同的轴同时动，小的先走，
/// 该步全部停稳后才下发下一步——避免同时动作时机械干涉（例如 Z 轴和 θ 轴撞在一起）。
/// 缺省全部是第 1 步，和以前“所有轴一起动”的行为一致。
/// </para>
/// <para>位置按列表顺序执行，供耦合流程“移动到指定位置”使用。</para>
/// </summary>
public sealed class CouplingPosition
{
    /// <summary>步序上限（再多没意义，也防止误输入把流程拖死）。</summary>
    public const int MaxStep = 99;

    /// <summary>位置名称（供流程按名字引用，要求唯一）。</summary>
    public string Name { get; set; } = "";

    /// <summary>是否启用：停用的位置不参与流程自动执行。</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>备注（可空）。</summary>
    public string Note { get; set; } = "";

    // ---------------- 运行速度 ----------------

    /// <summary>true = 用各轴 Motor.ini 的「定点运动_高速」（默认，和以前一致）。</summary>
    public bool UseAxisDefaultSpeed { get; set; } = true;

    /// <summary>速度曲线：常速 / 梯形（加/减速）/ S 曲线。</summary>
    public MotionSpeedMode SpeedMode { get; set; } = MotionSpeedMode.ConstSpeed;

    /// <summary>最高速度（pps），也用于常速模式。</summary>
    public double SpeedPps { get; set; } = 20000;

    /// <summary>起始速度（pps，梯形/S 曲线的 Vl，0 = 从 0 起）。</summary>
    public double StartSpeedPps { get; set; }

    /// <summary>加速度（pps/s）。</summary>
    public double AccelPps2 { get; set; } = 100000;

    /// <summary>减速度（pps/s）。</summary>
    public double DecelPps2 { get; set; } = 100000;

    /// <summary>S 曲线的加/减速段时长（秒）。</summary>
    public double SCurveSeconds { get; set; } = 0.05;

    /// <summary>轴 Key → 该轴单独的速度参数（不配就用本位置的速度/轴默认速度）。</summary>
    public Dictionary<string, AxisSpeedOverride> AxisSpeeds { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// 该轴是否配置了独立速度覆盖。
    public bool HasAxisSpeed(string axisKey) => AxisSpeeds.ContainsKey(axisKey);

    /// 取指定轴的速度覆盖配置。
    public AxisSpeedOverride? SpeedOf(string axisKey)
        => AxisSpeeds.TryGetValue(axisKey, out var value) ? value : null;

    /// 设置指定轴的速度覆盖。
    public void SetAxisSpeed(string axisKey, AxisSpeedOverride speed) => AxisSpeeds[axisKey] = speed;

    /// 删除指定轴的速度覆盖。
    public void RemoveAxisSpeed(string axisKey) => AxisSpeeds.Remove(axisKey);

    /// <summary>
    /// 取某根轴这次要用的速度参数：
    /// 该轴单独配了 → 用轴的；否则用本位置统一参数；都没配（用轴默认速度）→ null（走 Motor.ini 定点运动_高速）。
    /// </summary>
    public MotionProfile? BuildProfile(string? axisKey = null)
    {
        if (!string.IsNullOrWhiteSpace(axisKey)
            && AxisSpeeds.TryGetValue(axisKey, out var overrideSpeed))
            return overrideSpeed.ToProfile();

        return UseAxisDefaultSpeed
            ? null
            : new MotionProfile(SpeedMode, SpeedPps, StartSpeedPps, AccelPps2, DecelPps2, SCurveSeconds);
    }

    /// <summary>界面/日志用的一句话速度说明。</summary>
    public string SpeedSummary
    {
        get
        {
            var common = UseAxisDefaultSpeed
                ? "各轴 Motor.ini 默认"
                : SpeedMode == MotionSpeedMode.ConstSpeed
                    ? $"常速 {SpeedPps:0} pps"
                    : $"{MotionProfile.ModeText(SpeedMode)} 最高 {SpeedPps:0} / 起始 {StartSpeedPps:0} / " +
                      $"加 {AccelPps2:0} / 减 {DecelPps2:0}" +
                      (SpeedMode == MotionSpeedMode.SCurve ? $" / S段 {SCurveSeconds:0.###}s" : "");

            var overrides = AxisSpeeds.Count;
            return overrides == 0
                ? $"速度：{common}"
                : $"速度：{common}（{overrides} 个轴单独设）";
        }
    }

    /// <summary>轴 Key → 设定位置（工程单位：直线轴 μm，旋转轴 度）。只保存勾选“参与”的轴。</summary>
    public Dictionary<string, double> AxisTargets { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>轴 Key → 步序（1 起）。只保存大于 1 的轴，缺省即第 1 步。</summary>
    public Dictionary<string, int> AxisSteps { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>参与本位置的轴数量。</summary>
    public int AxisCount => AxisTargets.Count;

    /// 是否为空（无任何轴目标）。
    public bool IsEmpty => AxisTargets.Count == 0;

    /// <summary>是否设置了分步（有轴不在第 1 步）。</summary>
    public bool HasSteps => AxisTargets.Keys.Any(key => StepOf(key) > 1);

    /// <summary>该位置一共分几步（没有任何轴时为 0）。</summary>
    public int StepCount
    {
        get
        {
            if (AxisTargets.Count == 0)
                return 0;
            return AxisTargets.Keys.Max(StepOf);
        }
    }

    /// 是否包含指定轴。
    public bool Includes(string axisKey) => AxisTargets.ContainsKey(axisKey);

    public double? ValueOf(string axisKey)
        => AxisTargets.TryGetValue(axisKey, out var value) ? value : null;

    public void Set(string axisKey, double value) => AxisTargets[axisKey] = value;

    /// <summary>取某根轴的步序（未设置 = 1）。</summary>
    public int StepOf(string axisKey)
        => AxisSteps.TryGetValue(axisKey, out var step) ? Math.Clamp(step, 1, MaxStep) : 1;

    /// <summary>设置步序；1 视为默认值，不写入 ini。</summary>
    public void SetStep(string axisKey, int step)
    {
        var value = Math.Clamp(step, 1, MaxStep);
        if (value <= 1)
            AxisSteps.Remove(axisKey);
        else
            AxisSteps[axisKey] = value;
    }

    public void Remove(string axisKey)
    {
        AxisTargets.Remove(axisKey);
        AxisSteps.Remove(axisKey);
        AxisSpeeds.Remove(axisKey);
    }

    /// <summary>
    /// 按步序把参与的轴分组（升序）：每组 = 一步，组内按轴号排序。
    /// 返回值形如 [[输入X, 输入Y], [输入Z]]。
    /// </summary>
    public List<List<string>> BuildSteps(IReadOnlyList<AxisConfig>? axes = null)
    {
        var result = new List<List<string>>();
        if (AxisTargets.Count == 0)
            return result;

        foreach (var group in AxisTargets.Keys
                     .GroupBy(StepOf)
                     .OrderBy(g => g.Key))
        {
            var keys = group
                .OrderBy(key => axes?.FirstOrDefault(a =>
                    string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase))?.Channel ?? int.MaxValue)
                .ThenBy(key => key, StringComparer.OrdinalIgnoreCase)
                .ToList();
            result.Add(keys);
        }

        return result;
    }

    /// 深拷贝。
    public CouplingPosition Clone()
    {
        var clone = new CouplingPosition
        {
            Name = Name,
            Enabled = Enabled,
            Note = Note,
            UseAxisDefaultSpeed = UseAxisDefaultSpeed,
            SpeedMode = SpeedMode,
            SpeedPps = SpeedPps,
            StartSpeedPps = StartSpeedPps,
            AccelPps2 = AccelPps2,
            DecelPps2 = DecelPps2,
            SCurveSeconds = SCurveSeconds
        };
        foreach (var pair in AxisTargets)
            clone.AxisTargets[pair.Key] = pair.Value;
        foreach (var pair in AxisSteps)
            clone.AxisSteps[pair.Key] = pair.Value;
        foreach (var pair in AxisSpeeds)
            clone.AxisSpeeds[pair.Key] = pair.Value.Clone();
        return clone;
    }

    /// <summary>新建一个空位置（默认名称“位置N”）。</summary>
    public static CouplingPosition CreateDefault(int index)
        => new() { Name = $"位置{Math.Max(1, index)}", Enabled = true };

    /// <summary>按轴顺序生成“轴名=值”的可读摘要（仅界面/日志用）。</summary>
    public string Describe(IReadOnlyList<AxisConfig>? axes = null)
    {
        if (AxisTargets.Count == 0)
            return "（未配置任何轴）";

        var parts = new List<string>(AxisTargets.Count);
        foreach (var pair in AxisTargets)
        {
            var axis = axes?.FirstOrDefault(a => string.Equals(a.Key, pair.Key, StringComparison.OrdinalIgnoreCase));
            var unit = axis?.UnitText ?? "";
            var step = StepOf(pair.Key);
            var prefix = step > 1 || HasSteps ? $"第{step}步 " : "";
            parts.Add($"{prefix}{axis?.DisplayName ?? pair.Key}={pair.Value:0.###}{unit}");
        }

        return string.Join("，", parts);
    }

    /// <summary>
    /// 分步摘要，例如 “第1步：输入X、输入Y；第2步：输入Z”（未分步时返回空串）。
    /// </summary>
    public string DescribeSteps(IReadOnlyList<AxisConfig>? axes = null)
    {
        if (!HasSteps)
            return "";

        var steps = BuildSteps(axes);
        var lines = new List<string>(steps.Count);
        for (var i = 0; i < steps.Count; i++)
        {
            var names = steps[i].Select(key =>
            {
                var axis = axes?.FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase));
                return axis?.DisplayName ?? key;
            });
            lines.Add($"第{i + 1}步：{string.Join("、", names)}");
        }

        return string.Join("；", lines);
    }
}

/// <summary>
/// 某根轴在这个位置单独用的速度参数（不配就用位置统一参数 / Motor.ini 默认）。
/// </summary>
public sealed class AxisSpeedOverride
{
    /// 工作模式。
    public MotionSpeedMode Mode { get; set; } = MotionSpeedMode.ConstSpeed;

    /// <summary>最高速度（pps），常速模式也用它。</summary>
    public double SpeedPps { get; set; } = 20000;

    /// <summary>起始速度（pps，梯形/S 曲线的 Vl）。</summary>
    public double StartSpeedPps { get; set; }

    /// <summary>加速度（pps/s）。</summary>
    public double AccelPps2 { get; set; } = 100000;

    /// <summary>减速度（pps/s）。</summary>
    public double DecelPps2 { get; set; } = 100000;

    /// <summary>S 曲线的加/减速段时长（秒）。</summary>
    public double SCurveSeconds { get; set; } = 0.05;

    public MotionProfile ToProfile()
        => new(Mode, SpeedPps, StartSpeedPps, AccelPps2, DecelPps2, SCurveSeconds);

    /// 生成可读的描述文本。
    public string Describe()
        => Mode == MotionSpeedMode.ConstSpeed
            ? $"常速 {SpeedPps:0} pps"
            : $"{MotionProfile.ModeText(Mode)} 最高{SpeedPps:0} 起始{StartSpeedPps:0} " +
              $"加{AccelPps2:0} 减{DecelPps2:0}" +
              (Mode == MotionSpeedMode.SCurve ? $" S段{SCurveSeconds:0.###}s" : "");

    /// 深拷贝。
    public AxisSpeedOverride Clone() => (AxisSpeedOverride)MemberwiseClone();
}