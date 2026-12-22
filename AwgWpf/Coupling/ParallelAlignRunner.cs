using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using AwgWpf.Motion;
using AwgWpf.Motor;
using AwgWpf.Sensor;

namespace AwgWpf.Coupling;

/// <summary>调平行（压力法）的参数。</summary>
public sealed record ParallelAlignOptions(
    string SensorName,
    string ZAxisName,
    string ThetaAxisName,
    double TargetForce,
    ParallelAlignMeasureMode MeasureMode,
    double ForceLow,
    double HalfAngleDegrees,
    int Points,
    double ApproachSpeed,
    double PressSpeed,
    double BackoffSpeed,
    double Clearance,
    int DwellMs,
    double MaxAngleDegrees,
    double ForceLimit,
    double TimeoutSeconds,
    double ThetaSpeed = 20000,
    double PressStepMin = 0.5,
    double PressStepMax = 20,
    double BacklashDegrees = 0.1,
    double PeakDepthUm = 50,
    bool DoublePass = true,
    bool ScanFromCenter = true,
    double StepDegrees = 0,
    bool DepthDoublePass = false,
    double RotationEnvelopeUm = 0,
    double PivotOffsetXUm = 0,
    double ContactHalfLengthUm = 0)
{
    /// <summary>原工程法（定深找压力峰）？</summary>
    public bool IsPressurePeak => MeasureMode == ParallelAlignMeasureMode.PressurePeak;
    /// <summary>压力曲线法（阈值定高、双向扫曲线）？</summary>
    public bool IsPressureCurve => MeasureMode == ParallelAlignMeasureMode.PressureCurve;

    /// <summary>“锁 Z 只转 θ”这一族（压力峰 + 压力曲线）。</summary>
    public bool IsLockedDepth => IsPressurePeak || IsPressureCurve;


    /// <summary>判据的显示名（不含单位）。</summary>
    public string ValueName => IsLockedDepth
        ? "压力增量"
        : MeasureMode == ParallelAlignMeasureMode.Stiffness
            ? "刚度"
            : MeasureMode == ParallelAlignMeasureMode.ThetaYDepthPeak
                ? "最深Z"
                : "压入深度";
    /// <summary>由一个「调平方案」+ 本轮要调的 θ 轴，生成单轴调平参数。</summary>
    /// <summary>
    /// 检查 θ 轴分辨率够不够：扫描步长至少要有 1 个脉冲，否则发不下去（会在日志里看到“步距过小”）。
    /// 同时给出“反向预退角度”：取 0.1° 或 3 个脉冲中的大者，保证预退动作真的会发生。
    /// </summary>
    public static bool CheckAngularResolution(AxisConfig thetaAxis, double halfAngleDegrees, int points,
        out string info, out double backlashDegrees, double stepDegreesOverride = 0)
    {
        if (!thetaAxis.IsCalibrated)
        {
            info = $"轴「{thetaAxis.DisplayName}」型号未标定";
            backlashDegrees = 0;
            return false;
        }

        var pulsesPerDegree = thetaAxis.ModelFactor;
        var degreesPerPulse = 1.0 / pulsesPerDegree;
        var steps = points > 1 ? points - 1 : 1;
        var stepDegrees = stepDegreesOverride > 1e-6
            ? stepDegreesOverride
            : halfAngleDegrees * 2.0 / steps;
        var stepPulses = stepDegrees * pulsesPerDegree;

        backlashDegrees = Math.Max(0.1, 3.0 / pulsesPerDegree);

        var pointCount = stepDegrees > 1e-6
            ? (int)Math.Floor(halfAngleDegrees / stepDegrees + 1e-9) * 2 + 1
            : points;

        info = $"θ 轴「{thetaAxis.DisplayName}」分辨率 {degreesPerPulse:0.#####}°/脉冲，" +
               $"扫描步长 {stepDegrees:0.####}° ≈ {stepPulses:0.##} 脉冲" +
               (stepDegreesOverride > 1e-6 ? $"（固定步长，共 {pointCount} 点）" : "") + "，" +
               $"反向预退 {backlashDegrees:0.###}°（≈{(backlashDegrees * pulsesPerDegree):0.#} 脉冲）";

        return stepPulses >= 1.0;
    }

    public static ParallelAlignOptions FromProfile(ParallelAlignProfile profile, string thetaAxis,
        double? halfAngleOverride = null, double? backlashDegrees = null)
        => new(
            profile.SensorName,
            profile.ZAxisName,
            thetaAxis,
            profile.EffectiveLockForce,
            profile.MeasureMode,
            profile.ForceLow,
            halfAngleOverride is { } h && h > 0 ? h : profile.HalfAngleDegrees,
            profile.Points,
            Math.Max(profile.ApproachSpeed, 100),
            Math.Max(profile.PressSpeed, 50),
            Math.Max(profile.BackoffSpeed, 100),
            Math.Max(profile.Clearance, 1),
            Math.Clamp(profile.DwellMs, 20, 3000),
            Math.Max(profile.MaxAngleDegrees, 0.05),
            profile.ForceLimit > 0 ? profile.ForceLimit : double.PositiveInfinity,
            Math.Max(profile.TimeoutSeconds, 30),
            Math.Max(profile.ThetaSpeedPps, 100),
            0.5,
            Math.Max(profile.Clearance / 5, 5),
            backlashDegrees is { } b && b > 0 ? b : 0.1,
            Math.Max(0, profile.PeakDepthUm),
            profile.DoublePass,
            profile.ScanFromCenter,
            Math.Max(profile.StepDegrees, 0),
            profile.DepthDoublePass,
            profile.IsThetaYDepthPeak ? profile.ThetaYSafeRotationEnvelopeUm : 0,
            profile.IsThetaYDepthPeak ? profile.ThetaYPivotOffsetXUm : 0,
            profile.IsThetaYDepthPeak ? profile.ThetaYContactHalfLengthUm : 0);
}

/// <summary>单个 θ 轴的调平结果。</summary>
public sealed record ParallelAlignAxisOutcome(
    string AxisName,
    bool Success,
    double AngleBefore,
    double AngleAfter,
    double ZBefore,
    double ZAfter,
    string Message)
{
    /// <summary>离起点的压入深度变化量（绝对值）：峰型轴变深、谷型轴变浅都算“改善”。</summary>
    public double Improvement => double.IsNaN(ZBefore) || double.IsNaN(ZAfter) ? 0 : Math.Abs(ZBefore - ZAfter);
}

/// <summary>整个调平方案（多轴、多轮交替）的结果。</summary>
public sealed record ParallelAlignPlanResult(
    bool Success,
    string Message,
    IReadOnlyList<ParallelAlignAxisOutcome> Axes,
    int Rounds,
    long ElapsedMs);

/// <summary>调平结果。</summary>
public sealed record ParallelAlignResult(
    bool Success,
    string Message,
    double AngleBefore,
    double AngleAfter,
    double ZBefore,
    double ZAfter,
    int Presses,
    long ElapsedMs);

/// <summary>
/// 用「一个压力传感器」调平行。
/// <para>
/// 原理（这是关键）：力的大小**不能**直接说明平行度——同样的力，倾斜时压某一侧也能到。
/// 但「在恒定力下，Z 轴需要压进多少」只跟接触刚度有关，而接触刚度在两面**平行时最大**
/// （接触面积/受力点最多）→ 也就是 **达到同一股力所需的 Z 压入量最小**。
/// 编码器分辨率远高于压力分辨率（0.065 μm vs 1 kPa≈1 μm），所以拿 Z 当观测量比拿力当观测量准得多。
/// </para>
/// <para>
/// 做法：θ 轴扫一段角度，每个角度都“退开 → 单向逼近 → 压到目标力”，记 (角度, Z)，
/// 拟合抛物线取顶点，再在顶点附近细扫一次。两个方向（θY、θZ）交替做 2~3 轮即可收敛。
/// </para>
/// </summary>
public static partial class ParallelAlignRunner
{
    private const int MaxPressSteps = 400;

