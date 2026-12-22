using System.Diagnostics;
using AwgWpf.Motion;
using AwgWpf.Motor;
using AwgWpf.Sensor;

namespace AwgWpf.Coupling;

/// <summary>
/// 「压力曲线」的**快速扫掠**做法：压到阈值压力 → 锁住 Z → θ 一路扫过去（每步只停几十毫秒、读一次），
/// 一条曲线几秒钟就出来，取最低点（相对最平）。
/// <para>
/// 和逐点停读的区别只在采样：这里不停留、只读一次、不做细扫、一轮结束 —— 也就是老工程
/// <c>ShuRuDuanTiaoPingXing</c> 那种「0.2° 一步、SLEEP(20)、扫一遍」的节奏，所以是“几秒”。
/// 代价是单点噪声大，所以默认正反各扫一遍取平均（两遍时间对称，漂移正好抵消）。
/// </para>
/// </summary>
public static partial class ParallelAlignRunner
{
    /// <summary>
    /// 把正/反两遍扫掠按**角度**配对平均（反向那遍的角度是从大到小，不能按下标对齐）。
    /// 返回按角度升序的样本；单遍时直接返回正向那遍。
    /// </summary>
    public static List<(double Angle, double Z)> MergeTwoPassSweeps(
        IReadOnlyList<ParallelAlignCurvePoint> forward,
        IReadOnlyList<ParallelAlignCurvePoint>? backward,
        double step)
    {
        var samples = new List<(double Angle, double Z)>(forward.Count);
        var twoPass = backward is { Count: > 0 };

        foreach (var p1 in forward)
        {
            var value = p1.Pressure;
            if (twoPass)
            {
                var match = backward!.OrderBy(q => Math.Abs(q.Angle - p1.Angle)).First();
                if (Math.Abs(match.Angle - p1.Angle) < Math.Max(step * 0.4, 1e-6))
                {
                    value = (p1.Pressure + match.Pressure) / 2;
                    ParallelAlignLog.Write($"   θ={p1.Angle:0.####}°：正向 {p1.Pressure:0.###} / 反向 {match.Pressure:0.###} / 平均 {value:0.###}");
                }
            }

            samples.Add((p1.Angle, value));
        }

        samples.Sort((x, y) => x.Angle.CompareTo(y.Angle));
        return samples;
    }

    /// <summary>单向扫掠：从 from 按 step 走到 to（含两端），每步停 settleMs 后读一次。</summary>
    public static async Task<(bool Ok, List<ParallelAlignCurvePoint> Points, string Error)> SweepAsync(
        Func<double, CancellationToken, Task<(bool Ok, string Error)>> moveTo,
        Func<CancellationToken, Task<double?>> read,
        double fromAngle,
        double toAngle,
        double step,
        int settleMs,
        CancellationToken ct)
    {
        var points = new List<ParallelAlignCurvePoint>();
        if (step <= 1e-6)
            return (false, points, "扫掠步长必须大于 0");

        var direction = toAngle >= fromAngle ? 1.0 : -1.0;
        var count = (int)Math.Floor(Math.Abs(toAngle - fromAngle) / step + 1e-9);

        for (var k = 0; k <= count; k++)
        {
            ct.ThrowIfCancellationRequested();
            if (MotionHub.IsEmergencyStop)
                return (false, points, "软件急停已生效");

            var angle = fromAngle + direction * k * step;
            var (ok, err) = await moveTo(angle, ct).ConfigureAwait(false);
            if (!ok)
                return (false, points, err);

            await Task.Delay(Math.Clamp(settleMs, 5, 500), ct).ConfigureAwait(false);

            var value = await read(ct).ConfigureAwait(false);
            if (value is null)
                return (false, points, $"θ={angle:0.####}° 时读压力失败");

            points.Add(new ParallelAlignCurvePoint(angle, value.Value));
        }

        return (true, points, "");
    }

