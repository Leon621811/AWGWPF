using System.Diagnostics;
using AwgWpf.Motion;
using AwgWpf.Motor;
using AwgWpf.Sensor;

namespace AwgWpf.Coupling;

/// <summary>θY 最深 Z 曲线的左右不对称折线峰拟合结果。</summary>
internal sealed record ThetaYPeakFit(
    double Angle,
    double Depth,
    double LeftSlopeUmPerDegree,
    double RightSlopeUmPerDegree,
    double RmseUm)
{
    /// <summary>由左右观测臂长差异估计的旋转中心 X 偏置比例。</summary>
    public double Asymmetry => (LeftSlopeUmPerDegree - RightSlopeUmPerDegree)
                               / Math.Max(1e-9, LeftSlopeUmPerDegree + RightSlopeUmPerDegree);
}

public static partial class ParallelAlignRunner
{
    private static bool IsThetaYAxis(AxisConfig axis)
    {
        var normalized = (axis.DisplayName + " " + axis.Key)
            .Replace(" ", "", StringComparison.Ordinal)
            .Replace("\t", "", StringComparison.Ordinal);
        return normalized.Contains("θY", StringComparison.OrdinalIgnoreCase)
               || normalized.Contains("ThetaY", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 拟合“达到同一目标力时的最深 Z”。棱镜绕偏心的 θY 旋转时，峰左右的接触臂长不同，
    /// 曲线会是不对称的倒 V；普通抛物线会把峰位拉偏，所以这里分别拟合左右斜率并求交。
    /// </summary>
    internal static ThetaYPeakFit? TryFitThetaYDepthPeak(
        IReadOnlyList<(double Angle, double Z)> input,
        double minimumRangeUm = 4)
    {
        if (input.Count < 5)
            return null;

        var samples = input.OrderBy(s => s.Angle).ToList();
        var zRange = samples.Max(s => s.Z) - samples.Min(s => s.Z);
        if (zRange < Math.Max(0.1, minimumRangeUm))
            return null;

        var low = samples[1].Angle;                  // 保证峰左右至少各有两个实测点
        var high = samples[^2].Angle;
        if (high - low <= 1e-9)
            return null;

        ThetaYPeakFit? best = null;
        var bestSse = double.PositiveInfinity;
        const int grid = 320;

        for (var i = 0; i <= grid; i++)
        {
            var peak = low + (high - low) * i / grid;
            // D = d0 - cL*(peak-angle)_+ - cR*(angle-peak)_+
            // 未知量 [d0, cL, cR]；左右斜率独立，直接适配旋转中心偏心。
            double s00 = 0, s01 = 0, s02 = 0, s11 = 0, s12 = 0, s22 = 0;
            double r0 = 0, r1 = 0, r2 = 0;
            foreach (var (angle, depth) in samples)
            {
                var left = Math.Max(0, peak - angle);
                var right = Math.Max(0, angle - peak);
                var a = 1.0;
                var b = -left;
                var c = -right;
                s00 += a * a; s01 += a * b; s02 += a * c;
                s11 += b * b; s12 += b * c; s22 += c * c;
                r0 += a * depth; r1 += b * depth; r2 += c * depth;
            }

            var m = new[,] { { s00, s01, s02 }, { s01, s11, s12 }, { s02, s12, s22 } };
            if (!Solve3(m, new[] { r0, r1, r2 }, out var d0, out var cLeft, out var cRight))
                continue;
            if (!double.IsFinite(d0) || cLeft <= 0.05 || cRight <= 0.05)
                continue;

            var sse = 0.0;
            foreach (var (angle, depth) in samples)
            {
                var predicted = d0 - cLeft * Math.Max(0, peak - angle) - cRight * Math.Max(0, angle - peak);
                var residual = depth - predicted;
                sse += residual * residual;
            }

            // 固定用 SSE 选择；斜率已要求两侧均使“离开峰值后深度下降”，因此自然拒绝谷型曲线。
            if (sse < bestSse)
            {
                bestSse = sse;
                best = new ThetaYPeakFit(
                    peak, d0, cLeft, cRight, Math.Sqrt(sse / samples.Count));
            }
        }

        return best;
    }

    public static async Task<ParallelAlignPlanResult> RunThetaYDepthPeakPlanAsync(
        ParallelAlignProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        Func<string, Func<double, CancellationToken, Task<(bool Ok, double Z, string Error)>>?>? measureForAxis = null)
    {
        var watch = Stopwatch.StartNew();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "（未命名调平方案）" : profile.Name;
        ParallelAlignPlanResult Fail(string message) =>
            new(false, message, Array.Empty<ParallelAlignAxisOutcome>(), 1, watch.ElapsedMilliseconds);

        if (!profile.Enabled)
            return Fail($"调平方案「{name}」已停用");

        var axisName = profile.ThetaAxisName?.Trim() ?? "";
        if (axisName.Length == 0)
            return Fail($"调平方案「{name}」未选择 θY 旋转轴");

        var hardwareBacklashDegrees = 0.1;
        if (measureForAxis is null)
        {
            if (FindAxis(axisName) is not { Kind: AxisKind.Rotary } thetaAxis || !IsThetaYAxis(thetaAxis))
                return Fail($"调平方案「{name}」的旋转轴「{axisName}」必须是输入 θY 一类绕 Y 旋转的轴");
            if (FindAxis(profile.ZAxisName) is not { Kind: AxisKind.Linear } zAxis)
                return Fail($"调平方案「{name}」的压轴「{profile.ZAxisName}」必须是驱动棱镜的输入 Z 直线轴");
            if (SensorHub.Find(profile.SensorName) is null)
                return Fail($"调平方案「{name}」的压力传感器「{profile.SensorName}」不存在");
            if (profile.TargetForce <= 0)
                return Fail($"调平方案「{name}」的目标力必须大于 0（按相对空载增量计算）");
            if (profile.ForceLimit <= profile.TargetForce)
                return Fail($"调平方案「{name}」力上限必须大于目标力");

            if (!ParallelAlignOptions.CheckAngularResolution(thetaAxis, profile.HalfAngleDegrees,
                    profile.Points, out var resolution, out hardwareBacklashDegrees, profile.StepDegrees))
                return Fail($"θY 分辨率不足：{resolution}");

            ParallelAlignLog.Write($"   单轴 θY：{resolution}；安全回转包络 {profile.ThetaYSafeRotationEnvelopeUm:0.###}μm" +
                                   $"（中心X偏置 {profile.ThetaYPivotOffsetXUm:+0;-0;0} / Z {profile.ThetaYPivotOffsetZUm:0}，" +
                                   $"接触区半长 {profile.ThetaYContactHalfLengthUm:0}μm）");
        }

        var options = ParallelAlignOptions.FromProfile(profile, axisName);
        if (measureForAxis is null)
            options = options with { BacklashDegrees = hardwareBacklashDegrees };
        var measure = measureForAxis?.Invoke(axisName);
        var result = await AlignThetaYDepthPeakAsync(options, progress, ct, measure).ConfigureAwait(false);
        var outcome = new ParallelAlignAxisOutcome(
            axisName, result.Success, result.AngleBefore, result.AngleAfter,
            result.ZBefore, result.ZAfter, result.Message);
        return new ParallelAlignPlanResult(
            result.Success, result.Message, new[] { outcome }, 1, result.ElapsedMs);
    }

    public static async Task<ParallelAlignResult> AlignThetaYDepthPeakAsync(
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

        ParallelAlignResult Fail(string message) =>
            new(false, message, 0, 0, 0, 0, presses, watch.ElapsedMilliseconds);

        if (measureAt is null)
        {
            if (thetaAxis is null || thetaAxis.Kind != AxisKind.Rotary || !IsThetaYAxis(thetaAxis))
                return Fail($"θ 轴「{options.ThetaAxisName}」必须是输入 θY 旋转轴");
            if (zAxis is null || zAxis.Kind != AxisKind.Linear)
                return Fail($"Z 轴「{options.ZAxisName}」必须是移动棱镜的直线轴");
            if (sensor is null)
                return Fail($"压力传感器「{options.SensorName}」不存在");
            measureAt = BuildHardwareMeasure(options, thetaAxis, zAxis, sensor, () => presses++);
        }

        try
        {
            var startAngle = await ReadThetaAsync(thetaAxis, ct).ConfigureAwait(false);

            // 扫描范围同时受“最大角度”和该轴软限位约束；每条边单独计算，旋转中心偏心不要求左右等长。
            var allowedLow = startAngle - options.MaxAngleDegrees;
            var allowedHigh = startAngle + options.MaxAngleDegrees;
            if (thetaAxis?.Limit.Enabled == true)
            {
                // 每次转到目标角前会先退到 angle-Backlash 再正向逼近；低侧必须预留这层余量。
                allowedLow = Math.Max(allowedLow, thetaAxis.Limit.Min + options.BacklashDegrees);
                allowedHigh = Math.Min(allowedHigh, thetaAxis.Limit.Max);
            }

            var initialHalf = Math.Min(options.HalfAngleDegrees,
                Math.Min(startAngle - allowedLow, allowedHigh - startAngle));
            if (initialHalf < 1e-4)
                return Fail("θY 当前角度贴近软限位或最大角度边界，没有安全扫描空间");

            const double MinPeakRangeUm = 4.0;
            const double MinAdvanceUm = 1.0;
            ScanResult? coarse = null;
            ThetaYPeakFit? coarseFit = null;
            var center = startAngle;
            var half = initialHalf;

            // 峰值不在首轮范围内且曲线有明确走向时，最多沿同一方向扩展两轮，不无界追边。
            for (var attempt = 0; attempt < 3; attempt++)
            {
                coarse = await ScanAsync(measureAt, center, half, options.Points, zAxis?.UnitText ?? "μm",
                        progress, ct, doublePass: options.DepthDoublePass, valueLabel: "最深Z", fromCenter: false,
                        stepDegrees: options.StepDegrees)
                    .ConfigureAwait(false);
                if (!coarse.Ok || coarse.Samples.Count < 5)
                    return Fail($"θY 粗扫失败：{(coarse.Error.Length > 0 ? coarse.Error : "有效点不足 5 个")}");

                coarseFit = TryFitThetaYDepthPeak(coarse.Samples, MinPeakRangeUm);
                if (coarseFit is not null)
                    break;

                if (attempt == 2)
                    break;

                var first = coarse.Samples[0];
                var last = coarse.Samples[^1];
                var max = coarse.Samples.MaxBy(s => s.Z);
                if (max.Z - Math.Min(first.Z, last.Z) < MinAdvanceUm)
                    break;

                double direction;
                if (max.Angle >= last.Angle - 1e-6 && last.Z > first.Z)
                    direction = 1;
                else if (max.Angle <= first.Angle + 1e-6 && first.Z > last.Z)
                    direction = -1;
                else
                    break;

                var next = center + direction * half;
                if (next - half < allowedLow - 1e-9 || next + half > allowedHigh + 1e-9)
                    break;
                center = next;
                ParallelAlignLog.Write($"   粗扫曲线仍向{(direction > 0 ? "+" : "-")}θ 加深，单向扩展到中心 θ={center:0.####}°");
            }

            if (coarse is null || coarseFit is null)
                return Fail("θY 扫描曲线没有找到“中间最深、两边变浅”的峰值。" +
                            "已保持角度不动；请检查目标力/空载增量、增加扫描半角，或确认 θY 方向和接触面。");

            var bestSamples = coarse.Samples;
            var bestFit = coarseFit;
            var fineHalf = Math.Min(Math.Max(half / 3, 0.02),
                Math.Min(bestFit.Angle - allowedLow, allowedHigh - bestFit.Angle));
            if (fineHalf > 1e-4)
            {
                var fine = await ScanAsync(measureAt, bestFit.Angle, fineHalf, 5, zAxis?.UnitText ?? "μm",
                        progress, ct, doublePass: options.DepthDoublePass, valueLabel: "最深Z", fromCenter: false,
                        stepDegrees: 0)
                    .ConfigureAwait(false);
                if (fine.Ok && fine.Samples.Count >= 5)
                {
                    var fineFit = TryFitThetaYDepthPeak(fine.Samples, 2.0);
                    if (fineFit is not null)
                    {
                        bestSamples = fine.Samples;
                        bestFit = fineFit;
                    }
                    else
                    {
                        ParallelAlignLog.Write("   细扫没有形成可靠的倒峰，保留粗扫峰值");
                    }
                }
            }

            // measureAt 内部会先回到带偏心包络的固定预备位，再转 θY、最后轻压，
            // 所以复核过程本身也保证“转轴时完全离面”。
            var verify = await measureAt(bestFit.Angle, ct).ConfigureAwait(false);
            if (!verify.Ok)
                return Fail($"θY 峰值复核失败：{verify.Error}");

            // 复核点测完时 Z 仍停在目标轻触力上。方案结束前一定主动抬起，
            // 不能把“下次测量会退开”的假设留给流程后面的动作。
            if (zAxis is not null)
            {
                var (okZ, pressedZ) = await MotionHub.Service.ReadPositionAsync(zAxis.Key).ConfigureAwait(false);
                if (!okZ)
                    return Fail("复核后读取 Z 坐标失败，无法安全卸力");
                var retract = Math.Max(options.Clearance, 100) + Math.Max(0, options.RotationEnvelopeUm);
                var unload = await MoveAxisPriorityAsync(zAxis.Key, pressedZ - retract,
                        Math.Max(options.ApproachSpeed, 100), ct, "单轴 θY 复核后 Z 卸力抬开")
                    .ConfigureAwait(false);
                if (!unload.Ok)
                    return Fail($"复核后 Z 卸力失败：{unload.Error}");
                await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
            }

            var before = coarse.Samples.OrderBy(s => Math.Abs(s.Angle - startAngle)).First();
            var improvement = verify.Z - before.Z;
            var verdict = improvement > 0.5
                ? $"转角后下探加深 {improvement:0.###}μm"
                : Math.Abs(improvement) <= 0.5
                    ? "已在峰值附近"
                    : $"转角后反而变浅 {Math.Abs(improvement):0.###}μm（检查压力漂移或接触异常）";
            var estimatedPivotOffset = bestFit.Asymmetry * Math.Max(0, options.ContactHalfLengthUm);

            ParallelAlignLog.Write($"   不对称峰：θ={bestFit.Angle:0.####}°，最深Z={bestFit.Depth:0.###}μm，" +
                                   $"左斜率 {bestFit.LeftSlopeUmPerDegree:0.###} / 右斜率 {bestFit.RightSlopeUmPerDegree:0.###}μm/°" +
                                   $"（比值 {(bestFit.RightSlopeUmPerDegree / Math.Max(1e-9, bestFit.LeftSlopeUmPerDegree)):0.###}，" +
                                   $"RMSE {bestFit.RmseUm:0.###}μm），复核实测 {verify.Z:0.###}μm" +
                                   $"（与拟合峰差 {Signed(verify.Z - bestFit.Depth)}μm），{verdict}");
            if (options.ContactHalfLengthUm > 0)
            {
                ParallelAlignLog.Write($"   旋转中心偏心：按接触区半长 {options.ContactHalfLengthUm:0}μm " +
                                       $"反算中心 X 偏置≈{estimatedPivotOffset:+0;-0;0}μm；方案填写为 " +
                                       $"{options.PivotOffsetXUm:+0;-0;0}μm");
                if (Math.Abs(estimatedPivotOffset - options.PivotOffsetXUm)
                    > Math.Max(500, options.ContactHalfLengthUm * 0.25))
                    ParallelAlignLog.Write("   注意：曲线反算偏心与方案填写相差较大；左右斜率拟合仍按实测独立计算，但请复核安全包络尺寸");
            }

            PublishCurve(options, bestSamples, bestFit.Angle, bestFit.Depth, isMinimum: false,
                movedTo: bestFit.Angle, note: "θY偏心不对称峰（只找最深Z）",
                valueName: "最深Z", valueUnit: zAxis?.UnitText ?? "μm", threshold: double.NaN);

            var elapsed = watch.ElapsedMilliseconds;
            var message = $"单轴θY：{startAngle:0.####}° → {bestFit.Angle:0.####}°，" +
                          $"最深Z {before.Z:0.###} → {verify.Z:0.###}{zAxis?.UnitText ?? "μm"}（{verdict}），" +
                          $"左右斜率 {bestFit.LeftSlopeUmPerDegree:0.##}/{bestFit.RightSlopeUmPerDegree:0.##}μm/°";
            var verified = improvement >= -0.5;
            return new ParallelAlignResult(verified, message, startAngle, bestFit.Angle,
                before.Z, verify.Z, presses, elapsed);
        }
        catch (OperationCanceledException)
        {
            await SafeStopAsync(zAxis, thetaAxis).ConfigureAwait(false);
            return Fail("单轴 θY 调平已取消");
        }
        catch (Exception ex)
        {
            await SafeStopAsync(zAxis, thetaAxis).ConfigureAwait(false);
            return Fail($"单轴 θY 调平异常：{ex.GetType().Name} - {ex.Message}");
        }
    }

}