    /// <summary>
    /// 按「调平方案」执行：多个 θ 轴交替、跑若干轮（正交性不完美，需要迭代）。
    /// </summary>
    /// <param name="profile">调平方案。</param>
    /// <param name="progress">进度回调。</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="measureForAxis">
    /// 离线自测用：给定 θ 轴名，返回“在某个角度压到目标力并返回 Z”的委托；null = 用真实运动卡。
    /// </param>
    public static async Task<ParallelAlignPlanResult> RunPlanAsync(
        ParallelAlignProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        Func<string, Func<double, CancellationToken, Task<(bool Ok, double Z, string Error)>>?>? measureForAxis = null)
    {
        var watch = Stopwatch.StartNew();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "（未命名调平方案）" : profile.Name;
        if (!MachineOperationCoordinator.TryAcquire("压力调平", MachineOperationKind.Automation,
                out var operation, out var busyReason))
            return PlanFail(busyReason, watch);
        using var operationScope = operation!;
        var usingHardware = measureForAxis is null;

        if (!profile.Enabled)
            return PlanFail($"调平方案「{name}」已停用", watch);

        // 压力曲线的「快速扫掠」：压到阈值 → 锁 Z → 一路扫过去（几秒一条曲线）
        if (profile.IsPressureCurve && profile.FastSweep)
            return await RunFastCurvePlanAsync(profile, progress, ct).ConfigureAwait(false);

        // 几何类做法（四点 / 间隙三点）走另一条执行路径：不扫 θ，直接用高差算角度
        if (profile.IsFourPoint)
            return await RunFourPointPlanAsync(profile, progress, ct).ConfigureAwait(false);
        if (profile.IsGapThreePoint)
            return await RunGapThreePointPlanAsync(profile, progress, ct).ConfigureAwait(false);
        if (profile.IsThetaYDepthPeak)
            return await RunThetaYDepthPeakPlanAsync(profile, progress, ct, measureForAxis).ConfigureAwait(false);

        var axes = profile.Axes;
        if (axes.Count == 0)
            return PlanFail($"调平方案「{name}」没有配置 θ 轴", watch);
        var lockForce = profile.EffectiveLockForce;
        if (lockForce <= 0)
            return PlanFail(profile.IsPressureCurve
                ? $"调平方案「{name}」的「阈值压力」必须大于 0"
                : $"调平方案「{name}」目标力必须大于 0", watch);
        // “Z 锁住只转角度”这一类，压力升高时没有别的兜底，所以力上限是必填项
        if (profile.IsLockedDepth && profile.ForceLimit <= 0)
            return PlanFail($"调平方案「{name}」用「{profile.MeasureModeText}」时必须设「力上限」：" +
                            "Z 锁住后转 θ 时压力会成倍升高，这是唯一的保护", watch);
        if (profile.ForceLimit > 0 && profile.ForceLimit <= lockForce)
            return PlanFail($"调平方案「{name}」力上限必须大于锁 Z 的力（{lockForce:0.###}），否则一压就停", watch);
        if (profile.IsLockedDepth && profile.ForceLimit > 0 && lockForce > profile.ForceLimit * 0.5)
            ParallelAlignLog.Write($"   注意：锁 Z 的力 {lockForce:0.###} 已超过力上限的一半 —— " +
                                   "定深扫描时压力会随角度成倍变化，很可能中途撞「力上限」；建议设成力上限的 1/5~1/3");
        if (profile.IsLockedDepth && profile.PeakDepthUm > 2000)
            return PlanFail($"调平方案「{name}」的「追加压入」{profile.PeakDepthUm:0.#}μm 太大（建议 0~100）", watch);
        if (measureForAxis is null)
        {
            if (FindAxis(profile.ZAxisName) is null)
                return PlanFail($"调平方案「{name}」的压轴「{profile.ZAxisName}」不在 Motor.ini 中", watch);
            if (SensorHub.Find(profile.SensorName) is null)
                return PlanFail($"调平方案「{name}」的压力传感器「{profile.SensorName}」不存在", watch);
            foreach (var axisName in axes)
            {
                if (FindAxis(axisName) is null)
                    return PlanFail($"调平方案「{name}」的 θ 轴「{axisName}」不在 Motor.ini 中", watch);
            }
        }

        var rounds = Math.Clamp(profile.Rounds, 1, 5);
        var outcomes = new Dictionary<string, ParallelAlignAxisOutcome>(StringComparer.OrdinalIgnoreCase);
        var deadline = TimeSpan.FromSeconds(Math.Max(profile.TimeoutSeconds, 30));

        ParallelAlignLog.Write($"=== 调平方案「{name}」开始：{axes.Count} 个 θ 轴 × {rounds} 轮，" +
                               $"判据 {profile.MeasureModeText}、" +
                               (profile.IsLockedDepth
                                   ? $"{(profile.IsPressureCurve ? "阈值压力" : "目标力")} {lockForce:0.###}（锁 Z 用）、追加 {profile.PeakDepthUm:0.###}μm、" +
                                      $"{(profile.DoublePass ? "双向扫描" : "单向扫描")}、"
                                    : profile.IsStiffness ? $"低力 {profile.ForceLow:0.###}、目标力 {profile.TargetForce:0.###}、" : $"目标力 {profile.TargetForce:0.###}、") +
                               $"力上限 {profile.ForceLimit:0.###}、" +
                               $"扫描 ±{profile.HalfAngleDegrees:0.##}°" +
                               (profile.HasStepDegrees
                                   ? $"、步长 {profile.StepDegrees:0.####}°（{2 * (int)Math.Floor(profile.HalfAngleDegrees / profile.StepDegrees) + 1} 点）"
                                   : $"/{profile.Points} 点") + " ===");

        try
        {
            for (var round = 1; round <= rounds; round++)
            {
                var roundImprovement = 0.0;
                foreach (var axisName in axes)
                {
                    ct.ThrowIfCancellationRequested();
                    if (MotionHub.IsEmergencyStop)
                        return PlanFail("软件急停已生效，请先「急停复位」", watch, outcomes);

                    if (watch.Elapsed > deadline)
                        return PlanFail($"调平超过 {profile.TimeoutSeconds:0.#} 秒仍未完成", watch, outcomes);

                    var options = ParallelAlignOptions.FromProfile(profile, axisName);
                    var measure = measureForAxis?.Invoke(axisName);

                    // 分辨率预检：θ 轴一个脉冲比扫描步长还大时，扫描/预退都发不下去（现场常见）
                    var thetaAxisCfg = measureForAxis is null ? FindAxis(axisName) : null;
                    if (thetaAxisCfg is not null)
                    {
                        var ok = ParallelAlignOptions.CheckAngularResolution(thetaAxisCfg, profile.HalfAngleDegrees, profile.Points,
                            out var resInfo, out var backlash, profile.StepDegrees);
                        ParallelAlignLog.Write($"   {resInfo}");

                        if (!ok)
                            return PlanFail(
                                $"θ 轴「{axisName}」分辨率太粗：{resInfo}。扫描步长不足 1 个脉冲，拟合没有意义 —— " +
                                "请加大「扫描半角」或「采样点数」，或到「马达设置 → 轴映射/精度」确认该轴型号/减速比" +
                                "（把 1 个脉冲对应的角度降到扫描步长的 1/3 以下）",
                                watch, outcomes);

                        var stepPulses = profile.HalfAngleDegrees * 2 / Math.Max(1, profile.Points - 1)
                                         * Math.Max(thetaAxisCfg.ModelFactor, 1);
                        if (stepPulses < 3)
                            ParallelAlignLog.Write($"   注意：扫描步长只有约 {stepPulses:0.#} 个脉冲，「拟合顶点」的" +
                                                   "角度会落在脉冲格点上，精度受限；建议再把采样点数/半角调大一点");

                        // θ 速度必须按分辨率给：几万脉冲/度时，200pps 走一步要几十秒（表现就是“轴仍在运动中”）
                        var thetaSpeed = Math.Max(profile.ThetaSpeedPps, 100);
                        var stepSeconds = stepPulses / thetaSpeed;
                        ParallelAlignLog.Write($"   θ 速度 {thetaSpeed:0} pps → 每个扫描步约 {stepSeconds:0.##} 秒" +
                                               $"（整轮 {profile.Points} 点约 {stepSeconds * profile.Points:0.#} 秒）");
                        if (stepSeconds > 10)
                            return PlanFail(
                                $"θ 轴「{axisName}」每步需要约 {stepSeconds:0.#} 秒（{stepPulses:0} 脉冲 / {thetaSpeed:0} pps），" +
                                "调平会慢到不可用、还会被“轴仍在运动中”挡住 —— 请把方案的「θ速度」提到 " +
                                $"{stepPulses / 2:0}~{stepPulses:0} pps（约每步 0.5~1 秒），或减小「扫描半角」",
                                watch, outcomes);
                        if (stepSeconds > 2)
                            ParallelAlignLog.Write($"   注意：每步 {stepSeconds:0.#} 秒偏慢，建议把「θ速度」提到 " +
                                                   $"{stepPulses / 1.0:0} pps 左右（每步≈1 秒）");

                        options = options with { BacklashDegrees = backlash };
                    }

                    ParallelAlignLog.Write($"--- 第 {round}/{rounds} 轮：θ 轴「{axisName}」 ---");
                    progress?.Report($"调平 第{round}/{rounds} 轮：{axisName}");

                    var result = await AlignAsync(options, progress, ct, measure).ConfigureAwait(false);

                    var outcome = new ParallelAlignAxisOutcome(axisName, result.Success,
                        result.AngleBefore, result.AngleAfter, result.ZBefore, result.ZAfter, result.Message);
                    outcomes[axisName] = outcome;

                    if (!result.Success)
                        return PlanFail($"第 {round} 轮「{axisName}」失败：{result.Message}", watch, outcomes);

                    roundImprovement += Math.Max(0, outcome.Improvement);
                    var valueName = options.ValueName;
                    ParallelAlignLog.Write($"--- 第 {round} 轮「{axisName}」完成：{valueName} " +
                                           $"{result.ZBefore:0.###} → {result.ZAfter:0.###}，" +
                                           $"改善 {outcome.Improvement:0.###} ---");
                }

                ParallelAlignLog.Write($"=== 第 {round}/{rounds} 轮合计改善 {roundImprovement:0.###} ===");
                var converged = profile.IsLockedDepth ? 0.4 : 0.5;
                if (roundImprovement < converged && round > 1)
                {
                    ParallelAlignLog.Write($"=== 第 {round} 轮改善已 <{converged:0.#}，提前结束（已收敛） ===");
                    rounds = round;
                    break;
                }
            }

            var elapsed = watch.ElapsedMilliseconds;
            var summaryValueName = profile.IsLockedDepth ? "压力增量" : profile.IsStiffness ? "刚度" : "压入深度";
            var summary = string.Join("；", outcomes.Values.Select(o =>
                $"{o.AxisName} {o.AngleBefore:0.###}°→{o.AngleAfter:0.###}°（{summaryValueName} {o.ZBefore:0.###}→{o.ZAfter:0.###}）"));
            var text = $"调平「{name}」完成：{rounds} 轮，{summary}，{elapsed} ms";
            ParallelAlignLog.Write($"=== {text} ===");
            return new ParallelAlignPlanResult(true, text, outcomes.Values.ToList(), rounds, elapsed);
        }
        catch (OperationCanceledException)
        {
            ParallelAlignLog.Write($"=== 调平方案「{name}」已取消（{watch.ElapsedMilliseconds} ms） ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(false);
            return new ParallelAlignPlanResult(false, $"调平「{name}」已取消", outcomes.Values.ToList(), rounds,
                watch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            ParallelAlignLog.Write($"=== 调平方案「{name}」异常：{ex.GetType().Name} - {ex.Message} ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(false);
            return new ParallelAlignPlanResult(false, $"调平「{name}」异常：{ex.GetType().Name} - {ex.Message}",
                outcomes.Values.ToList(), rounds, watch.ElapsedMilliseconds);
        }
    }

    private static ParallelAlignPlanResult PlanFail(string message, Stopwatch watch,
        Dictionary<string, ParallelAlignAxisOutcome>? outcomes = null)
    {
        ParallelAlignLog.Write($"!!! {message}");
        return new ParallelAlignPlanResult(false, message, outcomes?.Values.ToList() ?? new List<ParallelAlignAxisOutcome>(),
            0, watch.ElapsedMilliseconds);
    }

    /// <summary>
    /// 执行一次一维调平行（绕一个 θ 轴）。
    /// </summary>
    /// <param name="options">参数（角度范围、目标力等）。</param>
    /// <param name="progress">进度回调。</param>
    /// <param name="ct">取消令牌。</param>
    /// <param name="measureAt">
    /// 在指定角度“压到目标力并返回压入深度”的动作；null = 用真实运动卡。
    /// 角度单位为「度」（θ 轴单位），返回值为 Z 轴坐标（μm）。
    /// </param>
    public static async Task<ParallelAlignResult> AlignAsync(
        ParallelAlignOptions options,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        Func<double, CancellationToken, Task<(bool Ok, double Z, string Error)>>? measureAt = null)
    {
        var watch = Stopwatch.StartNew();
        var presses = 0;

        var thetaAxis = measureAt is null ? FindAxis(options.ThetaAxisName) : null;
        var zAxis = measureAt is null ? FindAxis(options.ZAxisName) : null;
        var sensor = measureAt is null ? SensorHub.Find(options.SensorName) : null;

        if (measureAt is null)
        {
            if (thetaAxis is null)
                return Fail($"θ 轴「{options.ThetaAxisName}」不在 Motor.ini 中", watch);
            if (zAxis is null)
                return Fail($"Z 轴「{options.ZAxisName}」不在 Motor.ini 中（方案里的执行轴）", watch);
            if (sensor is null)
                return Fail($"压力传感器「{options.SensorName}」不存在（方案里的压力传感器）", watch);
            if (options.TargetForce <= 0)
                return Fail("目标力必须大于 0（压力峰判据用它当“锁 Z 时的力”）", watch);
            if (options.IsPressurePeak && double.IsInfinity(options.ForceLimit))
                return Fail("用「压力峰（原工程法）」时必须设「力上限」：" +
                            "Z 锁住后转 θ 时压力会成倍升高，这是唯一的保护", watch);
        }

        var zUnit = zAxis?.UnitText ?? "μm";
        var isStiffness = options.MeasureMode == ParallelAlignMeasureMode.Stiffness;
        var isPressure = options.IsLockedDepth;
        var valueName = isPressure ? "压力增量" : isStiffness ? "刚度" : "压入深度";
        var valueUnit = isPressure ? "kPa" : isStiffness ? $"kPa/{zUnit}" : zUnit;
        // 判据不同、量纲不同：深度是 μm（噪声粒度 2μm）；刚度是 kPa/μm；压力是 kPa（噪声 0.3~0.7）
        var minRange = isStiffness ? 0.0 : isPressure ? 1.0 : 4.0;
        var minGain = isStiffness ? 0.0 : isPressure ? 1.5 : 6.0;
        // 定深下“压力最大”和“压力最小”都可能对应最平（取决于传感器/工件的几何：
        // 现场 θX 在定深下是“谷”——和深度判据的“峰”正好互补），所以峰谷都认。
        var peakLabel = isPressure ? "峰（中间压力最大）" : isStiffness ? "峰（中间刚度最大＝最平）" : "峰（中间压得最深）";
        var valleyLabel = isPressure ? "谷（中间压力最小）" : isStiffness ? "谷（中间刚度最小）" : "谷（中间压得最浅）";
        var halfAngle = Math.Clamp(options.HalfAngleDegrees, 0.05, Math.Max(0.05, options.MaxAngleDegrees));
        var points = Math.Clamp(options.Points, 3, 9);

        measureAt ??= isPressure
            ? BuildPressurePeakMeasure(options, thetaAxis!, zAxis!, sensor!, () => presses++)
            : BuildHardwareMeasure(options, thetaAxis!, zAxis!, sensor!, () => presses++);

        try
        {
            // 1) 记一个起点角度（以及它对应的压入深度，作为“优化前”的基准）
            var startAngle = await ReadThetaAsync(thetaAxis, ct).ConfigureAwait(false);

            // 扫描范围不能超出 θ 轴的软限位（不然会撞限位/被拒绝）
            if (thetaAxis is not null && thetaAxis.Limit.Enabled)
            {
                var roomMin = startAngle - thetaAxis.Limit.Min;
                var roomMax = thetaAxis.Limit.Max - startAngle;
                var room = Math.Min(roomMin, roomMax);
                if (room <= 0)
                    return Fail($"当前 θ 角 {startAngle:0.####}° 已经贴在旋转轴软限位" +
                                $"（{thetaAxis.Limit.Min:0.###}~{thetaAxis.Limit.Max:0.###}），无法扫描", watch, presses);

                if (room < halfAngle)
                {
                    var adjusted = Math.Max(0.02, room * 0.9);
                    ParallelAlignLog.Write($"θ 轴软限位 {thetaAxis.Limit.Min:0.###}~{thetaAxis.Limit.Max:0.###}°：" +
                                           $"当前 {startAngle:0.####}°，可扫范围只有 ±{room:0.###}°，" +
                                           $"扫描半角由 {halfAngle:0.##}° 收到 {adjusted:0.##}°");
                    halfAngle = adjusted;
                }
            }

            var depthMode = options.MeasureMode == ParallelAlignMeasureMode.Depth;
            var useDoublePass = (isPressure && options.DoublePass)
                                || (depthMode && options.DepthDoublePass);

            // 深度/刚度法每个角度都是独立压合，粗扫中心点本来就会压一次；
            // 再单独调用一次同角度基准会白白多压一次（每次调平至少省一次完整压合）。
            // 压力锁 Z 模式仍保留基准，因为它负责锁 Z。
            (bool Ok, double Z, string Error) baseline;
            if (isPressure)
                baseline = await measureAt(startAngle, ct).ConfigureAwait(false);
            else
                baseline = (true, double.NaN, "");
            if (!baseline.Ok)
                return Fail($"调平基准测量失败：{baseline.Error}", watch, presses);

            ParallelAlignLog.Write($"=== 调平行开始：θ 轴「{options.ThetaAxisName}」，起点 {startAngle:0.####}°，" +
                                   $"判据={valueName}，" +
                                   (isPressure
                                       ? $"锁定值 {baseline.Z:0.###}{valueUnit}，"
                                       : "起点值随粗扫中心点一次取得（已省去重复基准压合），") +
                                   $"扫描 ±{halfAngle:0.###}°/{(points - 1) / 2.0:0.##}° ===");

            // 2) 粗扫
            var coarse = await ScanAsync(measureAt, startAngle, halfAngle, points, valueUnit, progress, ct,
                    doublePass: useDoublePass, valueLabel: valueName,
                    fromCenter: isPressure && options.ScanFromCenter,
                    stepDegrees: options.StepDegrees)
                .ConfigureAwait(false);
            if (!coarse.Ok || coarse.Samples.Count < 3)
                return Fail($"粗扫失败：{coarse.Error}", watch, presses);
            // 所以“优化前”的值取扫描里落在起点的那个采样点 —— 它和后面复核点的时间尺度一致。
            var beforeValue = baseline.Z;
            if (coarse.Samples.Count > 0)
            {
                var near = coarse.Samples.OrderBy(s => Math.Abs(s.Angle - startAngle)).First();
                if (Math.Abs(near.Angle - startAngle) < 1e-6)
                {
                    beforeValue = near.Z;
                    if (isPressure && Math.Abs(near.Z - baseline.Z) > 1e-9)
                        ParallelAlignLog.Write($"   起点值：扫描实测 {near.Z:0.###}{valueUnit}" +
                                               $"（锁定瞬间读到 {baseline.Z:0.###}，是暂态，后面按扫描值比较）");
                }
            }

            var coarseKind = TryFitExtremum(coarse.Samples, out var coarseVertex, out var coarseZ,
                out var coarseIsMin, out var coarseCurv, minRange, minGain);
            var best = (Angle: startAngle, Z: beforeValue);
            var moved = false;

            // 压力曲线、压力峰和深度（恒力找Z）都发布曲线；深度曲线纵轴是 Z 压入深度。
            var publishCurve = isPressure || depthMode;
            var curveValueName = isPressure ? "压力增量" : "压入深度";
            var curveValueUnit = isPressure ? "kPa" : zUnit;
            if (publishCurve)
            {
                PublishCurve(options, coarse.Samples,
                    coarseKind == ExtremumKind.None ? startAngle : coarseVertex,
                    coarseKind == ExtremumKind.None ? beforeValue : coarseZ,
                    coarseKind == ExtremumKind.None || coarseIsMin,
                    double.NaN,
                    coarseKind == ExtremumKind.Inside ? "粗扫" : coarseKind.ToString(),
                    curveValueName, curveValueUnit,
                    isPressure ? options.TargetForce : double.NaN);
            }

            if (coarseKind == ExtremumKind.Outside)
            {
                // 极值在范围外：只走“半个半角”，并且必须看到明显变好才动 —— 否则每轮都往边界挪，会一路漂到限位
                var directionSign = Math.Sign(coarseVertex - startAngle);
                var centerSample = coarse.Samples.OrderBy(s => Math.Abs(s.Angle - startAngle)).First();
                var edgeSample = coarse.Samples.OrderByDescending(s => directionSign * s.Angle).First();
                var gain = edgeSample.Z - centerSample.Z;      // 往极值方向走能“变深/变浅”多少

                if (Math.Abs(gain) < (minGain > 0 ? minGain : Math.Abs(coarse.Samples.Max(s => s.Z) - coarse.Samples.Min(s => s.Z)) * 0.05))
                {
                    ParallelAlignLog.Write(
                        $"粗扫：极值在范围外，但往该方向走只变化 {Signed(gain, "0.####")}{valueUnit}（约等于噪声），" +
                        "本次**不移动**（避免一路漂到限位）。建议换一根 θ 轴，或把「扫描半角」加大到 2~3° 重新判断");
                }
                else
                {
                    var step = Math.Min(Math.Abs(coarseVertex - startAngle), halfAngle * 0.5);
                    best = (startAngle + directionSign * step, coarseZ);
                    moved = true;
                    ParallelAlignLog.Write(
                        $"粗扫：曲线是{(coarseIsMin ? "谷" : "峰")}，极值在 ±{halfAngle:0.##}° 范围外" +
                        $"（往{(directionSign > 0 ? "正" : "负")}方向还能变化 {Math.Abs(gain):0.####}{valueUnit}），" +
                        $"本次只走 {step:0.###}°（半个半角）到 θ={best.Angle:0.####}°；" +
                        $"要一次到位就把「扫描半角」加大到 {Math.Min(options.MaxAngleDegrees, halfAngle * 2):0.##}°");
                }
            }
            else if (coarseKind == ExtremumKind.Inside)
            {
                best = (coarseVertex, coarseZ);
                moved = true;
                ParallelAlignLog.Write(FitText("粗扫", coarse.Samples, coarseVertex, coarseZ,
                    coarseIsMin, valueName, valueUnit, halfAngle, peakLabel, valleyLabel));

                // 3) 细扫（在粗扫极值附近，范围缩小到 1/3）
                var fineHalf = options.StepDegrees > 1e-6
                    ? Math.Max(options.StepDegrees * 2, 0.01)
                    : Math.Max(halfAngle / 3, 0.02);
                var fine = await ScanAsync(measureAt, best.Angle, fineHalf, 5, valueUnit, progress, ct,
                        doublePass: useDoublePass, valueLabel: valueName,
                        fromCenter: isPressure && options.ScanFromCenter,
                        stepDegrees: options.StepDegrees)
                    .ConfigureAwait(false);
                {
                    var fineKind = TryFitExtremum(fine.Samples, out var fineVertex, out var fineZ,
                        out var fineIsMin, out var fineCurv, minRange, minGain);
                    if (fineKind == ExtremumKind.Inside)
                    {
                        ParallelAlignLog.Write(FitText("细扫", fine.Samples, fineVertex, fineZ,
                            fineIsMin, valueName, valueUnit, fineHalf, peakLabel, valleyLabel));
                        if (SameKind(coarseIsMin, fineIsMin))
                            best = (fineVertex, fineZ);
                        else
                            ParallelAlignLog.Write("细扫的峰/谷方向和粗扫相反（噪声或工件移位），保留粗扫结果");
                    }
                    else
                    {
                        ParallelAlignLog.Write($"细扫没有落在范围内的极值（{fineKind}），保留粗扫结果");
                    }
                }
            }
            else
            {
                // 扫描范围内没有可靠极值：**不要**顺着趋势往边界走（那是原工程峰值法最容易跑飞的地方）
                var trend = coarse.Samples[^1].Z - coarse.Samples[0].Z;
                var zRange = coarse.Samples.Max(s => s.Z) - coarse.Samples.Min(s => s.Z);
                var trendText = Math.Abs(trend) < 1e-9
                    ? "基本平坦"
                    : trend < 0
                        ? (isPressure ? "单调变小" : "单调变浅")
                        : (isPressure ? "单调变大" : "单调变深");
                ParallelAlignLog.Write(
                    $"粗扫没找到可靠极值：{valueName}在 ±{halfAngle:0.##}° 内只变化 {zRange:0.####}{valueUnit}" +
                    $"（{trendText}）。" +
                    "可能①该方向已经接近最佳 ②这根轴不改变这个方向的平行度 ③扫描范围不够。" +
                    "本次**不移动**该轴（避免往边界漂），建议加大「扫描半角」或换一根 θ 轴再试" +
                    (isPressure ? "；定深下压力太小时曲线会太平，可以把「目标力」加大一点（仍然低于力上限的 1/3）" : ""));
            }

            // 4) 移到极值点并复核一次（没找到极值时不动，省一次压合）
            var angleAfter = startAngle;
            var finalZ = beforeValue;
            string verdict;

            if (moved && Math.Abs(best.Angle - startAngle) > Math.Max(1e-4, options.BacklashDegrees / 10))
            {
                await MoveThetaAsync(thetaAxis, best.Angle, options, ct).ConfigureAwait(false);
                var verify = await measureAt(best.Angle, ct).ConfigureAwait(false);
                if (!verify.Ok)
                    return Fail($"调平复核失败：{verify.Error}", watch, presses);

                angleAfter = best.Angle;
                finalZ = verify.Z;

                var delta = finalZ - beforeValue;
                // 压力的噪声带按“起点值的 5%”给（不同传感器单位不一样，不能写死绝对数）
                var noiseBand = isPressure ? Math.Max(Math.Abs(baseline.Z) * 0.05, 0.2) : 0.5;
                verdict = Math.Abs(delta) < noiseBand
                    ? (isPressure ? "已在最佳角度（压力变化在噪声内）" : "已在最佳角度（压入深度基本不变）")
                    : isPressure
                        ? delta > 0
                            ? $"压力升高 {delta:0.###}kPa（该轴在定深下是“峰”型：越接近最佳压力越大）"
                            : $"压力降低 {Math.Abs(delta):0.###}kPa（该轴在定深下是“谷”型：越接近最佳压力越小）"
                        : delta < 0
                            ? $"压入深度变浅 {Math.Abs(delta):0.###}{zUnit}"
                            : $"压入深度变深 {delta:0.###}{zUnit}（该轴是“峰”型：越接近最佳越深，属正常）";

                if (isPressure)
                {
                    var expected = best.Z;
                    ParallelAlignLog.Write($"   复核：峰/谷位复测 {finalZ:0.###}kPa，拟合值 {expected:0.###}kPa" +
                                           $"（差 {Signed(finalZ - expected)}，含工件蠕变/漂移）");
                }
            }
            else if (moved)
            {
                verdict = "拟合出的极值就在起点附近，无需转动（该方向已基本对准）";
                ParallelAlignLog.Write($"   拟合极值 θ={best.Angle:0.####}° 离起点只有 " +
                                       $"{Math.Abs(best.Angle - startAngle):0.####}°，不移动");
            }
            else
            {
                verdict = "扫描范围内没有可靠极值，保持原角度（该方向可能已接近最佳，或这根轴不影响这个方向）";
            }

            if (publishCurve)
                PublishCurve(options, coarse.Samples, best.Angle, best.Z, coarseIsMin, angleAfter,
                    moved ? "已转到极值位并复核" : "无需移动",
                    curveValueName, curveValueUnit,
                    isPressure ? options.TargetForce : double.NaN);

            ParallelAlignLog.Write($"=== 调平行完成：{startAngle:0.####}° → {angleAfter:0.####}°，" +
                                   $"{valueName} {beforeValue:0.###} → {finalZ:0.###}{valueUnit}（{verdict}），" +
                                   $"共压合 {presses} 次，{watch.ElapsedMilliseconds} ms ===");

            return new ParallelAlignResult(true,
                $"调平行「{options.ThetaAxisName}」：{startAngle:0.####}° → {angleAfter:0.####}°，" +
                $"{valueName} {beforeValue:0.###} → {finalZ:0.###}{valueUnit}（{verdict}）",
                startAngle, angleAfter, beforeValue, finalZ, presses, watch.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            ParallelAlignLog.Write($"=== 调平行已取消（{watch.ElapsedMilliseconds} ms）===");
            await SafeStopAsync(zAxis, thetaAxis).ConfigureAwait(false);
            return new ParallelAlignResult(false, "调平行已取消", 0, 0, 0, 0, presses, watch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            ParallelAlignLog.Write($"=== 调平行异常：{ex.GetType().Name} - {ex.Message} ===");
            await SafeStopAsync(zAxis, thetaAxis).ConfigureAwait(false);
            return new ParallelAlignResult(false, $"调平行异常：{ex.GetType().Name} - {ex.Message}",
                0, 0, 0, 0, presses, watch.ElapsedMilliseconds);
        }
    }

    // ---------------- 扫描与拟合 ----------------

    private sealed record ScanResult(bool Ok, List<(double Angle, double Z)> Samples, string Error);

    private static async Task<ScanResult> ScanAsync(
        Func<double, CancellationToken, Task<(bool Ok, double Z, string Error)>> measureAt,
        double centerAngle,
        double halfAngle,
        int points,
        string unit,
        IProgress<string>? progress,
        CancellationToken ct,
        bool doublePass = false,
        string valueLabel = "压入深度",
        bool fromCenter = false,
        double stepDegrees = 0)
    {
        // 步长：给了固定步长就按它铺角度（点数自动算），否则按「半角 ÷ 点数」均分。
        // 谷只有 0.1~0.2° 宽时，0.5° 一步跨过去就测不准了 —— 现场 11:57~12:08 的谷位乱跳就是这个原因。
        var half = Math.Max(1, (points - 1) / 2);
        var angles = new List<double>();
        if (stepDegrees > 1e-6)
        {
            var n = (int)Math.Floor(halfAngle / stepDegrees + 1e-9);
            n = Math.Clamp(n, 1, 30);          // 最多 ±30 步（61 点），再窄就改半角
            for (var k = -n; k <= n; k++)
                angles.Add(centerAngle + k * stepDegrees);
            half = n;
        }
        else
        {
            for (var i = -half; i <= half; i++)
                angles.Add(centerAngle + halfAngle * i / half);
        }

        var effectiveStep = angles.Count > 1 ? Math.Abs(angles[1] - angles[0]) : 0;
        ParallelAlignLog.Write($"   扫描铺点：θ {angles[0]:0.####}°~{angles[^1]:0.####}°，{angles.Count} 点，" +
                               $"步长 {effectiveStep:0.####}°" +
                               (stepDegrees > 1e-6 && angles.Count > 1 && Math.Abs(effectiveStep - stepDegrees) > 1e-6
                                   ? $"（半角 {halfAngle:0.####}° 不是步长整数倍，已按 {effectiveStep:0.####} 收紧）"
                                   : ""));

        // 测量顺序：默认从最负角开始；fromCenter=true 时从**当前角度**开始、正负交替往外走
        // （压力曲线法用：当前角度通常已经接近最优，曲线两端才是远端，看着最直观）
        var order = new List<int>(angles.Count);
        if (fromCenter && half >= 1)
        {
            order.Add(half);
            for (var k = 1; k <= half; k++)
            {
                if (half + k < angles.Count) order.Add(half + k);
                if (half - k >= 0) order.Add(half - k);
            }
        }
        else
        {
            for (var i = 0; i < angles.Count; i++) order.Add(i);
        }

        var forward = new double[angles.Count];
        var backward = doublePass ? new double[angles.Count] : null;
        for (var i = 0; i < angles.Count; i++)
            forward[i] = double.NaN;

        async Task<bool> MeasureOneAsync(int index, string passName, int seq)
        {
            ct.ThrowIfCancellationRequested();
            ThrowIfEmergency();

            var angle = angles[index];
            var measure = await measureAt(angle, ct).ConfigureAwait(false);
            if (!measure.Ok)
                return false;

            if (passName == "正向")
                forward[index] = measure.Z;
            else
                backward![index] = measure.Z;

            ParallelAlignLog.Write($"  点 {seq}/{order.Count}{(doublePass ? $"（{passName}）" : "")}：" +
                                   $"θ={angle:0.####}°，{valueLabel}={measure.Z:0.###}{unit}");
            progress?.Report($"调平扫描：θ={angle:0.####}°，{valueLabel} {measure.Z:0.###}{unit}");
            return true;
        }

        for (var n = 0; n < order.Count; n++)
        {
            if (!await MeasureOneAsync(order[n], "正向", n + 1).ConfigureAwait(false))
                return new ScanResult(false, new List<(double, double)>(), $"角度 {angles[order[n]]:0.####}° 测量失败");
        }
        if (doublePass)
        {
            // 反向再扫一遍：压力曲线可抵消 Z 锁住期间的蠕变漂移；
            // 深度曲线则可抵消按角度顺序压合引入的温漂/蠕变趋势。
            for (var n = order.Count - 1; n >= 0; n--)
            {
                if (!await MeasureOneAsync(order[n], "反向", n + 1).ConfigureAwait(false))
                    return new ScanResult(false, new List<(double, double)>(), $"角度 {angles[order[n]]:0.####}° 反向测量失败");
            }

            ParallelAlignLog.Write($"   双向平均（{valueLabel}正反两程取均值，抵消顺序造成的蠕变/漂移）：");
            for (var i = 0; i < angles.Count; i++)
            {
                var diff = forward[i] - backward![i];
                ParallelAlignLog.Write($"     θ={angles[i]:0.####}°：正向 {forward[i]:0.###} / 反向 {backward[i]:0.###}" +
                                       $" / 平均 {(forward[i] + backward[i]) / 2:0.###}{unit}（差 {Signed(diff)}）");
            }
        }

        var samples = new List<(double Angle, double Z)>(angles.Count);
        for (var i = 0; i < angles.Count; i++)
        {
            var value = backward is null ? forward[i] : (forward[i] + backward[i]) / 2;
            samples.Add((angles[i], value));
        }

        // 斜率（相邻点）：峰/谷/单调一眼能看出来
        for (var i = 2; i < samples.Count; i++)
        {
            var dx = samples[i].Angle - samples[i - 1].Angle;
            if (Math.Abs(dx) < 1e-9)
                continue;
            var slope = (samples[i].Z - samples[i - 1].Z) / dx;
            ParallelAlignLog.Write($"     斜率 {slope:0.####}{unit}/°");
        }

        // 如果顶点落在扫描范围外（曲线单调），说明真实角度在区间外 —— 报告出来，别假装收敛
        return new ScanResult(true, samples, "");
    }

    /// <summary>
    /// 最小二乘拟合 z = a·θ² + b·θ + c，返回顶点 θ* = −b/(2a) 与顶点深度。
    /// a ≤ 0（不是开口向上）时退回“取最深/最浅点”，并标记不可信。
    /// </summary>
    /// <summary>
    /// 最小二乘拟合 z = a·θ² + b·θ + c，找**极值点**（峰或谷都算）。
    /// <para>
    /// 为什么峰也要认：压入深度在“最平”的位置一定是个极值，但到底是“最小”还是“最大”
    /// 取决于测力传感器装在倾斜轴的高侧还是低侧——现场两根轴可能一根是谷、一根是峰
    /// （θY 谷、θX 峰就是这么来的）。只认“最小”会导致峰型轴每轮都往扫描边界走、永远不收敛。
    /// </para>
    /// </summary>
    /// <summary>拟合结果：None=没有可靠极值；Inside=极值在扫描范围内；Outside=极值在范围外。</summary>
    private enum ExtremumKind
    {
        None = 0,
        Inside = 1,
        Outside = 2
    }

    /// <summary>
    /// 最小二乘拟合 z = a·θ² + b·θ + c，找**极值点**（峰或谷都算），并判断极值在不在扫描范围内。
    /// <para>
    /// 为什么峰也要认：压入深度在最平的位置一定是极值，但“最小”还是“最大”取决于测力传感器
    /// 装在倾斜轴的高侧还是低侧 —— 现场 θY 是谷、θX 是峰（实测）。只认“最小”会让峰型轴每轮
    /// 都往扫描边界走、永远不收敛。
    /// </para>
    /// </summary>
    private static ExtremumKind TryFitExtremum(List<(double Angle, double Z)> samples,
        out double vertexAngle, out double vertexZ, out bool isMinimum, out double curvature,
        double minRange = 4.0, double minGain = 0.0)
    {
        vertexAngle = 0;
        vertexZ = 0;
        isMinimum = true;
        curvature = 0;

        if (samples.Count < 3)
            return ExtremumKind.None;

        var x0 = samples[0].Angle;
        var z0 = samples[0].Z;

        double s1 = 0, s2 = 0, s3 = 0, s4 = 0, t0 = 0, t1 = 0, t2 = 0;
        foreach (var (angle, z) in samples)
        {
            var x = angle - x0;
            var y = z - z0;
            s1 += x;
            s2 += x * x;
            s3 += x * x * x;
            s4 += x * x * x * x;
            t0 += y;
            t1 += x * y;
            t2 += x * x * y;
        }

        var n = samples.Count;
        var m = new double[3, 3];
        m[0, 0] = s4; m[0, 1] = s3; m[0, 2] = s2;
        m[1, 0] = s3; m[1, 1] = s2; m[1, 2] = s1;
        m[2, 0] = s2; m[2, 1] = s1; m[2, 2] = n;
        var rhs = new[] { t2, t1, t0 };

        if (!Solve3(m, rhs, out var a, out var b, out var c) || Math.Abs(a) < 1e-12)
            return ExtremumKind.None;

        curvature = a;
        isMinimum = a > 0;

        var zRange = samples.Max(s => s.Z) - samples.Min(s => s.Z);
        var effectiveMinRange = minRange > 0 ? minRange : zRange * 0.05;
        if (zRange < effectiveMinRange)          // 变化太小 → 就是一条平线
            return ExtremumKind.None;

        var rawVertex = x0 - b / (2 * a);
        var vertexValue = z0 + (a * (rawVertex - x0) * (rawVertex - x0) + b * (rawVertex - x0) + c);

        var minAngle = samples.Min(s => s.Angle);
        var maxAngle = samples.Max(s => s.Angle);

        if (rawVertex < minAngle - 1e-9 || rawVertex > maxAngle + 1e-9)
        {
            // 极值在范围外：只允许移动到“离它最近的边界”，绝不跨出扫描范围
            vertexAngle = Math.Clamp(rawVertex, minAngle, maxAngle);
            vertexZ = z0 + (a * (vertexAngle - x0) * (vertexAngle - x0) + b * (vertexAngle - x0) + c);
            return ExtremumKind.Outside;
        }

        vertexAngle = rawVertex;
        vertexZ = vertexValue;
        return ExtremumKind.Inside;
    }
    /// <summary>带符号的数值（日志用：“+1.25”/“-0.031”/“0”）。</summary>
    private static string Signed(double value, string format = "0.###")
    {
        if (Math.Abs(value) < 5e-4)
            return "0";
        return (value > 0 ? "+" : "-") + Math.Abs(value).ToString(format, CultureInfo.InvariantCulture);
    }

    private static bool Solve3(double[,] m, double[] rhs, out double x, out double y, out double z)
    {
        x = y = z = 0;
        var det = Det3(m);
        if (Math.Abs(det) < 1e-12)
            return false;

        var mx = new double[3, 3];
        var my = new double[3, 3];
        var mz = new double[3, 3];
        for (var i = 0; i < 3; i++)
        {
            for (var j = 0; j < 3; j++)
            {
                mx[i, j] = j == 0 ? rhs[i] : m[i, j];
                my[i, j] = j == 1 ? rhs[i] : m[i, j];
                mz[i, j] = j == 2 ? rhs[i] : m[i, j];
            }
        }

        x = Det3(mx) / det;
        y = Det3(my) / det;
        z = Det3(mz) / det;
        return true;
    }

    private static double Det3(double[,] m)
        => m[0, 0] * (m[1, 1] * m[2, 2] - m[1, 2] * m[2, 1])
           - m[0, 1] * (m[1, 0] * m[2, 2] - m[1, 2] * m[2, 0])
           + m[0, 2] * (m[1, 0] * m[2, 1] - m[1, 1] * m[2, 0]);

    private static string FitText(string title, List<(double Angle, double Z)> samples,
        double vertexAngle, double vertexZ, bool isMinimum,
        string valueName, string valueUnit, double halfAngle,
        string peakLabel, string valleyLabel)
    {
        var lo = samples.Min(s => s.Z);
        var hi = samples.Max(s => s.Z);
        var kind = isMinimum ? valleyLabel : peakLabel;
        var text = $"{title}（{samples.Count} 点）：{valueName} {lo:0.####}~{hi:0.####}{valueUnit}" +
                   $"（变化 {(hi - lo):0.####}），拟合{(isMinimum ? "谷" : "峰")} θ={vertexAngle:0.####}°、" +
                   $"值 {vertexZ:0.####}{valueUnit}，类型={kind}";

        // 顶点贴近扫描边界 → 真实极值可能在范围外
        var minAngle = samples.Min(s => s.Angle);
        var maxAngle = samples.Max(s => s.Angle);
        var margin = (maxAngle - minAngle) * 0.15;
        if (vertexAngle < minAngle + margin || vertexAngle > maxAngle - margin)
            text += $"；注意：极值贴近扫描边界，真实最佳可能在 ±{halfAngle:0.##}° 之外，建议加大「扫描半角」";

        return text;
    }

    /// <summary>两次拟合的峰/谷类型是否一致（不一致说明是噪声或工件移位）。</summary>
    private static bool SameKind(bool a, bool b) => a == b;

    // ---------------- 原工程法：定深找压力峰 ----------------

    /// <summary>
    /// 造出“原工程法”的测量动作：**只压一次**，压到“刚接触 + 定深压入”后把 Z 锁住不再动，
    /// 之后每个角度只转 θ、读压力，返回“相对空载的压力增量（kPa）”。
    /// <para>
    /// 对齐原 WinForms 工程 <c>ShuRuDuanTiaoPingXing</c>：Z 快进 → 按传感器变化判接触 →
    /// 只转 θ 扫一段 → 记传感器数值最大的角度 → 转回该角度。全程只有一次压合。
    /// </para>
    /// <para>
    /// 相比老程序做的四点加固（不改原理、只改判定与保护）：
    /// ① 接触阈值按空载实测噪声自适应（3σ，最低 0.3），而不是固定“变化 &gt; 1 个 ADC 计数”；
    /// ② 接触后再压一个固定「定深压入」，让压力离开噪声区（设 0 则与老程序完全一致）；
    /// ③ 每个角度读中值，且可正/反向各扫一遍取平均，抵消 Z 锁住期间的压力漂移；
    /// ④ 力上限、最大行程、超时、急停保护。
    /// </para>
    /// </summary>
    private static Func<double, CancellationToken, Task<(bool Ok, double Z, string Error)>> BuildPressurePeakMeasure(
        ParallelAlignOptions options,
        AxisConfig thetaAxis,
        AxisConfig zAxis,
        SensorConfig sensor,
        Action onPress)
    {
        double? emptyLoad = null;         // 空载基线（跨角度共用）
        double? standbyZ = null;          // 抬起的预备位（只定一次，避免漂）
        double? lockedZ = null;           // 锁住的压入位
        var noise = -1.0;                 // 空载噪声 σ（只测一次）
        var reads = 0;                    // 锁住之后读了几次（用于“首点加长稳定”）

        async Task<double?> ReadMedianAsync(int samples, CancellationToken ct)
        {
            var values = new List<double>(samples);
            for (var i = 0; i < Math.Max(1, samples); i++)
            {
                var reading = await SensorService.ReadAsync(sensor, ct).ConfigureAwait(false);
                if (!reading.Ok)
                    return null;
                values.Add(reading.Value);
                if (i < samples - 1)
                    await Task.Delay(35, ct).ConfigureAwait(false);
            }

            values.Sort();
            return values[values.Count / 2];
        }

        async Task<double> MeasureNoiseAsync(CancellationToken ct)
        {
            var values = new List<double>(12);
            for (var i = 0; i < 12; i++)
            {
                var reading = await SensorService.ReadAsync(sensor, ct).ConfigureAwait(false);
                if (!reading.Ok)
                    break;
                values.Add(reading.Value);
                await Task.Delay(35, ct).ConfigureAwait(false);
            }

            if (values.Count < 4)
                return 0.3;

            var sorted = values.OrderBy(v => v).ToList();
            var median = sorted[sorted.Count / 2];
            var mad = sorted.Select(v => Math.Abs(v - median)).OrderBy(v => v).ToList()[sorted.Count / 2];
            return Math.Max(mad * 1.4826, 1e-6);
        }

        async Task<bool> MoveZAsync(double distance, double speed, CancellationToken ct, string what)
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var move = await MotionHub.Service.MoveRelativeAsync(zAxis.Key, distance, speed, ct,
                    blockOnLimit: true, invertDirection: false).ConfigureAwait(false);
                if (move.Success)
                    return true;

                if (move.Message.Contains("运动中", StringComparison.Ordinal))
                {
                    await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                    await Task.Delay(80, ct).ConfigureAwait(false);
                    continue;
                }

                throw new InvalidOperationException($"{what}失败：{move.Message}");
            }

            throw new InvalidOperationException($"{what}失败：轴一直处于运动状态，无法下发");
        }

        return async (angle, ct) =>
        {
            try
            {
                // 预备位必须高于“定深压入量”，否则下一轮会从“已经压在材料里”的位置起压
                var clearance = Math.Max(options.Clearance, Math.Max(100, options.PeakDepthUm * 2));

                async Task ReturnToStandbyAsync()
                {
                    if (standbyZ is null)
                    {
                        await MoveZAsync(-clearance, options.ApproachSpeed, ct, "Z 退开").ConfigureAwait(false);
                        var (ok, z) = await MotionHub.Service.ReadPositionAsync(zAxis.Key).ConfigureAwait(false);
                        if (ok)
                            standbyZ = z;
                    }
                    else
                    {
                        for (var attempt = 0; attempt < 5; attempt++)
                        {
                            var move = await MotionHub.Service.MoveToAsync(zAxis.Key, standbyZ.Value,
                                options.ApproachSpeed, ct, blockOnLimit: true).ConfigureAwait(false);
                            if (move.Success)
                                break;
                            if (!move.Message.Contains("运动中", StringComparison.Ordinal))
                                throw new InvalidOperationException($"Z 回到预备位失败：{move.Message}");
                            await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                            await Task.Delay(80, ct).ConfigureAwait(false);
                        }
                    }

                    await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                }

                async Task<(bool Ok, string Error)> LockDepthAsync()
                {
                    await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);

                    var (okPos, posNow) = await MotionHub.Service.ReadPositionAsync(zAxis.Key).ConfigureAwait(false);
                    if (okPos && standbyZ is null)
                        standbyZ = posNow - clearance;

                    await ReturnToStandbyAsync().ConfigureAwait(false);
                    await Task.Delay(Math.Clamp(options.DwellMs / 2, 20, 500), ct).ConfigureAwait(false);

                    var freeReading = await ReadMedianAsync(5, ct).ConfigureAwait(false);
                    if (freeReading is null)
                        return (false, "读压力失败（退开后）");

                    emptyLoad ??= freeReading.Value;
                    noise = await MeasureNoiseAsync(ct).ConfigureAwait(false);   // 只用于日志/诊断
                    var baseline = emptyLoad.Value;

                    // 退开后还在受力（残余力/没离开）→ 继续退
                    var residual = 0;
                    while (freeReading.Value - baseline >= Math.Max(options.ForceLimit * 0.3, 1.0) && residual < 15)
                    {
                        residual++;
                        await MoveZAsync(-clearance, options.ApproachSpeed, ct, "Z 卸力").ConfigureAwait(false);
                        await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                        await Task.Delay(60, ct).ConfigureAwait(false);
                        freeReading = await ReadMedianAsync(3, ct).ConfigureAwait(false);
                        if (freeReading is null)
                            return (false, "读压力失败（卸力时）");

                        var (okNow, zNow) = await MotionHub.Service.ReadPositionAsync(zAxis.Key).ConfigureAwait(false);
                        if (okNow)
                            standbyZ = zNow;
                    }

                    // 转到要做基准的角度（此时还没接触，随便走）
                    await WaitStoppedAsync(thetaAxis.Key, ct).ConfigureAwait(false);
                    var preTarget = angle - options.BacklashDegrees;
                    var pre = await MoveThetaWithRetryAsync(thetaAxis.Key, preTarget, options.ThetaSpeed, ct)
                        .ConfigureAwait(false);
                    if (!pre.Success && !IsSubPulseMove(pre.Message))
                        return (false, $"θ 预转到 {preTarget:0.####}° 失败：{pre.Message}");

                    var thetaMove = await MoveThetaWithRetryAsync(thetaAxis.Key, angle, options.ThetaSpeed, ct)
                        .ConfigureAwait(false);
                    if (!thetaMove.Success && !IsSubPulseMove(thetaMove.Message))
                        return (false, $"θ 转到 {angle:0.####}° 失败：{thetaMove.Message}");
                    await WaitStoppedAsync(thetaAxis.Key, ct).ConfigureAwait(false);
                    await Task.Delay(Math.Clamp(options.DwellMs, 20, 2000), ct).ConfigureAwait(false);

                    // 压到「目标力」再锁 Z —— 不再用“接触阈值”定深度。
                    // 现场日志（17:04 / 17:10）就是被这个坑掉的：传感器是 0.5kPa 量化、空载还在 27.5/28 之间跳，
                    // “变化 > max(3σ,0.3)” 会把一个量化台阶当成“接触”，于是锁在离工件 200μm 的高处，
                    // 之后每个角度都读到 0。改成压到一股明确的力（目标力）再锁，深度就永远是可靠的。
                    var step = Math.Clamp(options.PressStepMax, 2, 50);
                    var minStep = Math.Max(options.PressStepMin, 0.5);
                    var maxTravel = Math.Max(options.Clearance * 10, 2000);
                    var pressed = 0.0;
                    var steps = 0;
                    var stiffness = 0.0;      // kPa/μm，自适应步长/限幅用
                    var reached = 0.0;

                    for (var guard = 0; guard < 200; guard++)
                    {
                        ct.ThrowIfCancellationRequested();
                        ThrowIfEmergency();

                        var reading = await ReadMedianAsync(3, ct).ConfigureAwait(false);
                        if (reading is null)
                            return (false, "读压力失败（压向目标力时）");

                        reached = reading.Value - baseline;
                        if (reached >= options.ForceLimit)
                            return (false, $"压向目标力时就超压：增量 {reached:0.###} ≥ 上限 {options.ForceLimit:0.###}：" +
                                           "把「目标力」降到力上限的 1/5~1/3，或把「力上限」加大");

                        if (reached >= options.TargetForce)
                            break;

                        var remaining = options.TargetForce - reached;
                        var size = stiffness > 1e-4
                            ? Math.Clamp(remaining * 0.7 / stiffness, minStep, step)
                            : step;

                        await MoveZAsync(size, reached <= 0 ? options.ApproachSpeed : options.PressSpeed, ct,
                            "Z 压向目标力").ConfigureAwait(false);
                        pressed += size;
                        steps++;
                        if (pressed > maxTravel)
                            return (false, $"压入 {pressed:0.###}{zAxis.UnitText} 仍未到目标力增量 {options.TargetForce:0.###}" +
                                           $"（当前 {reached:0.###}）：检查工件是否放好/传感器是否接对，或把「目标力」调小");

                        await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                        await Task.Delay(Math.Clamp(options.DwellMs / 4, 15, 200), ct).ConfigureAwait(false);

                        var probe = await ReadMedianAsync(3, ct).ConfigureAwait(false);
                        if (probe is not null)
                        {
                            var k = (probe.Value - baseline - reached) / size;
                            if (k > 1e-5)
                                stiffness = stiffness > 0 ? 0.5 * stiffness + 0.5 * k : k;
                        }
                    }

                    if (reached < options.TargetForce)
                        return (false, $"压了 {steps} 步仍未到目标力增量 {options.TargetForce:0.###}（当前 {reached:0.###}）");

                    // 可选：锁之前再压一点（默认 0；只有嫌压力曲线太平才用，注意别顶到力上限）
                    var pressDepth = options.PeakDepthUm;
                    if (pressDepth > 0 && stiffness > 1e-4)
                    {
                        var room = Math.Max(0.5, (options.ForceLimit * 0.8 - reached) / stiffness);
                        if (pressDepth > room)
                        {
                            ParallelAlignLog.Write($"   注意：按刚度≈{stiffness:0.###}kPa/{zAxis.UnitText} 估，追加压入 " +
                                                   $"{pressDepth:0.###} 会顶到力上限，本次只压 {room:0.###}；" +
                                                   $"建议把「追加压入」改小到 {room:0.###} 左右（或直接填 0）");
                            pressDepth = room;
                        }
                    }

                    if (pressDepth > 0)
                    {
                        await MoveZAsync(pressDepth, options.PressSpeed, ct, "Z 追加压入").ConfigureAwait(false);
                        await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                        await Task.Delay(Math.Clamp(options.DwellMs, 20, 2000), ct).ConfigureAwait(false);
                    }

                    // 压到目标力的瞬间读数是个暂态（现场实测 2~3 秒内会掉一半：接触斑在重新平衡），
                    // 所以先等稳再读，日志里的“起始增量”才是能跟扫描值比较的数
                    await Task.Delay(Math.Clamp(options.DwellMs * 4, 800, 3000), ct).ConfigureAwait(false);

                    var held = await ReadMedianAsync(5, ct).ConfigureAwait(false);
                    if (held is null)
                        return (false, "读压力失败（锁定前）");

                    var heldDelta = held.Value - baseline;
                    if (heldDelta >= options.ForceLimit)
                        return (false, $"锁定前增量 {heldDelta:0.###} ≥ 上限 {options.ForceLimit:0.###}：" +
                                       "把「目标力」降到力上限的 1/5~1/3（转 θ 时压力还会升 2~3 倍），或把「力上限」加大");

                    await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                    var (okZ, posZ) = await MotionHub.Service.ReadPositionAsync(zAxis.Key).ConfigureAwait(false);
                    if (!okZ)
                        return (false, "读取 Z 坐标失败");

                    lockedZ = posZ;
                    onPress();
                    ParallelAlignLog.Write($"   锁 Z：θ={angle:0.####}°，空载 {baseline:0.###}，噪声 σ≈{noise:0.###}，" +
                                           $"压到增量 {reached:0.###}（{pressed:0.###}{zAxis.UnitText}/{steps} 步），" +
                                           $"刚度≈{stiffness:0.###}，追加 {pressDepth:0.###}，" +
                                           $"Z={posZ:0.###}，起始增量 {heldDelta:0.###}");

                    // 提前预警：转 θ 时压力会成倍变化，锁得太高就必然撞力上限（先算给操作员看）
                    if (!double.IsInfinity(options.ForceLimit) && heldDelta > 0 && heldDelta * 2.2 > options.ForceLimit)
                        ParallelAlignLog.Write($"   注意：锁定增量 {heldDelta:0.###} 已到力上限 {options.ForceLimit:0.###} 的 " +
                                               $"{heldDelta / options.ForceLimit * 100:0}%，扫描时压力可能升到 2~3 倍 —— " +
                                               $"建议把「目标力」降到 {options.ForceLimit / 4:0.###} 左右，或把「力上限」加大");
                    return (true, "");
                }

                if (lockedZ is null)
                {
                    var locked = await LockDepthAsync().ConfigureAwait(false);
                    if (!locked.Ok)
                        return (false, 0, locked.Error);
                }
                else
                {
                    // Z 不动，只转 θ（与原工程一致）
                    await WaitStoppedAsync(thetaAxis.Key, ct).ConfigureAwait(false);
                    var preTarget = angle - options.BacklashDegrees;
                    var pre = await MoveThetaWithRetryAsync(thetaAxis.Key, preTarget, options.ThetaSpeed, ct)
                        .ConfigureAwait(false);
                    if (!pre.Success && !IsSubPulseMove(pre.Message))
                        return (false, 0, $"θ 预转到 {preTarget:0.####}° 失败：{pre.Message}");

                    var thetaMove = await MoveThetaWithRetryAsync(thetaAxis.Key, angle, options.ThetaSpeed, ct)
                        .ConfigureAwait(false);
                    if (!thetaMove.Success && !IsSubPulseMove(thetaMove.Message))
                        return (false, 0, $"θ 转到 {angle:0.####}° 失败：{thetaMove.Message}");
                    await WaitStoppedAsync(thetaAxis.Key, ct).ConfigureAwait(false);

                    // 刚锁完 Z 的头一两个点，压力还在随接触斑/工件蠕变重新平衡（现场日志里
                    // 第一个点的正向读数比反向高 8kPa，就是没等稳），首两点加长稳定时间
                    var settle = Math.Clamp(options.DwellMs, 20, 2000);
                    if (reads < 2)
                        settle = Math.Max(settle * 3, 600);
                    await Task.Delay(settle, ct).ConfigureAwait(false);
                }

                var final = await ReadMedianAsync(5, ct).ConfigureAwait(false);
                if (final is null)
                    return (false, 0, "读压力失败");

                reads++;
                var value = final.Value - (emptyLoad ?? final.Value);
                if (value >= options.ForceLimit)
                    return (false, 0, $"超压：增量 {value:0.###} ≥ 上限 {options.ForceLimit:0.###}" +
                                      $"（Z 锁在 {lockedZ:0.###}，转到 θ={angle:0.####}° 时压力升高：" +
                                      "把「追加压入」减小，或把「力上限」加大）");

                return (true, value, "");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (false, 0, ex.Message);
            }
        };
    }

    // ---------------- 真实硬件动作（压到目标力并返回 Z） ----------------

    /// <summary>
    /// 造出“在某个角度压到目标力并返回 Z”的动作。
    /// <para>
    /// 两个现场坑（都在这里处理）：
    /// 1) 压力传感器可能有很大空载偏移（例如空载就 250 kPa）：所以**目标力/力上限都按“相对空载的增量”**判断，
    ///    不能用绝对读数——否则 10 kPa 的目标在 250 kPa 的偏移下一点就“到”，或一进门就“超压”。
    /// 2) 每一步压完必须**等 Z 停稳**再退开，否则会撞上“轴仍在运动中，请等停止后再点动”。
    /// </para>
    /// </summary>
    private static Func<double, CancellationToken, Task<(bool Ok, double Z, string Error)>> BuildHardwareMeasure(
        ParallelAlignOptions options,
        AxisConfig thetaAxis,
        AxisConfig zAxis,
        SensorConfig sensor,
        Action onPress)
    {
        // 整个调平过程共用：空载基线 + 固定的预备 Z（都只在第一次测出来）
        double? emptyLoad = null;
        double? standbyZ = null;          // 关键：必须跨测量保留，否则每次“预备位”都在漂
        var learnedStiffness = 0.0;       // 跨角度复用的刚度估计：下一角度第一步即可按剩余力定步长
        var baselineLock = new object();

        async Task<bool> MoveZAsync(double distance, double speed, CancellationToken ct, string what)
        {
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var move = await MotionHub.Service.MoveRelativeAsync(zAxis.Key, distance, speed, ct,
                    blockOnLimit: true, invertDirection: false).ConfigureAwait(false);
                if (move.Success)
                    return true;

                // “仍在运动中”是可恢复的：等一下重试
                if (move.Message.Contains("运动中", StringComparison.Ordinal))
                {
                    await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                    await Task.Delay(80, ct).ConfigureAwait(false);
                    continue;
                }

                throw new InvalidOperationException($"{what}失败：{move.Message}");
            }

            throw new InvalidOperationException($"{what}失败：轴一直处于运动状态，无法下发");
        }

        return async (angle, ct) =>
        {
            try
            {
                // ① 卸力：退到「同一个预备 Z」再压（每次都从同一高度开始，重复性最好）
                await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);

                var clearance = Math.Max(options.Clearance, 100);
                // 单轴 θY 的旋转中心可能偏在接触区一侧：转到最远扫描角时，
                // 较远边缘会比中心多下沉 R·sin|Δθ|。固定预备位必须把这部分也留在外侧，
                // 否则虽然每次都“退开 clearance”，实际仍有角点碰到 FA。
                var initialSafeOffset = clearance + Math.Max(0, options.RotationEnvelopeUm);

                var (startOk, startZ) = await MotionHub.Service.ReadPositionAsync(zAxis.Key).ConfigureAwait(false);
                // 关键：预备位只标定一次。若每次都用“上一次压入位置 - clearance”重算，
                // 基准会跟着每个角度的深度漂移，深度曲线和重复性都会被污染。
                if (startOk && standbyZ is null)
                    standbyZ = startZ - initialSafeOffset;

                async Task<double?> ReadMedianAsync(int samples)
                {
                    var values = new List<double>(samples);
                    for (var i = 0; i < Math.Max(1, samples); i++)
                    {
                        var reading = await SensorService.ReadAsync(sensor, ct).ConfigureAwait(false);
                        if (!reading.Ok)
                            return null;
                        values.Add(reading.Value);
                        if (i < samples - 1)
                            await Task.Delay(35, ct).ConfigureAwait(false);
                    }

                    values.Sort();
                    return values[values.Count / 2];
                }

                async Task ReturnToStandbyAsync()
                {
                    if (standbyZ is null)
                    {
                        await MoveZAsync(-initialSafeOffset, options.ApproachSpeed, ct, "Z 按偏心回转包络退开").ConfigureAwait(false);
                        var (ok, z) = await MotionHub.Service.ReadPositionAsync(zAxis.Key).ConfigureAwait(false);
                        if (ok)
                            standbyZ = z;
                    }
                    else
                    {
                        for (var attempt = 0; attempt < 5; attempt++)
                        {
                            var move = await MotionHub.Service.MoveToAsync(zAxis.Key, standbyZ.Value,
                                options.ApproachSpeed, ct, blockOnLimit: true).ConfigureAwait(false);
                            if (move.Success)
                                break;
                            if (!move.Message.Contains("运动中", StringComparison.Ordinal))
                                throw new InvalidOperationException($"Z 回到预备位失败：{move.Message}");
                            await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                            await Task.Delay(80, ct).ConfigureAwait(false);
                        }
                    }

                    await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                }

                await ReturnToStandbyAsync().ConfigureAwait(false);
                await Task.Delay(Math.Clamp(options.DwellMs / 2, 20, 500), ct).ConfigureAwait(false);

                // 首次空载建立基准用 5 帧；后续角度同一预备位用 3 帧确认“确实已卸力”即可。
                var freeReading = await ReadMedianAsync(emptyLoad is null ? 5 : 3).ConfigureAwait(false);
                if (freeReading is null)
                    return (false, 0, "读压力失败（退开后）");

                lock (baselineLock)
                    emptyLoad ??= freeReading.Value;

                var baseline = emptyLoad.Value;

                // 如果退开后仍然在受力（残余力/工件没离开），继续退，最多 15 次
                var residualRounds = 0;
                // 残余力门槛从目标力的 50% 收紧到约 12%：否则预备位仍带 3~4kPa 接触力时，
                // 下一角度只需压一点就“到目标”，测出的 Z 不再代表同一恒力条件。
                while (freeReading.Value - baseline >= Math.Max(options.TargetForce * 0.12, 0.5) && residualRounds < 15)
                {
                    residualRounds++;
                    await MoveZAsync(-clearance, options.ApproachSpeed, ct, "Z 卸力").ConfigureAwait(false);
                    await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                    await Task.Delay(60, ct).ConfigureAwait(false);

                    freeReading = await ReadMedianAsync(3).ConfigureAwait(false);
                    if (freeReading is null)
                        return (false, 0, "读压力失败（卸力时）");

                    var (okNow, zNow) = await MotionHub.Service.ReadPositionAsync(zAxis.Key).ConfigureAwait(false);
                    if (okNow)
                        standbyZ = zNow;
                }

                if (residualRounds > 0)
                    ParallelAlignLog.Write($"   卸力：额外退 {residualRounds} 次，增量回到 " +
                                           $"{freeReading.Value - baseline:+0.###;-0.###}");

                // ② 转到目标角度（先退预退角再走到目标，保证同方向逼近）
                await WaitStoppedAsync(thetaAxis.Key, ct).ConfigureAwait(false);

                var preTarget = angle - options.BacklashDegrees;
                var pre = await MoveThetaWithRetryAsync(thetaAxis.Key, preTarget, options.ThetaSpeed, ct).ConfigureAwait(false);
                if (!pre.Success && !IsSubPulseMove(pre.Message))
                    return (false, 0, $"θ 预转到 {preTarget:0.####}° 失败：{pre.Message}");

                var thetaMove = await MoveThetaWithRetryAsync(thetaAxis.Key, angle, options.ThetaSpeed, ct).ConfigureAwait(false);
                if (!thetaMove.Success && !IsSubPulseMove(thetaMove.Message))
                    return (false, 0, $"θ 转到 {angle:0.####}° 失败：{thetaMove.Message}");

                await WaitStoppedAsync(thetaAxis.Key, ct).ConfigureAwait(false);
                await Task.Delay(Math.Clamp(options.DwellMs, 20, 2000), ct).ConfigureAwait(false);

                // ③ 压到目标力：步长按剩余力误差自适应；刚度法在这段行程里**采样**，最后用最小二乘求斜率
                //    旧做法是“到 F1 停一下记 Z1”，但步长一大就会跨过 F1（实测 F1=10 时读到 15.5），
                //    名义 ΔF 和实际 ΔF 差一倍，刚度直接算错 —— 改成对 (压入量, 增量) 做直线拟合。
                var isStiff = options.MeasureMode == ParallelAlignMeasureMode.Stiffness;
                var valueName = isStiff ? "刚度" : "深度";
                var forceLow = Math.Clamp(options.ForceLow, 0.1, options.TargetForce * 0.8);
                var pressure = freeReading.Value;
                var delta = pressure - baseline;
                var pressed = 0.0;
                var stiffnessEstimate = learnedStiffness; // kPa/μm（上一角度热启动，持续在本角度内递推）
                var maxStep = Math.Max(options.PressStepMax, 2.0);
                // 深度法最后落点允许用更细的 0.2μm 步长；刚度法保持最小步长以留足斜率采样点。
                var minStep = isStiff ? Math.Max(options.PressStepMin, 0.2) : 0.2;
                var safety = isStiff ? 0.70 : 0.55;
                var steps = 0;
                var samples = isStiff ? new List<(double Pressed, double Delta)>() : null;
                samples?.Add((0, delta));
                var overshootCorrections = 0;
                var overshootBand = Math.Max(0.15, options.TargetForce * 0.05);

                ParallelAlignLog.Write($"   θ={angle:0.####}°：空载 {baseline:0.###}，预备Z={standbyZ:0.###}，" +
                                       $"开始压（{valueName}法：" +
                                       (isStiff ? $"{forceLow:0.###}→{options.TargetForce:0.###}" : $"→{options.TargetForce:0.###}") + "）");

                for (var guard = 0; guard < 200; guard++)
                {
                    ct.ThrowIfCancellationRequested();
                    ThrowIfEmergency();

                    if (delta >= options.ForceLimit)
                        return (false, 0, $"超压：增量 {delta:0.###} ≥ 上限 {options.ForceLimit:0.###}" +
                                          $"（读数 {pressure:0.###}，空载 {baseline:0.###}）");

                    if (delta >= options.TargetForce)
                        break;

                    var remaining = options.TargetForce - delta;
                    var size = stiffnessEstimate > 1e-4
                        ? Math.Clamp(remaining * safety / stiffnessEstimate, minStep, maxStep)
                        : maxStep;

                    // 深度法进入目标附近后再收一档，避免因刚度估计偏差一步跨过目标力；
                    // 这一步只在最后 12% 力程生效，不牺牲前段速度。
                    if (!isStiff && stiffnessEstimate > 1e-4
                        && remaining <= Math.Max(0.4, options.TargetForce * 0.12))
                    {
                        var landing = Math.Clamp(remaining * 0.5 / Math.Max(stiffnessEstimate, 0.02),
                            minStep, Math.Min(maxStep, Math.Max(minStep, size)));
                        size = landing;
                    }

                    // 刚度法：进入力带之前把步长压小，保证 F1~F2 之间有足够采样点（斜率才准）
                    if (isStiff && delta > forceLow * 0.7)
                    {
                        var bandStep = Math.Max(minStep,
                            (options.TargetForce - forceLow) / 5.0 / Math.Max(stiffnessEstimate, 0.02));
                        size = Math.Min(size, bandStep);
                    }

                    await MoveZAsync(size, options.PressSpeed, ct, "Z 压入").ConfigureAwait(false);
                    pressed += size;
                    steps++;

                    if (pressed > 5000)
                        return (false, 0, $"压入超过 5000{zAxis.UnitText} 仍未到目标力增量 {options.TargetForce:0.###}");

                    await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                    await Task.Delay(Math.Clamp(options.DwellMs / 4, 15, 200), ct).ConfigureAwait(false);

                    // 只采样一次：本次读数直接成为下一轮判断的当前值，删掉原来循环顶部重复的 3 帧读取。
                    var probe = await ReadMedianAsync(3).ConfigureAwait(false);
                    if (probe is null)
                        return (false, 0, "读压力失败");

                    var previousDelta = delta;
                    pressure = probe.Value;
                    delta = pressure - baseline;
                    samples?.Add((pressed, delta));

                    if (delta >= options.ForceLimit)
                        return (false, 0, $"超压：增量 {delta:0.###} ≥ 上限 {options.ForceLimit:0.###}" +
                                          $"（读数 {pressure:0.###}，空载 {baseline:0.###}）");

                    var k = stiffnessEstimate > 1e-6 ? (delta - previousDelta) / size : 0;
                    if (k > 1e-5)
                        stiffnessEstimate = stiffnessEstimate > 0 ? 0.5 * stiffnessEstimate + 0.5 * k : k;

                    // 若首步/大步仍冲过目标力，按已估刚度退掉超出量，再用更小步长重新落点。
                    // 最多回收 2 次，避免在噪声带里来回找；正常收敛路径不会触发。
                    while (!isStiff && stiffnessEstimate > 1e-4
                           && delta > options.TargetForce + overshootBand
                           && overshootCorrections < 2)
                    {
                        overshootCorrections++;
                        var excess = delta - options.TargetForce;
                        var back = Math.Clamp(excess / stiffnessEstimate * 0.8,
                            minStep, Math.Min(maxStep, 5.0));
                        ParallelAlignLog.Write($"   θ={angle:0.####}°：压力增量 {delta:0.###} 超过目标 " +
                                               $"{excess:0.###}，按刚度退 {back:0.###}{zAxis.UnitText} 后重新落点（{overshootCorrections}/2）");
                        await MoveZAsync(-back, options.BackoffSpeed, ct, "Z 过冲回收").ConfigureAwait(false);
                        pressed = Math.Max(0, pressed - back);
                        await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                        await Task.Delay(Math.Clamp(options.DwellMs / 3, 20, 200), ct).ConfigureAwait(false);
                        var afterBack = await ReadMedianAsync(3).ConfigureAwait(false);
                        if (afterBack is null)
                            return (false, 0, "读压力失败（过冲回收后）");
                        pressure = afterBack.Value;
                        delta = pressure - baseline;
                        samples?.Add((pressed, delta));
                    }
                }
                if (stiffnessEstimate > 1e-5)
                    learnedStiffness = learnedStiffness > 1e-5
                        ? 0.5 * learnedStiffness + 0.5 * stiffnessEstimate
                        : stiffnessEstimate;
                // ④ 等停稳再读坐标（否则下一次“退开”会被“仍在运动中”挡住）
                await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                await Task.Delay(60, ct).ConfigureAwait(false);

                onPress();
                var (ok, position) = await MotionHub.Service.ReadPositionAsync(zAxis.Key).ConfigureAwait(false);
                if (!ok)
                    return (false, 0, "读取 Z 坐标失败");

                if (!isStiff)
                {
                    ParallelAlignLog.Write($"      压到：读数 {pressure:0.###}（增量 {delta:0.###}），" +
                                           $"压入 {pressed:0.###}{zAxis.UnitText}/{steps} 步" +
                                           $"（实时刚度≈{stiffnessEstimate:0.####}kPa/{zAxis.UnitText}" +
                                           (overshootCorrections > 0 ? $"，过冲回收 {overshootCorrections} 次" : "") +
                                           $"，落点偏差 {delta - options.TargetForce:+0.###;-0.###}），Z={position:0.###}");
                    return (true, position, "");
                }

                // 只取“力带内”的样本（低力×0.6 ~ 目标力+1），做最小二乘：k = ΔF / Δ压入量
                var band = samples!
                    .Where(s => s.Delta >= forceLow * 0.6 && s.Delta <= options.TargetForce + 1.0)
                    .ToList();

                if (band.Count < 3)
                    return (false, 0, $"刚度采样点不足（力带内只有 {band.Count} 个，需要≥3）：" +
                                      "把「目标力」和「低力」拉开，或把「细压速度」降一点");

                var mx = band.Average(s => s.Pressed);
                var my = band.Average(s => s.Delta);
                var sxx = band.Sum(s => (s.Pressed - mx) * (s.Pressed - mx));
                var sxy = band.Sum(s => (s.Pressed - mx) * (s.Delta - my));
                if (sxx < 1e-9)
                    return (false, 0, "刚度采样点落在同一位置（步长太小/没真的移动），无法拟合");

                var slope = sxy / sxx;
                if (slope <= 1e-6)
                    return (false, 0, $"刚度拟合斜率 ≤0（{slope:0.######}kPa/{zAxis.UnitText}）：" +
                                      "压入时力没上升，检查工件是否真的接触/传感器是否接对");

                var ssTot = band.Sum(s => (s.Delta - my) * (s.Delta - my));
                var ssRes = band.Sum(s => Math.Pow(s.Delta - (my + slope * (s.Pressed - mx)), 2));
                var r2 = ssTot > 1e-12 ? 1 - ssRes / ssTot : 1;

                ParallelAlignLog.Write($"      压到：读数 {pressure:0.###}，力带内 {band.Count} 点，" +
                                       $"Z={position:0.###}（累计压入 {pressed:0.###}{zAxis.UnitText}/{steps} 步），" +
                                       $"刚度 k={slope:0.####}kPa/{zAxis.UnitText}（R²={r2:0.###}）");

                // 返回值改用“刚度”：越大越平，拟合会找峰值
                return (true, slope, "");
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return (false, 0, ex.Message);
            }
        };

    }


