using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using AwgWpf.Io;
using AwgWpf.Motion;
using AwgWpf.Motor;
using AwgWpf.Sensor;
using AwgWpf.Uv;

namespace AwgWpf.Coupling;

/// <summary>一次压力闭环压胶的结果（流程日志/界面都能看懂）。</summary>
public sealed record PressureLoopReport(
    bool Success,
    string Message,
    double StartPosition,
    double FinalPosition,
    double TargetPressure,
    double FinalPressure,
    int Iterations,
    long ElapsedMs)
{
    /// 构造失败的压力闭环报告。
    public static PressureLoopReport Fail(string message, double start, double target, long elapsedMs)
        => new(false, message, start, double.NaN, target, double.NaN, 0, elapsedMs);
}

/// <summary>
/// 压力闭环压胶执行器：按压力传感器读数逐步逼近目标压力，到位后保压（可选 UV / IO），
/// 再按方案决定是否回退。全程有最大行程、超压、超时三重保护，每一步都写 Logs\PressureLoop.log。
/// <para>
/// 特征：不需要事先知道“1 单位压力 = 多少 μm”，步长按 压力误差 × 增益 自适应
/// （夹在 [最小步长, 最大步长] 内），压力超了就反向往回退一步，所以胶量/工件软硬变化都能收敛。
/// </para>
/// </summary>
public static class PressureLoopRunner
{
    private static readonly TimeSpan MoveTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 执行一次压力闭环。
    /// </summary>
    /// <param name="profile">压胶方案（参数全在里面）。</param>
    /// <param name="progress">进度文字回调（界面状态栏）。</param>
    /// <param name="ct">取消令牌（「停止流程」/急停）。</param>
    /// <param name="readPressure">
    /// 压力读数来源，null = 用传感器设置里的真实传感器；可注入用于离线自测。
    /// </param>
    /// <param name="moveRelative">
    /// 移动动作，null = 用真实运动卡；可注入用于离线自测。距离是**坐标差**（已含方向）。
    /// </param>
    /// <param name="readGap">
    /// 间隙读数来源，null = 用「间隙传感器」实测；可注入用于离线自测。
    /// </param>
    public static async Task<PressureLoopReport> RunAsync(
        PressureLoopProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        Func<CancellationToken, Task<SensorReading>>? readPressure = null,
        Func<double, double, CancellationToken, Task<MotionResult>>? moveRelative = null,
        Func<CancellationToken, Task<SensorReading>>? readGap = null,
        Func<int, double, CancellationToken, Task<MotionResult>>? startContinuous = null,
        Func<bool, CancellationToken, Task<MotionResult>>? stopMotion = null)
    {
        var watch = Stopwatch.StartNew();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "（未命名压胶方案）" : profile.Name;
        if (!MachineOperationCoordinator.TryAcquire("压力闭环压胶", MachineOperationKind.Automation,
                out var operation, out var busyReason))
            return PressureLoopReport.Fail(busyReason, double.NaN, profile.TargetPressure, 0);
        using var operationScope = operation!;

        if (!profile.Enabled)
            return PressureLoopReport.Fail($"压胶方案「{name}」已停用", double.NaN, profile.TargetPressure, 0);

        // ---------- 参数校验 ----------
        if (profile.TargetPressure <= 0)
            return PressureLoopReport.Fail($"压胶方案「{name}」目标压力必须大于 0", double.NaN, profile.TargetPressure, 0);
        if (profile.Tolerance <= 0 || profile.Tolerance >= profile.TargetPressure)
            return PressureLoopReport.Fail($"压胶方案「{name}」允差必须大于 0 且小于目标压力", double.NaN, profile.TargetPressure, 0);
        if (profile.MaxTravel <= 0)
            return PressureLoopReport.Fail($"压胶方案「{name}」最大行程必须大于 0", double.NaN, profile.TargetPressure, 0);
        if (profile.TimeoutSeconds <= 0)
            return PressureLoopReport.Fail($"压胶方案「{name}」超时时间必须大于 0", double.NaN, profile.TargetPressure, 0);

        // ---------- 轴 / 传感器 ----------
        var axis = moveRelative is null ? FindAxis(profile.AxisName) : null;
        if (moveRelative is null && axis is null)
            return PressureLoopReport.Fail($"压胶方案「{name}」的轴「{profile.AxisName}」不在 Motor.ini 中",
                double.NaN, profile.TargetPressure, 0);

        var sensor = readPressure is null ? SensorHub.Find(profile.SensorName) : null;
        if (readPressure is null && sensor is null)
            return PressureLoopReport.Fail(
                $"压胶方案「{name}」的压力传感器「{profile.SensorName}」不存在（请到「传感器设置」里建）",
                double.NaN, profile.TargetPressure, 0);

        var unit = sensor?.Unit ?? "";
        var axisUnit = axis?.UnitText ?? "";

        // 压向：界面方向 → 坐标方向（绝对定位/回读都用坐标，所以要按「运动方向」换算一次）
        var invert = axis?.InvertDirection ?? false;
        var pressCoordSign = (profile.PressPositive ^ invert) ? 1 : -1;

        var readPressureSource = readPressure ?? (c => SensorService.ReadAsync(sensor!, c));

        // 连续靠近用：启动“一直走”的运动 + 缓停（decel_stop，不用 sudden_stop，避免冲击）
        startContinuous ??= (dirUi, speed, _) => MotionHub.Service.StartJogAsync(axis!.Key, dirUi, speed);
        stopMotion ??= (emergency, _) => MotionHub.Service.StopAsync(axis!.Key, emergency);
        moveRelative ??= (distance, speed, c) =>
            MotionHub.Service.MoveRelativeAsync(axis!.Key, distance, speed, c,
                blockOnLimit: true, invertDirection: false, profile: null);

        var sampleMs = Math.Clamp(profile.SampleIntervalMs, 20, 2000);
        var stabilityMs = Math.Clamp(profile.StabilityMs, 0, 10000);
        var minStep = Math.Max(0.001, profile.MinStep);
        var maxStep = Math.Max(minStep, profile.MaxStep);
        var deadline = TimeSpan.FromSeconds(profile.TimeoutSeconds);

        double startPosition = 0;
        var iterations = 0;
        var inBandMs = 0.0;

        // 累计“实际发出去了多少行程”：位置回读不可用时（读失败/模拟测试）也能做最大行程保护
        var commandedTravel = 0.0;

        try
        {
            // ---------- 初始读数 ----------
            var (posOk, startPos) = await ReadPositionAsync(axis, ct).ConfigureAwait(false);
            startPosition = startPos;

            // 读数滤波：传感器末几位跳动大时，多取几个样本取中值（对单点尖峰免疫）
            var filterSamples = Math.Clamp(profile.FilterSamples, 1, 21);
            var sampler = new Sampler(profile, unit, name, readPressureSource, filterSamples, Math.Min(sampleMs, 50));

            // 「间隙闭环」可以没有压力传感器（没有就用间隙传感器直接闭环，力保护失效）；
            // 「压力闭环 / 触零退距」必须有压力传感器。
            var hasPressureSensor = readPressure is not null
                                   || (!string.IsNullOrWhiteSpace(profile.SensorName) && sensor is not null);
            if (!hasPressureSensor && !profile.IsGapControl)
                return PressureLoopReport.Fail(
                    $"压胶方案「{name}」没有可用的压力传感器（{(string.IsNullOrWhiteSpace(profile.SensorName) ? "未填写" : profile.SensorName)}）",
                    startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);

            var baselineValue = 0.0;
            var noiseSigma = 0.0;
            var effectiveThreshold = Math.Max(profile.ContactDelta, 0);

            if (hasPressureSensor)
            {
                var first = await sampler.ReadAsync(ct).ConfigureAwait(false);
                if (first is null)
                    return PressureLoopReport.Fail($"压胶方案「{name}」读不到压力（传感器「{profile.SensorName}」）",
                        startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);

                baselineValue = first.Value;

                // 噪声水平：空载时连采若干个样本；接触阈值至少取「噪声 × 倍数」
                if (profile.ProbeEnabled || profile.NoiseMultiplier > 0)
                {
                    var measure = await sampler.MeasureNoiseAsync(
                        Math.Clamp(Math.Max(5, filterSamples * 2), 5, 31), sampleMs, ct).ConfigureAwait(false);
                    if (measure is not null)
                    {
                        noiseSigma = measure.Value.Sigma;
                        if (profile.NoiseMultiplier > 0)
                            effectiveThreshold = Math.Max(effectiveThreshold, profile.NoiseMultiplier * noiseSigma);
                    }
                }
            }

            PressureLog.Write($"=== 压胶「{name}」开始：{profile.Describe()} ===");
            PressureLog.Write($"控制方式={profile.ControlModeText}；" +
                              $"起点坐标={(posOk ? startPosition.ToString("0.###") : "读取失败")}{axisUnit}，" +
                              (hasPressureSensor
                                  ? $"基线压力={baselineValue:0.###}{unit}（滤波器 {filterSamples} 样本）"
                                  : "无压力传感器（跳过触零探测与力保护）") +
                              $"，压向={profile.DirectionText}（坐标 {(pressCoordSign > 0 ? "+" : "-")}）");

            // 空载读数离 0 太远 = 传感器零点没修正：增量判定不受影响，但读数不能当“压力”看
            if (hasPressureSensor && sensor is not null && !double.IsNaN(baselineValue))
            {
                var spanValue = Math.Abs(sensor.ValueMax - sensor.ValueMin);
                if (spanValue > 1e-9 && Math.Abs(baselineValue) > 0.05 * spanValue)
                {
                    PressureLog.Write($"提示：空载读数={baselineValue:0.###}{unit}，占量程（{sensor.ValueMin:0.###}~{sensor.ValueMax:0.###}）的 " +
                                      $"{Math.Abs(baselineValue) / spanValue * 100:0.#}% —— 零点没修正。增量判定不受影响，" +
                                      "但读数不能直接当压力看，建议到「传感器参数设置」用「零点修正」把空载修成 0。");
                }
            }

            if (hasPressureSensor)
            {
                PressureLog.Write($"噪声 σ≈{noiseSigma:0.####}{unit}；接触阈值={effectiveThreshold:0.####}{unit}" +
                                  $"（配置 {profile.ContactDelta:0.####}" +
                                  (profile.NoiseMultiplier > 0
                                      ? $"，自适应下限 {profile.NoiseMultiplier:0.#}σ={profile.NoiseMultiplier * noiseSigma:0.####}"
                                      : "") + "）" +
                                  (effectiveThreshold > profile.ContactDelta + 1e-12
                                      ? " → 已按噪声抬高（否则噪声自己就会触发“接触”）"
                                      : ""));
            }

            var pressure = hasPressureSensor ? baselineValue : double.NaN;
            var contacted = false;

            // 触零退距：粗步长越过真实接触面的距离（后面要用它精确算回退量）
            var touchOvershoot = 0.0;

            // 保压阶段要接着盯“控制目标”：间隙闭环用这个采样器
            Sampler? holdGapSampler = null;
            var holdGapUnit = axisUnit;

            // ---------- 接触探测：上抬 → 下降 → 判定接触 → 回退 ----------
            if (profile.ProbeEnabled && hasPressureSensor)
            {
                // 1) 先上抬：清掉残余压力/回程间隙，让每次压胶都从同一个“自由状态”开始
                if (profile.LiftDistance > 0)
                {
                    progress?.Report($"上抬 {profile.LiftDistance:0.###}{axisUnit}（清残余应力/回程间隙）");
                    var liftDistance = -pressCoordSign * profile.LiftDistance;
                    var lift = await moveRelative(liftDistance,
                        Math.Max(profile.LiftSpeed, 100), ct).ConfigureAwait(false);
                    if (lift.Success)
                        commandedTravel += liftDistance;
                    if (!lift.Success)
                        return PressureLoopReport.Fail($"压胶「{name}」上抬失败：{lift.Message}",
                            startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                    if (!await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false))
                        return PressureLoopReport.Fail($"压胶「{name}」上抬后等待停稳超时",
                            startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);

                    var settle = Math.Clamp(profile.LiftSettleMs, 0, 5000);
                    if (settle > 0)
                        await Task.Delay(settle, ct).ConfigureAwait(false);

                    var afterLift = await sampler.ReadAsync(ct).ConfigureAwait(false);
                    if (afterLift is not null)
                    {
                        baselineValue = afterLift.Value;
                        pressure = afterLift.Value;
                    }

                    PressureLog.Write($"上抬 {profile.LiftDistance:0.###}{axisUnit} 完成（{profile.LiftSpeed:0} pps），" +
                                      $"停留 {settle} ms，上抬后读数={pressure:0.###}{unit}（作为接触判定的基线）");

                    // 上抬后噪声可能变了，重测一次（上抬后的静止状态最接近“空载”）
                    if (profile.NoiseMultiplier > 0)
                    {
                        var measure2 = await sampler.MeasureNoiseAsync(
                            Math.Clamp(Math.Max(5, filterSamples * 2), 5, 31), sampleMs, ct).ConfigureAwait(false);
                        if (measure2 is not null && measure2.Value.Sigma > noiseSigma)
                        {
                            noiseSigma = measure2.Value.Sigma;
                            effectiveThreshold = Math.Max(profile.ContactDelta, profile.NoiseMultiplier * noiseSigma);
                            PressureLog.Write($"上抬后重测噪声 σ≈{noiseSigma:0.####}{unit}，接触阈值改为 {effectiveThreshold:0.####}{unit}");
                        }
                    }
                }

                // 2) 下降探测：每走一小步停一下看压力增量，超过阈值且连续确认时间都超过 → 判定接触
                var probeStep = profile.ProbeStep > 0 ? profile.ProbeStep : Math.Max(profile.CoarseStep, minStep);
                var probeTravel = 0.0;
                var probeStopwatch = Stopwatch.StartNew();
                var confirmed = false;

                // 记录相邻两步的“压力增量”，触零退距时用来做亚步长插值（把触零点算到 <1 个步长）
                var prevDelta = double.NaN;
                var lastDelta = double.NaN;

                // 2-连续) 连续靠近（两段式）：快走 → 到「阈值×触发比例」缓停 → 慢爬 → 到阈值缓停
                //         · 快进 5000pps + 50ms 采样时一个周期就走 16μm，接触刚度 1kPa/μm 会一次预压到 15kPa+；
                //           第二段用「慢爬速度」把最后一两微米磨过去（预压只剩阈值附近，触零也更稳）；
                //         · 缓停后若仍冲过阈值，先退到阈值以下；最后几十 μm 交给步进 + 触零精探。
                if (profile.ContinuousApproach)
                {
                    // 连续靠近期间必须采得比平时快：一个采样周期走过的距离 = 预压量。
                    // 5000pps(≈325μm/s) + 50ms → 16μm ≈ 16kPa；压到 20ms → 6.5μm ≈ 6kPa。
                    var pollMs = Math.Clamp(sampleMs, 10, 20);
                    var triggerRatio = Math.Clamp(profile.ContinuousTriggerRatio, 0.05, 1.0);
                    // 触发点不能低于噪声水平：否则读数抖一下就把连续靠近停掉
                    var trigger = Math.Max(triggerRatio * effectiveThreshold,
                                           profile.NoiseMultiplier > 0 ? 4 * noiseSigma : 0);
                    // 坐标方向 → 界面方向（StartJogAsync 吃界面方向，内部按 Motor.ini 运动方向再换算）
                    var dirUi = pressCoordSign > 0 ? (invert ? -1 : 1) : (invert ? 1 : -1);
                    var runSpeed = Math.Max(profile.ApproachSpeed, 100);
                    var creepSpeed = Math.Max(profile.CreepSpeed, 0);
                    var perSecond = axis is null ? 0 : runSpeed * axis.PulsePerUnit;    // μm/s，行程保护用

                    // 速度太快时一个采样周期就能跨过接触区（丢步/一步压穿），按“每周期 ≤50μm”限速
                    if (axis is not null && axis.PulsePerUnit > 0)
                    {
                        var maxSpeedForPoll = 50.0 / (axis.PulsePerUnit * (pollMs / 1000.0));
                        if (runSpeed > maxSpeedForPoll)
                        {
                            PressureLog.Write($"连续靠近：快进速度 {runSpeed:0} pps 太快（每 {pollMs} ms 约走 " +
                                              $"{perSecond * pollMs / 1000:0.#}{axisUnit}），限到 {maxSpeedForPoll:0} pps" +
                                              $"（每周期约 50{axisUnit}），避免一步跨过接触点；想更快就减小「采样间隔」");
                            runSpeed = Math.Max(50, maxSpeedForPoll);
                            perSecond = runSpeed * axis.PulsePerUnit;
                        }
                    }

                    var contWatch = Stopwatch.StartNew();
                    var (contStartOk, contStartPos) = await ReadPositionAsync(axis, ct).ConfigureAwait(false);

                    PressureLog.Write($"连续靠近：第一段 {runSpeed:0} pps，每 {pollMs} ms 采一次，" +
                                      $"增量到 {trigger:0.###}{unit}（阈值 {effectiveThreshold:0.###} × {triggerRatio:0.##}）缓停" +
                                      (creepSpeed > 0
                                          ? $"；第二段慢爬 {creepSpeed:0} pps 到阈值 {effectiveThreshold:0.###}{unit} 再缓停"
                                          : "；不走慢爬段"));

                    var startMove = await startContinuous(dirUi, runSpeed, ct).ConfigureAwait(false);
                    if (!startMove.Success)
                        return PressureLoopReport.Fail($"压胶「{name}」连续靠近启动失败：{startMove.Message}",
                            startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);

                    var stage = 1;
                    while (true)
                    {
                        ct.ThrowIfCancellationRequested();
                        ThrowIfEmergency();
                        await Task.Delay(pollMs, ct).ConfigureAwait(false);

                        var rolling = await ReadPressureAsync(readPressureSource, profile, unit, name, ct).ConfigureAwait(false);
                        if (rolling is null)
                            continue;

                        pressure = rolling.Value;

                        if (profile.OverPressure > 0 && pressure >= profile.OverPressure)
                        {
                            await stopMotion(false, ct).ConfigureAwait(false);
                            await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false);
                            return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                                watch, $"连续靠近时超压：{pressure:0.###}{unit} ≥ {profile.OverPressure:0.###}{unit}",
                                backOff: true).ConfigureAwait(false);
                        }

                        if (watch.Elapsed > deadline)
                        {
                            await stopMotion(false, ct).ConfigureAwait(false);
                            await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false);
                            return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                                watch, $"连续靠近超过 {profile.TimeoutSeconds:0.#} 秒仍未接触到" +
                                       $"（读数 {pressure:0.###}{unit}，增量 {pressure - baselineValue:+0.###;-0.###}）",
                                backOff: true).ConfigureAwait(false);
                        }

                        if (perSecond > 0
                            && contWatch.Elapsed.TotalSeconds * perSecond > Math.Max(profile.ProbeMaxTravel, 1))
                        {
                            await stopMotion(false, ct).ConfigureAwait(false);
                            await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false);
                            return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                                watch, $"连续靠近已走约 {contWatch.Elapsed.TotalSeconds * perSecond:0.###}{axisUnit}" +
                                       $"（上限 {profile.ProbeMaxTravel:0.###}）仍没接触到，" +
                                       "请检查上抬距离/接触阈值，或先把轴定位到接近位置", backOff: true).ConfigureAwait(false);
                        }

                        var stageTarget = stage == 1 ? trigger : effectiveThreshold;
                        if (pressure - baselineValue < stageTarget)
                            continue;

                        // 到点：先缓停（decel_stop，比 sudden_stop 冲击小）
                        await stopMotion(false, ct).ConfigureAwait(false);
                        if (!await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false))
                            return PressureLoopReport.Fail($"压胶「{name}」连续靠近后等待停稳超时",
                                startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);

                        var stopSettle = Math.Clamp(profile.StopSettleMs, 0, 3000);
                        if (stopSettle > 0)
                            await Task.Delay(stopSettle, ct).ConfigureAwait(false);

                        var afterStop = await sampler.ReadAsync(ct).ConfigureAwait(false);
                        if (afterStop is not null)
                            pressure = afterStop.Value;

                        if (stage == 1 && creepSpeed > 0 && pressure - baselineValue < effectiveThreshold)
                        {
                            stage = 2;
                            perSecond = axis is null ? 0 : creepSpeed * axis.PulsePerUnit;
                            PressureLog.Write($"连续靠近：第一段缓停（增量 {pressure - baselineValue:+0.###;-0.###}{unit}），" +
                                              $"切慢爬 {creepSpeed:0} pps");

                            var creepStart = await startContinuous(dirUi, creepSpeed, ct).ConfigureAwait(false);
                            if (!creepStart.Success)
                                return PressureLoopReport.Fail($"压胶「{name}」慢爬启动失败：{creepStart.Message}",
                                    startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                            continue;
                        }

                        break;
                    }

                    var (contNowOk, contNowPos) = await ReadPositionAsync(axis, ct).ConfigureAwait(false);
                    if (contStartOk && contNowOk)
                    {
                        var ran = Math.Abs(contNowPos - contStartPos);
                        probeTravel += ran;
                        PressureLog.Write($"连续靠近结束：走了 {ran:0.###}{axisUnit}，用时 {contWatch.ElapsedMilliseconds} ms，" +
                                          $"读数={pressure:0.###}{unit}，增量={pressure - baselineValue:+0.###;-0.###}" +
                                          (stage == 2 ? "（含慢爬段）" : ""));
                    }
                    else
                    {
                        PressureLog.Write($"连续靠近结束（位置回读不可用）：用时 {contWatch.ElapsedMilliseconds} ms，" +
                                          $"读数={pressure:0.###}{unit}，增量={pressure - baselineValue:+0.###;-0.###}" +
                                          (stage == 2 ? "（含慢爬段）" : ""));
                    }

                    // 缓停后若已冲过阈值：退回到阈值以下（步进精探需要在“未接触”侧开始）
                    var clearStep = profile.ClearBackoffStep > 0
                        ? Math.Max(profile.ClearBackoffStep, minStep)
                        : Math.Max(probeStep, minStep);
                    var clearRounds = 0;
                    while (pressure - baselineValue >= effectiveThreshold && clearRounds < 30)
                    {
                        ct.ThrowIfCancellationRequested();
                        ThrowIfEmergency();
                        clearRounds++;

                        var clearDistance = -pressCoordSign * clearStep;
                        var clearMove = await moveRelative(clearDistance,
                            Math.Max(profile.BackoffSpeed, 100), ct).ConfigureAwait(false);
                        if (clearMove.Success)
                            commandedTravel += clearDistance;
                        if (!clearMove.Success)
                            return PressureLoopReport.Fail($"压胶「{name}」连续靠近后回退失败：{clearMove.Message}",
                                startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                        if (!await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false))
                            return PressureLoopReport.Fail($"压胶「{name}」连续靠近回退等待停稳超时",
                                startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                        await Task.Delay(Math.Min(sampleMs, 200), ct).ConfigureAwait(false);

                        var cleared = await sampler.ReadAsync(ct).ConfigureAwait(false);
                        if (cleared is null)
                            break;

                        pressure = cleared.Value;
                    }

                    if (clearRounds > 0)
                        PressureLog.Write($"连续靠近过冲：退回 {clearRounds} 步 × {clearStep:0.###}{axisUnit}，" +
                                          $"回退后增量={pressure - baselineValue:+0.###;-0.###}" +
                                          $"（阈值 {effectiveThreshold:0.###}），转入步进精探");
                }
                while (!confirmed)
                {
                    ct.ThrowIfCancellationRequested();
                    ThrowIfEmergency();

                    if (watch.Elapsed > deadline)
                        return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                            watch, $"探测接触超过 {profile.TimeoutSeconds:0.#} 秒仍未接触到（已走 {probeTravel:0.###}{axisUnit}）")
                            .ConfigureAwait(false);

                    if (probeTravel >= Math.Max(profile.ProbeMaxTravel, probeStep))
                        return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                            watch, $"探测行程已达 {probeTravel:0.###}{axisUnit}（上限 {profile.ProbeMaxTravel:0.###}{axisUnit}）仍没接触到，" +
                                   "请检查上抬距离/接触阈值，或先用「移动到位置」靠近")
                            .ConfigureAwait(false);

                    if (profile.OverPressure > 0 && pressure >= profile.OverPressure)
                        return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                            watch, $"探测期间超压：{pressure:0.###}{unit} ≥ {profile.OverPressure:0.###}{unit}",
                            backOff: true).ConfigureAwait(false);

                    progress?.Report($"探测接触：下降 {probeTravel:0.###}/{profile.ProbeMaxTravel:0.###}{axisUnit}，" +
                                     $"增量 {pressure - baselineValue:+0.###;-0.###} / 阈值 {effectiveThreshold:0.###}{unit}");

                    var down = await moveRelative(pressCoordSign * probeStep,
                        Math.Max(profile.ApproachSpeed, 100), ct).ConfigureAwait(false);
                    probeTravel += probeStep;
                    commandedTravel += pressCoordSign * probeStep;
                    iterations++;

                    if (!down.Success)
                        return PressureLoopReport.Fail($"压胶「{name}」探测下压失败：{down.Message}",
                            startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                    if (!await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false))
                        return PressureLoopReport.Fail($"压胶「{name}」探测后等待停稳超时",
                            startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);

                    await Task.Delay(Math.Min(sampleMs, 300), ct).ConfigureAwait(false);
                    var reading = await sampler.ReadAsync(ct).ConfigureAwait(false);
                    if (reading is null)
                        return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                            watch, $"压胶「{name}」探测中读不到压力（传感器断线？）", backOff: true).ConfigureAwait(false);

                    pressure = reading.Value;
                    var delta = pressure - baselineValue;
                    prevDelta = lastDelta;
                    lastDelta = delta;
                    PressureLog.Write($"探测：走 {probeTravel:0.###}{axisUnit}，读数={pressure:0.###}{unit}，" +
                                      $"增量={delta:+0.###;-0.###}（阈值 {effectiveThreshold:0.###}）");

                    if (delta < effectiveThreshold)
                        continue;

                    // 超过阈值 → 原地连续采样确认（不许一边确认一边继续压）
                    var confirmMs = Math.Clamp(profile.ContactConfirmMs, 0, 5000);
                    if (confirmMs <= 0)
                    {
                        confirmed = true;
                        break;
                    }

                    var confirmWatch = Stopwatch.StartNew();
                    var stayedAbove = true;
                    while (confirmWatch.ElapsedMilliseconds < confirmMs)
                    {
                        ct.ThrowIfCancellationRequested();
                        await Task.Delay(Math.Min(Math.Max(sampleMs, 20), 100), ct).ConfigureAwait(false);
                        var again = await sampler.ReadAsync(ct).ConfigureAwait(false);
                        if (again is null)
                            continue;

                        pressure = again.Value;
                        if (pressure - baselineValue < effectiveThreshold)
                        {
                            stayedAbove = false;
                            break;
                        }
                    }

                    if (stayedAbove)
                        confirmed = true;
                    else
                        PressureLog.Write($"接触确认失败（{confirmMs} ms 内读数掉回阈值以下，读数={pressure:0.###}{unit}），继续探测");
                }

                PressureLog.Write($"判定接触：走 {probeTravel:0.###}{axisUnit}，读数={pressure:0.###}{unit}，" +
                                  $"增量={pressure - baselineValue:+0.###;-0.###}{unit}，探测用时 {probeStopwatch.ElapsedMilliseconds} ms");
                progress?.Report($"已接触（读数 {pressure:0.###}{unit}）");

                // 2b) 触零退距专用：粗步长必然“压过头”一个步长以内，这里退一步再用 1/10 步长精探，
                //     用两点线性插值算出真实触零点（过冲），否则 10 μm 的目标会被几十 μm 的过冲吃掉。
                if (profile.IsTouchRetract)
                {
                    // 精探步长取探测步长的 1/5：步长太小(1/10)时，每步的压差只有 1~2kPa，
                    // 跟噪声(σ 0.2~0.7kPa)一个量级，拟合斜率会飘，触零点误差反而大。
                    var fineStep = Math.Max(minStep, probeStep / 5);
                    var fineSamples = new List<(double Pos, double Delta)>();
                    var backOneStep = -pressCoordSign * probeStep;
                    var backMove = await moveRelative(backOneStep,
                        Math.Max(profile.BackoffSpeed, 100), ct).ConfigureAwait(false);
                    if (backMove.Success)
                        commandedTravel += backOneStep;
                    if (!backMove.Success)
                        return PressureLoopReport.Fail($"压胶「{name}」精探前回退失败：{backMove.Message}",
                            startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                    if (!await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false))
                        return PressureLoopReport.Fail($"压胶「{name}」精探前回退等待停稳超时",
                            startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                    await Task.Delay(Math.Min(sampleMs, 300), ct).ConfigureAwait(false);

                    var refRead = await sampler.ReadAsync(ct).ConfigureAwait(false);
                    var prevD = refRead is null || double.IsNaN(prevDelta)
                        ? (refRead?.Value ?? baselineValue) - baselineValue
                        : prevDelta;

                    // 精探必须在“未接触”侧开始：若退一步后仍在受力（常见于连续靠近冲过头），
                    // 继续退到阈值一半以下，否则拟合会被“已经压住”的样本带偏（实测会少退 4~8μm）。
                    var preClearGuard = 0;
                    while (prevD >= effectiveThreshold * 0.5 && preClearGuard < 12)
                    {
                        preClearGuard++;
                        var preClearDistance = -pressCoordSign * Math.Max(probeStep, minStep);
                        var preClearMove = await moveRelative(preClearDistance,
                            Math.Max(profile.BackoffSpeed, 100), ct).ConfigureAwait(false);
                        if (preClearMove.Success)
                            commandedTravel += preClearDistance;
                        if (!preClearMove.Success)
                            return PressureLoopReport.Fail($"压胶「{name}」精探前回退失败：{preClearMove.Message}",
                                startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                        if (!await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false))
                            return PressureLoopReport.Fail($"压胶「{name}」精探前回退等待停稳超时",
                                startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                        await Task.Delay(Math.Min(sampleMs, 200), ct).ConfigureAwait(false);

                        var preClearRead = await sampler.ReadAsync(ct).ConfigureAwait(false);
                        if (preClearRead is null)
                            break;
                        pressure = preClearRead.Value;
                        prevD = pressure - baselineValue;
                    }

                    if (preClearGuard > 0)
                        PressureLog.Write($"精探前回退 {preClearGuard} 步（到未接触侧），当前增量={prevD:+0.###;-0.###}{unit}");

                    fineSamples.Add((0.0, prevD));      // 精探起点（应当还没接触/刚接触）

                    touchOvershoot = probeStep / 2;      // 兜底：没探到就用半个步长的保守估计
                    var maxSub = 14;
                    var subStep = fineStep;
                    var crossed = false;
                    var risingCount = 0;

                    // 细步逼近：至少要拿到两个“已经在受力”的样本，才能把 ΔP=0 的接触点拟合准。
                    // 只拿一个样本会偏早（接触面有一段“压不出压力”的死区），实测会多退 5~8μm。
                    for (var sub = 1; sub <= maxSub; sub++)
                    {
                        ct.ThrowIfCancellationRequested();
                        ThrowIfEmergency();

                        var subMove = await moveRelative(pressCoordSign * subStep,
                            Math.Max(profile.PressSpeed, 50), ct).ConfigureAwait(false);
                        if (subMove.Success)
                            commandedTravel += pressCoordSign * subStep;
                        if (!subMove.Success)
                            return PressureLoopReport.Fail($"压胶「{name}」精探失败：{subMove.Message}",
                                startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                        if (!await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false))
                            return PressureLoopReport.Fail($"压胶「{name}」精探等待停稳超时",
                                startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                        await Task.Delay(Math.Min(sampleMs, 200), ct).ConfigureAwait(false);

                        var subRead = await sampler.ReadAsync(ct).ConfigureAwait(false);
                        if (subRead is null)
                            continue;

                        pressure = subRead.Value;
                        var d = pressure - baselineValue;
                        fineSamples.Add((sub * subStep, d));

                        var risingBand = effectiveThreshold * 0.5;
                        if (d >= risingBand)
                            risingCount++;
                        if (d >= effectiveThreshold)
                            crossed = true;

                        if (profile.OverPressure > 0 && pressure >= profile.OverPressure)
                            return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                                watch, $"精探时超压：{pressure:0.###}{unit} ≥ {profile.OverPressure:0.###}{unit}",
                                backOff: true).ConfigureAwait(false);

                        // 已越过阈值、并拿到 3 个受力样本 → 够了（2 个样本在噪声大时斜率会偏，触零点差 1~2μm）
                        if (crossed && risingCount >= 3)
                            break;
                    }

                    var crossPos = fineSamples.Count > 0 ? fineSamples.Last().Pos : 0;
                    var rising = fineSamples.Where(s => s.Delta >= effectiveThreshold * 0.5).ToList();
                    if (rising.Count >= 3)
                    {
                        // 用“受力段”样本拟合直线，外推到 ΔP=0 → 真实接触点
                        var mx = rising.Average(s => s.Pos);
                        var my = rising.Average(s => s.Delta);
                        var sxx = rising.Sum(s => (s.Pos - mx) * (s.Pos - mx));
                        var sxy = rising.Sum(s => (s.Pos - mx) * (s.Delta - my));
                        var slopeFit = sxx > 1e-9 ? sxy / sxx : 0.0;
                        var zeroPos = slopeFit > 1e-6
                            ? -((my - slopeFit * mx) / slopeFit)
                            : rising.First().Pos;

                        zeroPos = Math.Clamp(zeroPos, crossPos - 5 * subStep, crossPos);
                        touchOvershoot = Math.Max(0, crossPos - zeroPos);

                        PressureLog.Write($"精探触零：细步长 {subStep:0.###}{axisUnit}，" +
                                          $"受力样本 {rising.Count} 个（增量 {rising.First().Delta:0.###}→{rising.Last().Delta:0.###}{unit}），" +
                                          $"拟合刚度≈{slopeFit:0.####}{unit}/{axisUnit}，" +
                                          $"零压点={zeroPos:0.###}、过冲={touchOvershoot:0.###}{axisUnit}");
                    }
                    else
                    {
                        touchOvershoot = Math.Max(0, crossPos);
                        PressureLog.Write($"精探触零：受力样本不足（{rising.Count} 个），按“整段都过了”保守处理，" +
                                          $"过冲={touchOvershoot:0.###}{axisUnit}（间隙会略偏大）");
                    }
                }
                // 3) 接触后回退：退开一个小间隙，再从这儿开始精压（避免“一接触就压过头”）
                //    触零退距不走这一步：它的回退距离由“目标间隙 + 补偿 + 过冲”精确算出
                if (!profile.IsTouchRetract && profile.BackoffAfterContact > 0)
                {
                    var backDistance = -pressCoordSign * profile.BackoffAfterContact;
                    var back = await moveRelative(backDistance,
                        Math.Max(profile.BackoffSpeed, 100), ct).ConfigureAwait(false);
                    if (back.Success)
                        commandedTravel += backDistance;
                    if (!back.Success)
                        return PressureLoopReport.Fail($"压胶「{name}」接触后回退失败：{back.Message}",
                            startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                    if (!await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false))
                        return PressureLoopReport.Fail($"压胶「{name}」回退后等待停稳超时",
                            startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);

                    var settle = Math.Clamp(profile.LiftSettleMs, 0, 5000);
                    if (settle > 0)
                        await Task.Delay(settle, ct).ConfigureAwait(false);

                    var afterBackoff = await sampler.ReadAsync(ct).ConfigureAwait(false);
                    if (afterBackoff is not null)
                        pressure = afterBackoff.Value;

                    PressureLog.Write($"接触后回退 {profile.BackoffAfterContact:0.###}{axisUnit}" +
                                      $"（{profile.BackoffSpeed:0} pps），回退后读数={pressure:0.###}{unit}，转入精压");
                }

                // 探测已经把“接触”这件事判清楚了，精压阶段直接用细步长
                contacted = true;
                baselineValue = pressure;
            }

            if (profile.IsTouchRetract && !profile.ProbeEnabled)
                return PressureLoopReport.Fail(
                    $"压胶「{name}」是「触零退距」方式，必须先接触探测才能知道“间隙 0”在哪：请勾选「启用接触探测」",
                    startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);

            if (profile.IsTouchRetract)
            {
                // ---------- 触零退距：已经触零（间隙≈0），按编码器精确退回“目标间隙 + 弹性补偿” ----------
                var retract = profile.TargetGap + profile.RetractCompensation + Math.Max(0, touchOvershoot);
                PressureLog.Write($"触零退距：目标间隙={profile.TargetGap:0.###}{axisUnit}，" +
                                  $"弹性补偿={profile.RetractCompensation:+0.###;-0.###}{axisUnit}，" +
                                  $"触零过冲={touchOvershoot:0.###}{axisUnit}，" +
                                  $"实际从“当前压入位置”退回={retract:0.###}{axisUnit}");

                if (Math.Abs(retract) > 1e-6)
                {
                    var backDistance = -pressCoordSign * retract;
                    var retractMove = await moveRelative(backDistance,
                        Math.Max(profile.BackoffSpeed, 100), ct).ConfigureAwait(false);
                    if (retractMove.Success)
                        commandedTravel += backDistance;
                    if (!retractMove.Success)
                        return PressureLoopReport.Fail($"压胶「{name}」退回间隙失败：{retractMove.Message}",
                            startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                    if (!await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false))
                        return PressureLoopReport.Fail($"压胶「{name}」退距后等待停稳超时",
                            startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);

                    var settle = Math.Clamp(profile.LiftSettleMs, 0, 5000);
                    if (settle > 0)
                        await Task.Delay(settle, ct).ConfigureAwait(false);
                }

                // 有间隙传感器就顺手量一下真实间隙（用来标定「弹性补偿」，不用另买量具）
                var verifySensor = readGap is null ? FindGapSensor(profile, name) : null;
                if (verifySensor is not null || readGap is not null)
                {
                    var verify = readGap is not null
                        ? await readGap(ct).ConfigureAwait(false)
                        : await SensorService.ReadAsync(verifySensor!, ct).ConfigureAwait(false);
                    var gapUnit = string.IsNullOrWhiteSpace(verifySensor?.Unit) ? axisUnit : verifySensor!.Unit;
                    PressureLog.Write(verify.Ok
                        ? $"退距后实测间隙={verify.Value:0.###}{gapUnit}（目标 {profile.TargetGap:0.###}{gapUnit}）；" +
                          "偏差若是稳定的一边倒，把它反向填进「弹性补偿」再试一次"
                        : $"退距后读间隙失败：{verify.Error}");
                }

                progress?.Report($"触零退距完成：退 {retract:0.###}{axisUnit}");
            }
            else if (profile.IsGapControl)
            {
                // ---------- 间隙闭环：按间隙传感器读数直接闭环到目标间隙，压力只做力上限 ----------
                var gapSensor = readGap is null ? FindGapSensor(profile, name) : null;
                if (readGap is null && gapSensor is null)
                    return PressureLoopReport.Fail(
                        $"压胶「{name}」没有可用的间隙传感器（方案里填的是「{profile.GapSensorName}」）；" +
                        "请先到「传感器参数设置」里建一个类型=距离/位移的传感器",
                        startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);

                var gapUnit = string.IsNullOrWhiteSpace(gapSensor?.Unit) ? axisUnit : gapSensor!.Unit;
                var gapReader = readGap ?? (c => SensorService.ReadAsync(gapSensor!, c));
                var gapSampler = new Sampler(profile, gapUnit, name, gapReader, filterSamples, Math.Min(sampleMs, 50));
                holdGapSampler = gapSampler;
                holdGapUnit = gapUnit;

                PressureLog.Write($"间隙闭环：目标间隙={profile.TargetGap:0.###}±{profile.GapTolerance:0.###}{gapUnit}，" +
                                  $"传感器=「{(gapSensor?.Name ?? "（自测注入）")}」，步长增益={profile.GapStepGain:0.##}，" +
                                  $"力上限={(profile.OverPressure > 0 ? $"{profile.OverPressure:0.###}{unit}" : "未设（建议设！）")}");

                var inBandGapMs = 0.0;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    ThrowIfEmergency();

                    if (watch.Elapsed > deadline)
                        return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                            watch, $"超过 {profile.TimeoutSeconds:0.#} 秒间隙仍未到 {profile.TargetGap:0.###}{gapUnit}")
                            .ConfigureAwait(false);

                    if (hasPressureSensor && profile.OverPressure > 0 && !double.IsNaN(pressure)
                        && pressure >= profile.OverPressure)
                        return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                            watch, $"间隙闭环期间力超上限：{pressure:0.###}{unit} ≥ {profile.OverPressure:0.###}{unit}",
                            backOff: true).ConfigureAwait(false);

                    var gapLabel = gapSensor?.Name ?? profile.GapSensorName;
                    var gapReading = await gapSampler.ReadAsync(ct).ConfigureAwait(false);
                    if (gapReading is null)
                        return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                            watch, $"读不到间隙（传感器「{gapLabel}」）", backOff: true).ConfigureAwait(false);

                    var gap = gapReading.Value;
                    var gapError = profile.TargetGap - gap;   // >0 = 间隙太小要退开；<0 = 间隙太大要压

                    progress?.Report($"间隙 {gap:0.###}/{profile.TargetGap:0.###}{gapUnit}，" +
                                     $"误差 {gapError:+0.###;-0.###}（第 {iterations} 步）");

                    if (Math.Abs(gapError) <= profile.GapTolerance)
                    {
                        inBandGapMs += sampleMs;
                        if (inBandGapMs >= stabilityMs)
                        {
                            PressureLog.Write($"间隙到位：{gap:0.###}{gapUnit}" +
                                              $"（目标 {profile.TargetGap:0.###}±{profile.GapTolerance:0.###}），" +
                                              $"迭代 {iterations} 次，{watch.ElapsedMilliseconds} ms");
                            break;
                        }

                        await Task.Delay(Math.Min(sampleMs, 500), ct).ConfigureAwait(false);
                        continue;
                    }

                    inBandGapMs = 0;

                    var gapReadTravel = Math.Abs(await ReadTravelAsync(axis, moveRelative, startPosition, ct)
                        .ConfigureAwait(false));
                    var gapTraveled = Math.Max(gapReadTravel, Math.Abs(commandedTravel));
                    if (gapTraveled > profile.MaxTravel)
                        return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                            watch, $"已走 {gapTraveled:0.###}{axisUnit}，超过最大行程 {profile.MaxTravel:0.###}{axisUnit}" +
                                   $" 间隙仍未到 {profile.TargetGap:0.###}{gapUnit}", backOff: true).ConfigureAwait(false);

                    var gapStep = Math.Clamp(Math.Abs(gapError) * profile.GapStepGain, minStep, maxStep);
                    var gapDir = gapError > 0 ? -pressCoordSign : pressCoordSign;
                    var gapSpeed = gapError > 0
                        ? Math.Max(profile.BackoffSpeed, 100)
                        : Math.Max(profile.PressSpeed, 100);

                    var gapMove = await moveRelative(gapDir * gapStep, gapSpeed, ct).ConfigureAwait(false);
                    if (gapMove.Success)
                        commandedTravel += gapDir * gapStep;
                    iterations++;

                    PressureLog.Write($"间隙迭代{iterations}：间隙={gap:0.###}{gapUnit}，误差={gapError:+0.###;-0.###}，" +
                                      $"{(gapDir * pressCoordSign < 0 ? "退" : "压")} {gapStep:0.###}{axisUnit}" +
                                      $"@{gapSpeed:0} pps");

                    if (!gapMove.Success)
                        return PressureLoopReport.Fail($"压胶「{name}」间隙调整失败：{gapMove.Message}",
                            startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
                    if (!await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false))
                        return PressureLoopReport.Fail($"压胶「{name}」间隙调整后等待停稳超时",
                            startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);

                    await Task.Delay(Math.Min(sampleMs, 300), ct).ConfigureAwait(false);

                    // 调完再读一次压力，守住力上限（间隙没到、力先超了就等于要压坏工件了）
                    if (hasPressureSensor)
                    {
                        var afterGapMove = await sampler.ReadAsync(ct).ConfigureAwait(false);
                        if (afterGapMove is not null)
                            pressure = afterGapMove.Value;
                    }
                }
            }
            else
            {

            // ---------- 压力闭环：逼近循环 ----------
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                ThrowIfEmergency();

                if (watch.Elapsed > deadline)
                    return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                        watch, $"超过 {profile.TimeoutSeconds:0.#} 秒仍未到压（压力 {pressure:0.###}{unit}，目标 {profile.TargetPressure:0.###}{unit}）")
                        .ConfigureAwait(false);

                var err = profile.TargetPressure - pressure;

                // 到位判定：连续 stabilityMs 落在允差带内
                // 注意：在带内但还没判稳时**不许再动**（否则会一路压过头，胶层被多压一次），
                // 只等一个采样周期再看读数。
                if (Math.Abs(err) <= profile.Tolerance)
                {
                    inBandMs += sampleMs;
                    if (inBandMs >= stabilityMs)
                    {
                        PressureLog.Write($"到位：压力={pressure:0.###}{unit}（目标 {profile.TargetPressure:0.###}±{profile.Tolerance:0.###}），" +
                                          $"迭代 {iterations} 次，{watch.ElapsedMilliseconds} ms");
                        progress?.Report($"已到压 {pressure:0.###}{unit}，开始保压 {profile.HoldSeconds:0.##} 秒");
                        break;
                    }

                    await Task.Delay(Math.Min(sampleMs, 500), ct).ConfigureAwait(false);
                    var stableReading = await ReadPressureAsync(readPressureSource, profile, unit, name, ct).ConfigureAwait(false);
                    if (stableReading is not null)
                        pressure = stableReading.Value;
                    continue;
                }

                inBandMs = 0;

                // 超压保护
                if (profile.OverPressure > 0 && pressure >= profile.OverPressure)
                {
                    return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                        watch, $"超压保护动作：压力 {pressure:0.###}{unit} 已达到上限 {profile.OverPressure:0.###}{unit}",
                        backOff: true).ConfigureAwait(false);
                }

                // 行程保护：位置回读与指令累计取大的那个（回读失败也不会失去保护）
                var readTravel = Math.Abs(await ReadTravelAsync(axis, moveRelative, startPosition, ct).ConfigureAwait(false));
                var traveled = Math.Max(readTravel, Math.Abs(commandedTravel));
                if (traveled > profile.MaxTravel)
                {
                    return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                        watch, $"已走 {traveled:0.###}{axisUnit}，超过最大行程 {profile.MaxTravel:0.###}{axisUnit} 仍未到压",
                        backOff: true).ConfigureAwait(false);
                }

                // 步长与速度：未接触时用粗步长快进；接触后按误差比例逼近，超压则反向退让
                double step;
                double speed;
                int dir;
                if (!contacted && pressure - baselineValue < effectiveThreshold)
                {
                    step = Math.Max(profile.CoarseStep, minStep);
                    speed = profile.ApproachSpeed;
                    dir = pressCoordSign;
                }
                else
                {
                    contacted = true;
                    step = Math.Clamp(Math.Abs(err) * profile.StepGain, minStep, maxStep);
                    if (err > 0)
                    {
                        speed = profile.PressSpeed;
                        dir = pressCoordSign;
                    }
                    else
                    {
                        step = Math.Max(step, minStep) * 2;      // 退让多退一点，防来回抖
                        speed = profile.BackoffSpeed;
                        dir = -pressCoordSign;
                    }
                }

                var distance = dir * step;
                progress?.Report($"逼近中：压力 {pressure:0.###}/{profile.TargetPressure:0.###}{unit}，" +
                                 $"{(dir * pressCoordSign > 0 ? "压" : "退")} {step:0.###}{axisUnit}（第 {iterations + 1} 步）");

                var move = await moveRelative(distance, speed, ct).ConfigureAwait(false);
                if (move.Success)
                    commandedTravel += distance;
                iterations++;
                if (!move.Success)
                    return PressureLoopReport.Fail($"压胶「{name}」移动失败：{move.Message}",
                        startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);

                if (!await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false))
                    return PressureLoopReport.Fail($"压胶「{name}」移动后等待停稳超时",
                        startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);

                await Task.Delay(Math.Min(sampleMs, 500), ct).ConfigureAwait(false);

                var reading = await ReadPressureAsync(readPressureSource, profile, unit, name, ct).ConfigureAwait(false);
                if (reading is null)
                    return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                        watch, $"压胶「{name}」中途读不到压力（传感器断线？）", backOff: true).ConfigureAwait(false);

                PressureLog.Write($"迭代{iterations}：压力={reading.Value:0.###}{unit}（误差 {profile.TargetPressure - reading.Value:+0.###;-0.###}），" +
                                  $"步={(dir * pressCoordSign > 0 ? "+" : "-")}{step:0.###}{axisUnit}，用时={watch.ElapsedMilliseconds} ms");
                pressure = reading.Value;
            }

            }

            // ---------- 保压 ----------
            await SetOutputsAsync(profile, true).ConfigureAwait(false);
            try
            {
                var holdWatch = Stopwatch.StartNew();
                var hold = TimeSpan.FromSeconds(Math.Max(0, profile.HoldSeconds));
                while (holdWatch.Elapsed < hold)
                {
                    ct.ThrowIfCancellationRequested();
                    ThrowIfEmergency();
                    await Task.Delay(Math.Min(sampleMs, 200), ct).ConfigureAwait(false);

                    var reading = await ReadPressureAsync(readPressureSource, profile, unit, name, ct).ConfigureAwait(false);
                    if (reading is null)
                        continue;

                    pressure = reading.Value;

                    if (profile.OverPressure > 0 && pressure >= profile.OverPressure)
                    {
                        await SetOutputsAsync(profile, false).ConfigureAwait(false);
                        return await AbortAsync(axis, moveRelative, profile, name, pressure, startPosition,
                            watch, $"保压期间超压：{pressure:0.###}{unit} ≥ {profile.OverPressure:0.###}{unit}",
                            backOff: true).ConfigureAwait(false);
                    }

                    // 保压期间盯“控制目标”：压力闭环盯压力，间隙闭环盯间隙，触零退距不再动
                    if (profile.IsGapControl && holdGapSampler is not null)
                    {
                        var holdGap = await holdGapSampler.ReadAsync(ct).ConfigureAwait(false);
                        if (holdGap is null)
                            continue;

                        var gapErr = profile.TargetGap - holdGap.Value;
                        if (Math.Abs(gapErr) > profile.GapTolerance && watch.Elapsed < deadline)
                        {
                            var gapDir = gapErr > 0 ? -pressCoordSign : pressCoordSign;
                            var gapStep = Math.Clamp(Math.Abs(gapErr) * profile.GapStepGain, minStep, maxStep);
                            var gapMove = await moveRelative(gapDir * gapStep,
                                gapErr > 0 ? Math.Max(profile.BackoffSpeed, 100) : Math.Max(profile.PressSpeed, 100), ct)
                                .ConfigureAwait(false);
                            if (gapMove.Success)
                                commandedTravel += gapDir * gapStep;
                            iterations++;

                            PressureLog.Write($"保压间隙微调：间隙={holdGap.Value:0.###}{holdGapUnit}，" +
                                              $"误差={gapErr:+0.###;-0.###}，" +
                                              $"{(gapDir * pressCoordSign < 0 ? "退" : "压")} {gapStep:0.###}{axisUnit}" +
                                              (gapMove.Success ? "" : $"（失败：{gapMove.Message}）"));

                            if (gapMove.Success)
                                await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false);
                        }

                        progress?.Report($"保压中 {holdWatch.Elapsed.TotalSeconds:0.0}/{Math.Max(0, profile.HoldSeconds):0.#} 秒，" +
                                         $"间隙 {holdGap.Value:0.###}{holdGapUnit}，压力 {pressure:0.###}{unit}");
                        continue;
                    }

                    var err = profile.TargetPressure - pressure;

                    // 保压期间压力掉落/偏高就微调一步（胶层蠕变、工件下沉都能兜住）
                    if (profile.IsPressureControl && Math.Abs(err) > profile.Tolerance && watch.Elapsed < deadline)
                    {
                        var dir = err > 0 ? pressCoordSign : -pressCoordSign;
                        var step = Math.Clamp(Math.Abs(err) * profile.StepGain, minStep, maxStep);
                        var move = await moveRelative(dir * step, err > 0 ? profile.PressSpeed : profile.BackoffSpeed, ct)
                            .ConfigureAwait(false);
                        if (move.Success)
                            commandedTravel += dir * step;
                        iterations++;

                        PressureLog.Write($"保压微调：压力={pressure:0.###}{unit}，误差={err:+0.###;-0.###}，" +
                                          $"{(dir * pressCoordSign > 0 ? "压" : "退")} {step:0.###}{axisUnit}" +
                                          (move.Success ? "" : $"（失败：{move.Message}）"));

                        if (move.Success)
                            await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false);
                    }

                    progress?.Report($"保压中 {holdWatch.Elapsed.TotalSeconds:0.0}/{Math.Max(0, profile.HoldSeconds):0.#} 秒，" +
                                     $"压力 {pressure:0.###}{unit}");
                }
            }
            finally
            {
                await SetOutputsAsync(profile, false).ConfigureAwait(false);
            }

            // ---------- 收尾：回退 ----------
            var finalPosition = await ReadTravelAsync(axis, moveRelative, startPosition, ct).ConfigureAwait(false);
            if (profile.ReturnToStart)
            {
                var back = await ReturnToStartAsync(profile, axis, moveRelative, startPosition, pressCoordSign, ct)
                    .ConfigureAwait(false);
                PressureLog.Write(back.Success
                    ? $"回退到起点：{back.Message}"
                    : $"回退失败：{back.Message}");
                finalPosition = startPosition;
            }

            var elapsed = watch.ElapsedMilliseconds;
            var finalGapText = "";
            if (holdGapSampler is not null)
            {
                var lastGap = await holdGapSampler.ReadAsync(CancellationToken.None).ConfigureAwait(false);
                if (lastGap is not null)
                    finalGapText = $"，最终间隙={lastGap.Value:0.###}{holdGapUnit}";
            }

            PressureLog.Write($"=== 压胶「{name}」完成：{iterations} 次迭代，{elapsed} ms，" +
                              $"最终压力={pressure:0.###}{unit}{finalGapText} ===");

            var goalText = profile.IsGapControl
                ? $"间隙 {profile.TargetGap:0.###}±{profile.GapTolerance:0.###}{holdGapUnit}{finalGapText}"
                : profile.IsTouchRetract
                    ? $"触零后退回 {profile.TargetGap:0.###}{axisUnit}"
                    : $"{pressure:0.###}{unit}（目标 {profile.TargetPressure:0.###}±{profile.Tolerance:0.###}）";

            return new PressureLoopReport(true,
                $"压胶「{name}」完成：{goalText}，{iterations} 次调整，{elapsed} ms",
                startPosition, finalPosition, profile.TargetPressure, pressure, iterations, elapsed);
        }
        catch (OperationCanceledException)
        {
            PressureLog.Write($"=== 压胶「{name}」已取消（{watch.ElapsedMilliseconds} ms）===");
            await SafeStopAsync(axis, moveRelative, stopMotion: stopMotion).ConfigureAwait(false);
            return PressureLoopReport.Fail($"压胶「{name}」已取消", startPosition, profile.TargetPressure,
                watch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            PressureLog.Write($"=== 压胶「{name}」异常：{ex.GetType().Name} - {ex.Message} ===");
            await SafeStopAsync(axis, moveRelative, stopMotion: stopMotion).ConfigureAwait(false);
            return PressureLoopReport.Fail($"压胶「{name}」异常：{ex.GetType().Name} - {ex.Message}",
                startPosition, profile.TargetPressure, watch.ElapsedMilliseconds);
        }
    }

    // ---------------- 内部 ----------------

    /// <summary>
    /// 压力采样器：中值滤波（对末几位跳动/单点尖峰免疫）+ 噪声估计。
    /// <para>
    /// 为什么用中值而不是平均：压力传感器偶尔会跳一个离谱的点（接线干扰、AD 抖动），
    /// 平均值会被它带跑；中值只看“中间那个”，只要不是一半以上的样本都跳，就能压下去。
    /// </para>
    /// </summary>
    private sealed class Sampler
    {
        private readonly PressureLoopProfile _profile;
        private readonly string _unit;
        private readonly string _name;
        private readonly Func<CancellationToken, Task<SensorReading>> _read;
        private readonly int _samples;
        private readonly int _gapMs;

        public Sampler(PressureLoopProfile profile, string unit, string name,
            Func<CancellationToken, Task<SensorReading>> read, int samples, int gapMs)
        {
            _profile = profile;
            _unit = unit;
            _name = name;
            _read = read;
            _samples = Math.Clamp(samples, 1, 21);
            _gapMs = Math.Clamp(gapMs, 0, 200);
        }

        /// <summary>读一次（按设定做中值滤波）。</summary>
        public async Task<SensorReading?> ReadAsync(CancellationToken ct)
        {
            if (_samples <= 1)
                return await ReadPressureAsync(_read, _profile, _unit, _name, ct).ConfigureAwait(false);

            var values = new List<double>(_samples);
            SensorReading? last = null;
            for (var i = 0; i < _samples; i++)
            {
                ct.ThrowIfCancellationRequested();
                var reading = await ReadPressureAsync(_read, _profile, _unit, _name, ct).ConfigureAwait(false);
                if (reading is null)
                    return null;

                last = reading;
                values.Add(reading.Value);
                if (i < _samples - 1 && _gapMs > 0)
                    await Task.Delay(_gapMs, ct).ConfigureAwait(false);
            }

            values.Sort();
            var median = values[values.Count / 2];
            return SensorReading.OkValue(median, last!.Voltage, last.Raw, $"{median:0.###}");
        }

        /// <summary>
        /// 测噪声：连采 count 个原始样本，返回平均值与标准差 σ。
        /// 用 σ 判断“读数跳动有多大”，接触阈值至少取 kσ，噪声就不会被误判成接触。
        /// </summary>
        public async Task<(double Mean, double Sigma)?> MeasureNoiseAsync(
            int count, int gapMs, CancellationToken ct)
        {
            var values = new List<double>(count);
            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var reading = await ReadPressureAsync(_read, _profile, _unit, _name, ct).ConfigureAwait(false);
                if (reading is null)
                    return null;

                values.Add(reading.Value);
                if (i < count - 1 && gapMs > 0)
                    await Task.Delay(Math.Min(gapMs, 100), ct).ConfigureAwait(false);
            }

            if (values.Count < 2)
                return (values.FirstOrDefault(), 0);

            // 用 MAD 估噪声（而不是标准差）：标准差被一个离群的尖峰就能抬到十几倍，
            // 导致阈值被抬高、半天探测不到接触；MAD 只看“中间那半个分布”，对尖峰免疫。
            var sorted = values.OrderBy(v => v).ToList();
            var median = sorted[sorted.Count / 2];
            var deviations = values.Select(v => Math.Abs(v - median)).OrderBy(v => v).ToList();
            var mad = deviations[deviations.Count / 2];

            // 1.4826 = 正态分布下 MAD → σ 的换算系数
            var sigma = 1.4826 * mad;

            // 样本太少或读数完全不变时 MAD = 0，退回标准差（此时没有尖峰，标准差也是可信的）
            if (sigma < 1e-12)
            {
                var mean0 = values.Average();
                var variance = values.Sum(v => (v - mean0) * (v - mean0)) / (values.Count - 1);
                sigma = Math.Sqrt(Math.Max(0, variance));
            }

            return (median, sigma);
        }
    }

    private static async Task<PressureLoopReport> AbortAsync(
        AxisConfig? axis,
        Func<double, double, CancellationToken, Task<MotionResult>> moveRelative,
        PressureLoopProfile profile,
        string name,
        double pressure,
        double startPosition,
        Stopwatch watch,
        string reason,
        bool backOff = false,
        Func<bool, CancellationToken, Task<MotionResult>>? stopMotion = null)
    {
        PressureLog.Write($"!!! 压胶「{name}」中止：{reason}");
        // 立即停轴（压胶是“顶住工件”的动作，出现异常必须先卸力，再谈其它）
        await SafeStopAsync(axis, moveRelative, backoff: backOff, stopMotion: stopMotion).ConfigureAwait(false);

        return PressureLoopReport.Fail($"压胶「{name}」中止：{reason}", startPosition, profile.TargetPressure,
            watch.ElapsedMilliseconds);
    }

    private static async Task SafeStopAsync(
        AxisConfig? axis,
        Func<double, double, CancellationToken, Task<MotionResult>>? moveRelative,
        bool backoff = false,
        Func<bool, CancellationToken, Task<MotionResult>>? stopMotion = null)
    {
        try
        {
            if (stopMotion is not null)
            {
                await stopMotion(!backoff, CancellationToken.None).ConfigureAwait(false);
                return;
            }

            // moveRelative 在真实路径下已被赋值为委托，不能把它是否为 null 当作“是否连接真机”的依据。
            // 只要拿到了真实轴对象，就无条件下发停轴；自测注入场景 axis == null，自然不会访问硬件。
            if (axis is not null)
                await MotionHub.Service.StopAsync(axis.Key, emergency: !backoff).ConfigureAwait(false);
        }
        catch
        {
            // 停不下来也不能掩盖原始错误
        }
    }

    private static async Task<MotionResult> ReturnToStartAsync(
        PressureLoopProfile profile,
        AxisConfig? axis,
        Func<double, double, CancellationToken, Task<MotionResult>> moveRelative,
        double startPosition,
        int pressCoordSign,
        CancellationToken ct)
    {
        if (axis is null)
            return MotionResult.Ok("（自测模式，不回退）");

        var (ok, current) = await ReadPositionAsync(axis, ct).ConfigureAwait(false);
        if (!ok)
            return MotionResult.Fail("读取位置失败，无法回退");

        var delta = startPosition - current;
        if (Math.Abs(delta) > 1e-6)
        {
            var move = await moveRelative(delta, Math.Max(profile.BackoffSpeed, 100), ct).ConfigureAwait(false);
            if (!move.Success)
                return move;
            await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false);
        }

        // 回退偏移：再沿压向反方向退开一点，释放胶层应力
        var release = Math.Abs(profile.ReturnOffset);
        if (release > 1e-6)
        {
            var move = await moveRelative(-pressCoordSign * release, Math.Max(profile.BackoffSpeed, 100), ct)
                .ConfigureAwait(false);
            if (!move.Success)
                return move;
            await WaitStoppedAsync(axis, moveRelative, ct).ConfigureAwait(false);
        }

        return MotionResult.Ok($"已回到起点 {startPosition:0.###}");
    }

    private static async Task SetOutputsAsync(PressureLoopProfile profile, bool on)
    {
        if (!string.IsNullOrWhiteSpace(profile.OnTargetIo))
        {
            try
            {
                var result = await IoHub.SetFunctionAsync(profile.OnTargetIo, on).ConfigureAwait(false);
                PressureLog.Write($"IO「{profile.OnTargetIo}」→ {(on ? "通" : "断")}" +
                                  (result.Success ? "" : $"（失败：{result.Message}）"));
            }
            catch (Exception ex)
            {
                PressureLog.Write($"IO「{profile.OnTargetIo}」异常：{ex.Message}");
            }
        }

        if (profile.OnTargetUv)
        {
            try
            {
                var uv = UvMachineHub.Service;
                if (uv.IsConnected)
                {
                    await uv.SetStateAsync(on).ConfigureAwait(false);
                    PressureLog.Write($"UV → {(on ? "点亮" : "熄灭")}");
                }
                else
                {
                    PressureLog.Write("UV 未连接，跳过");
                }
            }
            catch (Exception ex)
            {
                PressureLog.Write($"UV 异常：{ex.Message}");
            }
        }
    }

    private static async Task<SensorReading?> ReadPressureAsync(
        Func<CancellationToken, Task<SensorReading>> read,
        PressureLoopProfile profile,
        string unit,
        string name,
        CancellationToken ct)
    {
        var retries = Math.Clamp(profile.ReadRetries, 1, 10);
        for (var i = 0; i < retries; i++)
        {
            ct.ThrowIfCancellationRequested();
            SensorReading reading;
            try
            {
                reading = await read(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                reading = SensorReading.Fail(ex.Message);
            }

            if (reading.Ok)
                return reading;

            PressureLog.Write($"读取压力失败（第 {i + 1}/{retries} 次）：{reading.Error}");
            if (i < retries - 1)
                await Task.Delay(100, ct).ConfigureAwait(false);
        }

        return null;
    }

    private static async Task<(bool Ok, double Position)> ReadPositionAsync(
        AxisConfig? axis,
        CancellationToken ct)
    {
        if (axis is null)
            return (false, 0);

        try
        {
            return await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return (false, 0);
        }
    }

    /// <summary>读“相对起点的行程”（没有真轴时返回 0，自测模式不校验行程）。</summary>
    private static async Task<double> ReadTravelAsync(
        AxisConfig? axis,
        Func<double, double, CancellationToken, Task<MotionResult>> moveRelative,
        double startPosition,
        CancellationToken ct)
    {
        if (axis is null)
            return 0;

        var (ok, position) = await ReadPositionAsync(axis, ct).ConfigureAwait(false);
        return ok ? position - startPosition : 0;
    }

    private static async Task<bool> WaitStoppedAsync(
        AxisConfig? axis,
        Func<double, double, CancellationToken, Task<MotionResult>> moveRelative,
        CancellationToken ct)
    {
        if (axis is null)
            return true;

        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < MoveTimeout)
        {
            ct.ThrowIfCancellationRequested();
            bool? moving;
            try
            {
                moving = await Task.Run(() => MotionHub.Service.IsMovingAsync(axis.Key), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 状态不可读时 fail-closed：后续调用方会报“等待停稳失败”，而不是继续下一步。
                return false;
            }

            if (moving is false)
                return true;
            if (moving is null)
                return false;

            await Task.Delay(30, ct).ConfigureAwait(false);
        }

        return false;
    }

    private static void ThrowIfEmergency()
    {
        if (MotionHub.IsEmergencyStop)
            throw new InvalidOperationException("软件急停已生效，压胶中止");
    }

    /// <summary>取「间隙传感器」：方案里填的名字能找到就用它（类型建议 距离/位移）。</summary>
    private static SensorConfig? FindGapSensor(PressureLoopProfile profile, string name)
    {
        if (string.IsNullOrWhiteSpace(profile.GapSensorName))
            return null;

        var sensor = SensorHub.Find(profile.GapSensorName);
        if (sensor is null)
        {
            PressureLog.Write($"压胶「{name}」：间隙传感器「{profile.GapSensorName}」不存在");
            return null;
        }

        // 同一个传感器既当压力又当间隙，量出来的“间隙”其实是压力（会写出 238kPa 这种日志）
        if (!string.IsNullOrWhiteSpace(profile.SensorName)
            && (string.Equals(sensor.Key, profile.SensorName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(sensor.Name, profile.SensorName, StringComparison.OrdinalIgnoreCase)))
        {
            PressureLog.Write($"压胶「{name}」：间隙传感器和压力传感器是同一个（{sensor.Name}），" +
                              "无法用来量间隙——请换成类型=距离/位移的传感器（本次不量间隙）");
            return null;
        }

        return sensor;
    }

    private static AxisConfig? FindAxis(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        return MotionHub.Service.Get(text.Trim())
               ?? MotionHub.Axes.FirstOrDefault(a =>
                   string.Equals(a.DisplayName, text.Trim(), StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>压力闭环日志（Logs\PressureLoop.log）。</summary>
public static class PressureLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("PressureLoop");

    /// 压胶日志路径。
    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "PressureLoop.log");

    /// 写一行压胶日志（委托统一 FileLog）。
    public static void Write(string message) => Log.Info(message);
}