    /// <summary>
    /// 快速扫掠版「压力曲线」：几秒钟出一条曲线并转到最低点。
    /// 只用一条 θ 轴（θ轴2 留空）；两轴交替请分别建方案或用逐点模式。
    /// </summary>
    public static async Task<ParallelAlignPlanResult> RunFastCurvePlanAsync(
        ParallelAlignProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "（未命名调平方案）" : profile.Name;
        var outcomes = new List<ParallelAlignAxisOutcome>();

        ParallelAlignPlanResult Fail(string message)
        {
            ParallelAlignLog.Write($"!!! {message}");
            return new ParallelAlignPlanResult(false, message, outcomes.ToList(), 0, watch.ElapsedMilliseconds);
        }

        // ---------------- 参数 ----------------
        var half = Math.Clamp(profile.HalfAngleDegrees, 0.02, Math.Max(0.02, profile.MaxAngleDegrees));
        var step = profile.HasStepDegrees ? profile.StepDegrees : 0.1;
        var settle = Math.Clamp(profile.SweepSettleMs, 5, 500);
        var threshold = profile.CurveThreshold;
        var limit = profile.ForceLimit > 0 ? profile.ForceLimit : double.PositiveInfinity;
        var doublePass = profile.DoublePass;

        if (step <= 1e-6)
            return Fail($"调平方案「{name}」的扫掠步长必须大于 0");
        if (threshold <= 0)
            return Fail($"调平方案「{name}」的「阈值压力」必须大于 0（先压到这股力再锁 Z）");
        if (!double.IsInfinity(limit) && limit <= threshold)
            return Fail($"调平方案「{name}」力上限必须大于阈值压力（否则一压就停）");

        var count = (int)Math.Floor(2 * half / step + 1e-9) + 1;
        if (count > 121)
            return Fail($"调平方案「{name}」按步长 {step:0.####}°、半角 {half:0.##}° 要扫 {count} 点，太多（上限 121）：" +
                        "把半角改小或步长改大");

        // ---------------- 轴 ----------------
        var theta = FindAxis(profile.ThetaAxisName);
        var zAxis = FindAxis(profile.ZAxisName);
        var sensor = SensorHub.Find(profile.SensorName);
        if (theta is null)
            return Fail($"调平方案「{name}」的 θ 轴「{profile.ThetaAxisName}」不在 Motor.ini 中");
        if (zAxis is null)
            return Fail($"调平方案「{name}」的压轴「{profile.ZAxisName}」不在 Motor.ini 中");
        if (sensor is null)
            return Fail($"调平方案「{name}」的压力传感器「{profile.SensorName}」不存在");

        var thetaSpeed = Math.Max(profile.ThetaSpeedPps, 100);
        var approachSpeed = Math.Max(profile.ApproachSpeed, 100);
        var pressSpeed = Math.Max(profile.PressSpeed, 20);
        var clearance = Math.Max(profile.Clearance, 50);
        var dwell = Math.Clamp(profile.DwellMs, 20, 2000);
        var maxTravel = Math.Max(clearance * 10, 2000);
        var deadline = TimeSpan.FromSeconds(Math.Max(profile.TimeoutSeconds, 30));

        // 分辨率/速度预检（复用逐点版的检查）
        if (ParallelAlignOptions.CheckAngularResolution(theta, half, count, out var resInfo, out var backlash, step))
            ParallelAlignLog.Write($"   {resInfo}");
        else
            ParallelAlignLog.Write($"   注意：{resInfo}（步长不足 1 个脉冲，扫出来的角度会落在脉冲格点上）");

        ParallelAlignLog.Write($"=== 快速扫掠（压力曲线）开始：方案「{name}」，θ 轴「{theta.DisplayName}」，" +
                               $"阈值 {threshold:0.###} 锁 Z，扫 ±{half:0.###}°/步长 {step:0.###}°（{count} 点），" +
                               $"停留 {settle}ms，{(doublePass ? "正反两遍取平均" : "单遍")}，力上限 {limit:0.###} ===");

        var swTotal = watch;

        try
        {
            // ---------------- ① 锁 Z：逼近到阈值压力 ----------------
            progress?.Report("快速扫掠：压到阈值压力并锁 Z");

            var (okStart, startAngle) = await MotionHub.Service.ReadPositionAsync(theta.Key).ConfigureAwait(false);
            if (!okStart)
                return Fail("读取 θ 起始坐标失败");

            var (okZ0, z0) = await MotionHub.Service.ReadPositionAsync(zAxis.Key).ConfigureAwait(false);
            if (!okZ0)
                return Fail("读取 Z 坐标失败");

            var standbyZ = z0 - clearance;
            var retract = await MoveAxisPriorityAsync(zAxis.Key, standbyZ, approachSpeed, ct, "Z 退到预备位")
                .ConfigureAwait(false);
            if (!retract.Ok)
                return Fail(retract.Error);
            await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);

            var free = await ReadSensorMedianAsync(sensor, 5, ct).ConfigureAwait(false);
            if (free is null)
                return Fail("读压力失败（退开后）");
            var baseline = free.Value;

            var approachStep = Math.Clamp(Math.Min(clearance / 4, limit > 1e5 ? 100 : limit * 0.5), 5, 100);
            var lockTol = Math.Max(0.15, Math.Min(0.5, threshold * 0.2));

            ParallelAlignLog.Write($"   锁 Z 前：空载 {baseline:0.###}，预备位 Z={standbyZ:0.###}，" +
                                   $"阈值 {threshold:0.###} → 目标绝对读数 {baseline + threshold:0.###}，" +
                                   $"接近步长 {approachStep:0.###}μm、力带 ±{lockTol:0.###}");

            var conv = await ConvergeProbeAsync(
                    async (size, speed, c) =>
                    {
                        for (var attempt = 0; attempt < 5; attempt++)
                        {
                            var mv = await MotionHub.Service.MoveRelativeAsync(zAxis.Key, size, speed, c,
                                blockOnLimit: true, invertDirection: false).ConfigureAwait(false);
                            if (mv.Success)
                                return (true, "");
                            if (!mv.Message.Contains("运动中", StringComparison.Ordinal))
                                return (false, $"Z 压入失败：{mv.Message}");
                            await WaitZStoppedAsync(zAxis.Key, c).ConfigureAwait(false);
                        }

                        return (false, "Z 压入失败：轴一直处于运动状态");
                    },
                    // 目标力、力带、上限全部是相对空载的增量；统一经同一个转换器，
                    // 防止空载非零时把绝对读数误判成超压。
                    RelativeForceReader(c => ReadSensorMedianAsync(sensor, 3, c), baseline),
                    0, threshold, limit, lockTol, approachStep,
                    approachSpeed, pressSpeed, Math.Clamp(dwell / 2, 15, 300), maxTravel, ct)
                .ConfigureAwait(false);

            if (!conv.Ok)
            {
                DumpProbeTrace(conv.Trace);
                return Fail(conv.Error);
            }

            ParallelAlignLog.Write($"   锁 Z：增量 {conv.Delta:0.###}（阈值 {threshold:0.###}±{lockTol:0.###}，" +
                                   $"绝对 {baseline + conv.Delta:0.###}，空载 {baseline:0.###}），" +
                                   $"步数 {conv.Moves}，刚度≈{conv.Stiffness:0.####}kPa/{zAxis.UnitText}，" +
                                   $"耗时 {watch.ElapsedMilliseconds} ms");
            if (!conv.Converged)
                ParallelAlignLog.Write($"   注意：锁 Z 落在力带边缘（{conv.Delta:0.###}），曲线会整体偏一点，可继续");

            // ---------------- ② 扫掠 ----------------
            var from = startAngle - half;
            var to = startAngle + half;

            async Task<(bool Ok, string Error)> MoveThetaAsync(double angle, CancellationToken c)
            {
                var mv = await MoveAxisPriorityAsync(theta.Key, angle, thetaSpeed, c,
                    $"θ 转到 {angle:0.####}°").ConfigureAwait(false);
                if (mv.Ok)
                    return (true, "");

                // 软限位夹住不算失败：夹住后就停在边界读数
                if (mv.Error.Contains("超出软限位", StringComparison.Ordinal))
                    return (true, "");

                return (false, mv.Error);
            }

            async Task<double?> ReadDeltaAsync(CancellationToken c)
            {
                var v = await ReadSensorMedianAsync(sensor, 1, c).ConfigureAwait(false);
                return v is null ? null : v.Value - baseline;
            }

            progress?.Report("快速扫掠：正向扫");

            // 先一步到起点（不算采样）
            var goStart = await MoveThetaAsync(from, ct).ConfigureAwait(false);
            if (!goStart.Ok)
                return Fail(goStart.Error);

            var sweep1 = await SweepAsync(MoveThetaAsync, ReadDeltaAsync, from, to, step, settle, ct)
                .ConfigureAwait(false);
            if (!sweep1.Ok)
                return Fail($"正向扫掠失败：{sweep1.Error}");

            foreach (var p in sweep1.Points)
                ParallelAlignLog.Write($"   θ={p.Angle:0.####}°  压力增量={p.Pressure:0.###}");

            var sweep2 = new List<ParallelAlignCurvePoint>();
            if (doublePass)
            {
                progress?.Report("快速扫掠：反向扫");
                var back = await SweepAsync(MoveThetaAsync, ReadDeltaAsync, to, from, step, settle, ct)
                    .ConfigureAwait(false);
                if (!back.Ok)
                    return Fail($"反向扫掠失败：{back.Error}");

                foreach (var p in back.Points)
                    ParallelAlignLog.Write($"   θ={p.Angle:0.####}°  压力增量={p.Pressure:0.###}（反向）");

                sweep2 = back.Points;
            }

            // ---------------- ③ 两遍平均 + 找最低 ----------------
            var samples = MergeTwoPassSweeps(sweep1.Points, sweep2, step);

            if (samples.Count < 3)
                return Fail($"扫出来的点太少（{samples.Count} 个）：把「扫描半角」加大或步长减小");

            // 按角度排序（正向是升序，反向是降序；平均后按正向顺序即可，这里兜底排一次）
            samples.Sort((x, y) => x.Angle.CompareTo(y.Angle));

            if (samples.Count < 3)
                return Fail($"扫出来的点太少（{samples.Count} 个）：把「扫描半角」加大或步长减小");

            var minIndex = 0;
            for (var i = 1; i < samples.Count; i++)
            {
                if (samples[i].Z < samples[minIndex].Z)
                    minIndex = i;
            }

            var windowStart = Math.Max(0, minIndex - 3);
            var windowEnd = Math.Min(samples.Count - 1, minIndex + 3);
            var window = samples.GetRange(windowStart, windowEnd - windowStart + 1);

            var bestAngle = samples[minIndex].Angle;
            var bestValue = samples[minIndex].Z;
            var isMinimum = true;
            var fitNote = "取最小值点";

            var kind = TryFitExtremum(window, out var fittedAngle, out var fittedValue, out var fittedIsMin,
                out _, 0, 0);
            if (kind == ExtremumKind.Inside && fittedIsMin)
            {
                bestAngle = fittedAngle;
                bestValue = fittedValue;
                fitNote = $"抛物线拟合（±3 点，共 {window.Count} 点）";
            }

            var atEdge = minIndex == 0 || minIndex == samples.Count - 1;
            var range = samples.Max(s => s.Z) - samples.Min(s => s.Z);

            ParallelAlignLog.Write($"   曲线：{samples.Count} 点，θ {samples[0].Angle:0.####}°~{samples[^1].Angle:0.####}°，" +
                                   $"压力 {samples.Min(s => s.Z):0.###}~{samples.Max(s => s.Z):0.###}（变化 {range:0.###}），" +
                                   $"最低在 θ={bestAngle:0.####}°、{bestValue:0.###}（{fitNote}）" +
                                   (atEdge ? "；注意：最低点落在扫描边界，真实最低可能在范围外 —— 加大「扫描半角」" : ""));

            // ---------------- ④ 转到最低点并复核 ----------------
            var moved = !atEdge && Math.Abs(bestAngle - startAngle) > Math.Max(1e-4, backlash / 10);
            var angleAfter = startAngle;
            if (moved)
            {
                var mv = await MoveThetaAsync(bestAngle, ct).ConfigureAwait(false);
                if (!mv.Ok)
                    return Fail(mv.Error);
                angleAfter = bestAngle;
                await Task.Delay(dwell, ct).ConfigureAwait(false);
            }

            var verifyValue = bestValue;
            var verified = await ReadDeltaAsync(ct).ConfigureAwait(false);
            if (verified is not null)
                verifyValue = verified.Value;

            // 发布曲线（界面画图）
            ParallelAlignCurveHub.Publish(new ParallelAlignCurve(
                theta.DisplayName,
                $"{theta.DisplayName} 压力曲线（快速扫掠）",
                threshold,
                samples.Select(s => new ParallelAlignCurvePoint(s.Angle, s.Z)).ToList(),
                bestAngle, bestValue, isMinimum, angleAfter,
                doublePass ? "正反两遍平均" : "单遍"));

            var verdict = atEdge
                ? "最低点在扫描边界，本次不移动（加大「扫描半角」再试）"
                : moved
                    ? $"已转到最低点，复核 {verifyValue:0.###}kPa（曲线值 {bestValue:0.###}）"
                    : "曲线最低点就在起点附近，无需转动";

            var elapsed = watch.ElapsedMilliseconds;
            outcomes.Add(new ParallelAlignAxisOutcome(theta.DisplayName, true,
                startAngle, angleAfter, baseline + bestValue, baseline + verifyValue,
                $"压力曲线 {samples.Min(s => s.Z):0.###}~{samples.Max(s => s.Z):0.###}，最低 θ={bestAngle:0.####}°"));

            var text = $"快速扫掠「{name}」完成：θ {startAngle:0.####}° → {angleAfter:0.####}°，" +
                       $"曲线 {samples.Count} 点/变化 {range:0.###}kPa，{verdict}，{elapsed} ms（锁 Z 用了 {swTotal.ElapsedMilliseconds}ms 统计）";
            ParallelAlignLog.Write($"=== {text} ===");
            return new ParallelAlignPlanResult(true, text, outcomes, 1, elapsed);
        }
        catch (OperationCanceledException)
        {
            ParallelAlignLog.Write($"=== 快速扫掠已取消（{watch.ElapsedMilliseconds} ms） ===");
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(false);

            return new ParallelAlignPlanResult(false, "快速扫掠已取消", outcomes, 1, watch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            ParallelAlignLog.Write($"=== 快速扫掠异常：{ex.GetType().Name} - {ex.Message} ===");
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(false);
            return new ParallelAlignPlanResult(false, $"快速扫掠异常：{ex.GetType().Name} - {ex.Message}",
                outcomes, 1, watch.ElapsedMilliseconds);
        }
    }
}