    /// <summary>把扫描得到的调平曲线发布到界面（窗口订阅后画图）；压力曲线和深度曲线共用。</summary>
    private static void PublishCurve(ParallelAlignOptions options,
        List<(double Angle, double Z)> samples, double bestAngle, double bestZ, bool isMinimum,
        double movedTo, string note, string valueName, string valueUnit, double threshold)
    {
        if (samples.Count == 0)
            return;

        var pts = new List<ParallelAlignCurvePoint>(samples.Count);
        foreach (var s in samples)
            pts.Add(new ParallelAlignCurvePoint(s.Angle, s.Z));

        ParallelAlignCurveHub.Publish(new ParallelAlignCurve(
            options.ThetaAxisName,
            $"{options.ThetaAxisName} {valueName}曲线",
            threshold,
            pts,
            bestAngle,
            bestZ,
            isMinimum,
            movedTo,
            note,
            valueName,
            valueUnit));
    }

    /// <summary>等 Z 停稳（读不到运动状态时抛错，禁止继续下一步）。</summary>
    private static async Task WaitZStoppedAsync(string axisKey, CancellationToken ct, int timeoutMs = 8000)
    {
        var watch = Stopwatch.StartNew();
        while (watch.ElapsedMilliseconds < timeoutMs)
        {
            ct.ThrowIfCancellationRequested();
            bool? moving;
            try
            {
                moving = await MotionHub.Service.IsMovingAsync(axisKey).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException($"读不到轴「{axisKey}」的运动状态", ex);
            }

            if (moving is null)
                throw new InvalidOperationException($"轴「{axisKey}」运动状态不可用");
            if (!moving.Value)
                return;

            await Task.Delay(20, ct).ConfigureAwait(false);
        }
    }

    /// <summary>θ 轴移动：遇到“仍在运动中”就等停稳后重试，最多 5 次。</summary>
    private static async Task<MotionResult> MoveThetaWithRetryAsync(string axisKey, double angle,
        double speed, CancellationToken ct)
    {
        MotionResult? last = null;
        for (var attempt = 0; attempt < 5; attempt++)
        {
            last = await MotionHub.Service.MoveToAsync(axisKey, angle, speed, ct, blockOnLimit: false)
                .ConfigureAwait(false);
            if (last.Success)
                return last;

            if (!last.Message.Contains("运动中", StringComparison.Ordinal))
                return last;

            await WaitStoppedAsync(axisKey, ct).ConfigureAwait(false);
            await Task.Delay(80, ct).ConfigureAwait(false);
        }

        return last ?? MotionResult.Fail("θ 移动失败");
    }

    /// <summary>等任意轴停稳。</summary>
    private static async Task WaitStoppedAsync(string axisKey, CancellationToken ct, int timeoutMs = 8000)
        => await WaitZStoppedAsync(axisKey, ct, timeoutMs).ConfigureAwait(false);
    private static async Task<double> ReadThetaAsync(AxisConfig? axis, CancellationToken ct)
    {
        if (axis is null)
            return 0;

        var (ok, position) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
        return ok ? position : 0;
    }

    private static async Task MoveThetaAsync(AxisConfig? axis, double angle, ParallelAlignOptions options,
        CancellationToken ct)
    {
        if (axis is null)
            return;

        var result = await MotionHub.Service.MoveToAsync(axis.Key, angle, options.ThetaSpeed, ct,
            blockOnLimit: false).ConfigureAwait(false);
        if (!result.Success && !IsSubPulseMove(result.Message))
            ParallelAlignLog.Write($"θ 转到 {angle:0.####}° 失败：{result.Message}");
    }

    private static async Task SafeStopAsync(AxisConfig? zAxis, AxisConfig? thetaAxis)
    {
        try
        {
            if (zAxis is not null)
                await MotionHub.Service.StopAsync(zAxis.Key, emergency: true).ConfigureAwait(false);
            if (thetaAxis is not null)
                await MotionHub.Service.StopAsync(thetaAxis.Key, emergency: true).ConfigureAwait(false);
        }
        catch
        {
            // 停不下来也不掩盖原始错误
        }
    }

    /// <summary>
    /// “步距过小 / 未下发”= 请求的位移不足 1 个脉冲。这不是故障：说明轴已经在目标位置附近，
    /// 按“已到位”处理（θ 轴分辨率粗的时候，0.1° 预退就会碰到这种情况）。
    /// </summary>
    private static bool IsSubPulseMove(string? message)
        => !string.IsNullOrWhiteSpace(message)
           && message.Contains("步距过小", StringComparison.Ordinal);

    private static void ThrowIfEmergency()
    {
        if (MotionHub.IsEmergencyStop)
            throw new InvalidOperationException("软件急停已生效");
    }

    private static AxisConfig? FindAxis(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        return MotionHub.Service.Get(text.Trim())
               ?? MotionHub.Axes.FirstOrDefault(a =>
                   string.Equals(a.DisplayName, text.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static ParallelAlignResult Fail(string message, Stopwatch watch, int presses = 0)
    {
        ParallelAlignLog.Write($"!!! 调平行中止：{message}");
        return new ParallelAlignResult(false, message, 0, 0, 0, 0, presses, watch.ElapsedMilliseconds);
    }
}

/// <summary>调平行日志（Logs\ParallelAlign.log）。</summary>
public static class ParallelAlignLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("ParallelAlign");

    /// 调平日志路径。
    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "ParallelAlign.log");

    /// 写一行调平日志（委托统一 FileLog）。
    public static void Write(string message) => Log.Info(message);
}
