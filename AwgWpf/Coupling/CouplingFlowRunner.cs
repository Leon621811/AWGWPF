using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using AwgWpf.Io;
using AwgWpf.Motion;
using AwgWpf.OpticalSwitch;
using AwgWpf.Sensor;
using AwgWpf.Uv;

namespace AwgWpf.Coupling;

/// <summary>流程执行进度（界面状态栏用）。</summary>
public sealed record FlowProgress(int StepIndex, int StepCount, string Message);

/// <summary>耦合流程执行器：按步骤顺序执行，任一步失败即停止并说明原因。</summary>
public static class CouplingFlowRunner
{
    /// <summary>单轴点位/点动后等停稳的超时。</summary>
    private static readonly TimeSpan AxisMoveTimeout = TimeSpan.FromSeconds(60);

    /// <summary>
    /// 执行一个流程。
    /// </summary>
    /// <param name="flow">要执行的流程。</param>
    /// <param name="confirm">「提示确认」步骤用：返回 false 终止流程；null 视为跳过确认。</param>
    /// <param name="progress">进度回调。</param>
    /// <param name="ct">取消令牌。</param>
    public static async Task<MotionResult> RunAsync(
        CouplingFlow flow,
        Func<string, bool>? confirm = null,
        IProgress<FlowProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (flow is null)
            return MotionResult.Fail("没有选择流程");
        if (flow.IsEmpty)
            return MotionResult.Fail($"流程「{flow.Name}」还没有配置步骤");
        if (!MachineOperationCoordinator.TryAcquire("耦合流程", MachineOperationKind.Automation,
                out var operation, out var busyReason))
            return MotionResult.Fail(busyReason);
        using var operationScope = operation;

        var name = string.IsNullOrWhiteSpace(flow.Name) ? "（未命名流程）" : flow.Name;
        var watch = Stopwatch.StartNew();
        FlowLog.Write($"=== 流程「{name}」开始：{flow.Steps.Count} 步 ===");

        try
        {
            for (var i = 0; i < flow.Steps.Count; i++)
            {
                ct.ThrowIfCancellationRequested();

                if (MotionHub.IsEmergencyStop)
                    return Fail(name, i, "软件急停已生效，请先「急停复位」");

                var step = flow.Steps[i];
                var message = $"第 {i + 1}/{flow.Steps.Count} 步：{step.Describe()}";
                progress?.Report(new FlowProgress(i + 1, flow.Steps.Count, message));
                FlowLog.Write($"--- {message} 开始");
                var stepWatch = Stopwatch.StartNew();

                var result = await ExecuteAsync(step, confirm, ct).ConfigureAwait(false);

                FlowLog.Write($"--- 第 {i + 1} 步 {(result.Success ? "完成" : "失败")}（{stepWatch.ElapsedMilliseconds} ms）" +
                              (result.Success ? "" : $"：{result.Message}"));

                if (!result.Success)
                    return Fail(name, i, result.Message);
            }

            FlowLog.Write($"=== 流程「{name}」完成：{watch.ElapsedMilliseconds} ms ===");
            return MotionResult.Ok($"流程「{name}」执行完成（{flow.Steps.Count} 步）");
        }
        catch (OperationCanceledException)
        {
            FlowLog.Write($"=== 流程「{name}」已取消（{watch.ElapsedMilliseconds} ms）===");
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(false);
            return MotionResult.Fail($"流程「{name}」已取消");
        }
        catch (Exception ex)
        {
            FlowLog.Write($"=== 流程「{name}」异常：{ex.GetType().Name} - {ex.Message} ===");
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(false);
            return MotionResult.Fail($"流程「{name}」异常：{ex.GetType().Name} - {ex.Message}");
        }
    }

    private static MotionResult Fail(string flowName, int stepIndex, string reason)
    {
        FlowLog.Write($"!!! 流程「{flowName}」在第 {stepIndex + 1} 步停止：{reason}");
        return MotionResult.Fail($"流程「{flowName}」第 {stepIndex + 1} 步失败：{reason}");
    }

    /// <summary>
    /// 只执行流程里的**某一步**（主界面右键「单步运行」用）。
    /// 不做前后依赖检查，纯粹“把这一步做一遍”，方便现场调试。
    /// </summary>
    public static async Task<MotionResult> RunStepAsync(
        CouplingFlow flow,
        int index,
        Func<string, bool>? confirm = null,
        CancellationToken ct = default)
    {
        if (flow is null)
            return MotionResult.Fail("没有选择流程");
        if (index < 0 || index >= flow.Steps.Count)
            return MotionResult.Fail($"没有第 {index + 1} 步（该流程共 {flow.Steps.Count} 步）");

        if (MotionHub.IsEmergencyStop)
            return MotionResult.Fail("软件急停已生效，请先「急停复位」");
        if (!MachineOperationCoordinator.TryAcquire("流程单步", MachineOperationKind.Automation,
                out var operation, out var busyReason))
            return MotionResult.Fail(busyReason);
        using var operationScope = operation;

        var step = flow.Steps[index];
        var name = string.IsNullOrWhiteSpace(flow.Name) ? "（未命名流程）" : flow.Name;
        var watch = Stopwatch.StartNew();
        FlowLog.Write($"=== 单步执行「{name}」第 {index + 1}/{flow.Steps.Count} 步：{step.Describe()} ===");

        try
        {
            var result = await ExecuteAsync(step, confirm, ct).ConfigureAwait(false);
            FlowLog.Write($"--- 第 {index + 1} 步 单步 {(result.Success ? "完成" : "失败")}（{watch.ElapsedMilliseconds} ms）" +
                          (result.Success ? "" : $"：{result.Message}"));
            return result.Success
                ? MotionResult.Ok($"第 {index + 1} 步完成：{step.Describe()}（{watch.ElapsedMilliseconds} ms）")
                : MotionResult.Fail($"第 {index + 1} 步失败：{result.Message}");
        }
        catch (OperationCanceledException)
        {
            FlowLog.Write($"=== 单步执行已取消（第 {index + 1} 步） ===");
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(false);
            return MotionResult.Fail("单步执行已取消");
        }
        catch (Exception ex)
        {
            FlowLog.Write($"=== 单步执行异常（第 {index + 1} 步）：{ex.GetType().Name} - {ex.Message} ===");
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(false);
            return MotionResult.Fail($"单步执行异常：{ex.Message}");
        }
    }

    private static async Task<MotionResult> ExecuteAsync(
        CouplingFlowStep step,
        Func<string, bool>? confirm,
        CancellationToken ct)
    {
        switch (step.Kind)
        {
            case FlowActionKind.MoveToPosition:
            {
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return MotionResult.Fail("没有填写位置名");

                var position = CouplingHub.Find(step.Param1);
                if (position is null)
                    return MotionResult.Fail($"耦合位置「{step.Param1}」不存在（请到「耦合位置设置」里建）");

                return await CouplingPositionRunner.MoveToAsync(position, null, ct).ConfigureAwait(false);
            }

            case FlowActionKind.AxisMoveTo:
            {
                var axis = FindAxis(step.Param1);
                if (axis is null)
                    return MotionResult.Fail($"轴「{step.Param1}」不在 Motor.ini 中");
                if (!TryParseDouble(step.Param2, out var target))
                    return MotionResult.Fail($"目标值「{step.Param2}」不是数字");

                var result = await MotionHub.Service.MoveToAsync(
                    axis.Key, target, Math.Max(axis.Speeds.MoveHigh, 1000), ct, blockOnLimit: false)
                    .ConfigureAwait(false);
                if (!result.Success)
                    return result;

                return await WaitAxisStoppedAsync(axis.Key, ct).ConfigureAwait(false)
                    ? MotionResult.Ok($"{axis.DisplayName} → {target:0.###}{axis.UnitText}")
                    : MotionResult.Fail($"{axis.DisplayName} 定位后等待停稳超时");
            }

            case FlowActionKind.AxisJog:
            {
                var axis = FindAxis(step.Param1);
                if (axis is null)
                    return MotionResult.Fail($"轴「{step.Param1}」不在 Motor.ini 中");
                if (!TryParseDouble(step.Param2, out var distance) || Math.Abs(distance) < 1e-9)
                    return MotionResult.Fail($"距离「{step.Param2}」不是有效数字");

                var result = await MotionHub.Service.JogAsync(
                    axis.Key, distance, Math.Max(axis.Speeds.StepHigh, 1000), ct).ConfigureAwait(false);
                if (!result.Success)
                    return result;

                return await WaitAxisStoppedAsync(axis.Key, ct).ConfigureAwait(false)
                    ? MotionResult.Ok($"{axis.DisplayName} 点动 {distance:+0.###;-0.###}{axis.UnitText}")
                    : MotionResult.Fail($"{axis.DisplayName} 点动后等待停稳超时");
            }

            case FlowActionKind.Delay:
            {
                if (!TryParseDouble(step.Param1, out var seconds) || seconds < 0)
                    return MotionResult.Fail($"延时「{step.Param1}」不是有效秒数");

                await Task.Delay(TimeSpan.FromSeconds(Math.Min(seconds, 3600)), ct).ConfigureAwait(false);
                return MotionResult.Ok($"延时 {seconds:0.###} 秒");
            }

            case FlowActionKind.IoOutput:
            {
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return MotionResult.Fail("没有填写 IO 功能名");

                var on = ParseSwitch(step.Param2);
                if (on is null)
                    return MotionResult.Fail($"通/断参数「{step.Param2}」无法识别（请填 通/断）");

                var result = await IoHub.SetFunctionAsync(step.Param1, on.Value).ConfigureAwait(false);
                return result.Success
                    ? MotionResult.Ok($"{step.Param1} → {(on.Value ? "通" : "断")}")
                    : MotionResult.Fail(result.Message);
            }

            case FlowActionKind.Uv:
            {
                var service = UvMachineHub.Service;
                if (!service.IsConnected)
                    return MotionResult.Fail("UV 机未连接（请先到 UV 机设置里连接）");

                var mode = (step.Param1 ?? "").Trim();
                if (mode.Contains("计时") || mode.Contains("亮") && step.Param2.Length > 0)
                {
                    if (!TryParseDouble(step.Param2, out var seconds) || seconds < 1)
                        return MotionResult.Fail($"UV 计时秒数「{step.Param2}」无效");

                    await service.TurnOnForAsync((int)Math.Round(seconds), ct).ConfigureAwait(false);
                    return MotionResult.Ok($"UV 点亮 {seconds:0} 秒");
                }

                if (mode.Contains("熄") || mode.Contains("关"))
                {
                    await service.SetStateAsync(false, ct).ConfigureAwait(false);
                    return MotionResult.Ok("UV 熄灭");
                }

                await service.SetStateAsync(true, ct).ConfigureAwait(false);
                return MotionResult.Ok("UV 点亮");
            }

            case FlowActionKind.BeamSpot:
            {
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return MotionResult.Fail("没有填写找最小光斑的方案名");

                var profile = BeamSpotHub.Find(step.Param1);
                if (profile is null)
                    return MotionResult.Fail($"找最小光斑方案「{step.Param1}」不存在（请到「耦合设置 → 找最小光斑设置」里建）");
                if (!profile.Enabled)
                    return MotionResult.Fail($"找最小光斑方案「{profile.Name}」已停用");

                return await BeamSpotRunner.RunPlanAsync(profile, null, ct).ConfigureAwait(false);
            }

            case FlowActionKind.BeamSpotFind:
            {
                var schemeName = step.Param1?.Trim();
                var profile = string.IsNullOrWhiteSpace(schemeName)
                    ? BeamSpotFindHub.Profiles.FirstOrDefault(p => p.Enabled)
                    : BeamSpotFindHub.Find(schemeName);

                if (profile is null)
                    return MotionResult.Fail($"找最小光斑：找不到方案「{schemeName}」");

                var result = await BeamSpotFindRunner.RunAsync(profile, null, ct).ConfigureAwait(false);

                CouplingLog.Write($"    找最小光斑：{result.Message}");
                foreach (var c in result.Channels)
                    CouplingLog.Write($"      {c.ChannelText}：{c.Detail}");

                if (result.AlignDeltaBefore is not null)
                    CouplingLog.Write($"      首尾对齐：ΔX {result.AlignDeltaBefore:0.###} → {result.AlignDeltaAfter:0.###}μm" +
                                      $"（θZ {result.ThetaZDeltaDeg:+0.####;-0.####}°）");

                return result.Ok
                    ? MotionResult.Ok()
                    : MotionResult.Fail($"找最小光斑失败：{result.Message}");
            }

            case FlowActionKind.BeamSpotXy:
            {
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return MotionResult.Fail("没有填写 XY 找最小光斑方案名");

                var profile = BeamSpotXyHub.Find(step.Param1);
                if (profile is null)
                    return MotionResult.Fail(
                        $"XY轴找最小光斑方案「{step.Param1}」不存在（请到「耦合设置 → XY轴找最小光斑」里建）");
                if (!profile.Enabled)
                    return MotionResult.Fail($"XY轴找最小光斑方案「{profile.Name}」已停用");

                var result = await BeamSpotXyRunner.RunAsync(profile, null, ct).ConfigureAwait(false);
                CouplingLog.Write($"    XY找最小光斑：{result.Message}");
                return result.Ok
                    ? MotionResult.Ok(result.Message)
                    : MotionResult.Fail($"XY轴找最小光斑失败：{result.Message}");
            }

            case FlowActionKind.AutoCouple:
            {
                var schemeName = step.Param1?.Trim();
                var profile = string.IsNullOrWhiteSpace(schemeName)
                    ? AutoCoupleHub.Profiles.FirstOrDefault(p => p.Enabled)
                    : AutoCoupleHub.Find(schemeName);

                if (profile is null)
                    return MotionResult.Fail($"自动耦合：找不到方案「{schemeName}」");

                // 参数2 = 临时覆盖最大轮数（可空）
                if (int.TryParse(step.Param2?.Trim(), out var overrideRounds) && overrideRounds > 0)
                {
                    profile = profile.Clone();
                    profile.MaxRounds = overrideRounds;
                }

                var result = await AutoCoupleRunner.RunAsync(profile, null, ct).ConfigureAwait(false);

                CouplingLog.Write($"    自动耦合：{result.Summary}");
                foreach (var one in result.Steps)
                    CouplingLog.Write($"      {one.Summary}");

                if (!result.Ok)
                    return MotionResult.Fail($"自动耦合失败：{result.Message}");

                return MotionResult.Ok();
            }

            case FlowActionKind.OpticalAngle:
            {
                var schemeName = step.Param1?.Trim();
                var profile = string.IsNullOrWhiteSpace(schemeName)
                    ? OpticalAngleHub.Profiles.FirstOrDefault(p => p.Enabled)
                    : OpticalAngleHub.Find(schemeName);
                if (profile is null)
                    return MotionResult.Fail($"光角度：找不到方案「{schemeName}」");

                var scope = step.Param2?.Trim() ?? "";
                IReadOnlyList<int>? overrideChannels = null;
                if (scope.Contains("首通道") || scope == "首")
                {
                    if (scope.StartsWith('尾') || scope.Contains("尾通道"))
                        overrideChannels = new[] { Math.Clamp(profile.LastChannel, 1, 4) };
                    else
                        overrideChannels = new[] { Math.Clamp(profile.FirstChannel, 1, 4) };
                }
                else if (scope.Contains("尾"))
                {
                    overrideChannels = new[] { Math.Clamp(profile.LastChannel, 1, 4) };
                }

                var result = await OpticalAngleRunner.RunAsync(profile, null, ct, null, overrideChannels)
                    .ConfigureAwait(false);

                CouplingLog.Write($"    光角度：{result.Message}");
                if (result.Ok)
                    CouplingLog.Write($"    光角度结果：{result.Summary}");

                if (!result.Ok)
                    return MotionResult.Fail($"光角度计算失败：{result.Message}");

                // 首尾角度差超差可中止（Param3 填允许角度差，空则用方案里的）
                var tolerance = profile.AngleToleranceDeg;
                if (double.TryParse(step.Param3?.Trim(), out var overrideTol))
                    tolerance = overrideTol;

                if (tolerance > 0 && result.Channels.Count >= 2)
                {
                    var bad = Math.Abs(result.DeltaAngleX) > tolerance || Math.Abs(result.DeltaAngleY) > tolerance;
                    CouplingLog.Write($"    首尾角度差：X {result.DeltaAngleX:+0.####;-0.####}° / Y {result.DeltaAngleY:+0.####;-0.####}°" +
                                      $"（允许 {tolerance:0.####}° → {(bad ? "超差" : "合格")}）");
                    if (bad)
                        return MotionResult.Fail($"光角度首尾差超差（X {result.DeltaAngleX:+0.####}° / Y {result.DeltaAngleY:+0.####}°，允许 {tolerance:0.####}°）");
                }

                return MotionResult.Ok();
            }

            case FlowActionKind.Gripper:
            {
                var action = GripperRunner.ParseAction(step.Param1);
                if (action is null)
                    return MotionResult.Fail($"电爪动作「{step.Param1}」无法识别（请填 夹持 / 松开 / 使能复位 / 回零）");

                return await GripperRunner.RunAsync(GripperHub.Profile, action.Value, ct).ConfigureAwait(false);
            }

            case FlowActionKind.OpticalSwitch:
            {
                if (!int.TryParse(step.Param1, out var channel) || channel < 1)
                    return MotionResult.Fail($"光开关通道「{step.Param1}」无效");

                if (!OpticalSwitchHub.Service.IsConnected)
                    return MotionResult.Fail("光开关未连接（请先到光开关设置里连接）");

                await OpticalSwitchHub.Service.SwitchChannelAsync(channel, ct).ConfigureAwait(false);
                return MotionResult.Ok($"光开关 → 通道 {channel}");
            }

            case FlowActionKind.Home:
            {
                var axis = FindAxis(step.Param1);
                if (axis is null)
                    return MotionResult.Fail($"轴「{step.Param1}」不在 Motor.ini 中");

                return await MotionHub.Service.HomeAsync(axis.Key, ct).ConfigureAwait(false);
            }

            case FlowActionKind.Prompt:
            {
                var text = string.IsNullOrWhiteSpace(step.Param1) ? "继续执行下一步？" : step.Param1;
                if (confirm is null)
                {
                    FlowLog.Write($"提示（无人确认，自动继续）：{text}");
                    return MotionResult.Ok("提示已跳过");
                }

                return confirm(text)
                    ? MotionResult.Ok("已确认")
                    : MotionResult.Fail($"操作员取消：{text}");
            }

            case FlowActionKind.PressureLoop:
            {
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return MotionResult.Fail("没有选压胶方案名");

                var profile = PressureLoopHub.Find(step.Param1);
                if (profile is null)
                    return MotionResult.Fail(
                        $"压胶方案「{step.Param1}」不存在（请到 耦合设置 → 压胶方案设置 里新建）");
                if (!profile.Enabled)
                    return MotionResult.Fail($"压胶方案「{step.Param1}」已停用");

                // 流程里可以临时覆盖目标值 / 保压秒，方便同一个方案跑不同产品
                var run = profile.Clone();
                run.ApplyOverrides(step.Param2, step.Param3);

                var report = await PressureLoopRunner.RunAsync(run, null, ct).ConfigureAwait(false);
                return report.Success
                    ? MotionResult.Ok(report.Message)
                    : MotionResult.Fail(report.Message);
            }

            case FlowActionKind.ParallelAlign:
            {
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return MotionResult.Fail("没有选调平方案名（耦合设置 → 调平方案设置）");

                // 优先用「调平方案」；找不到时兼容旧写法（填的是压胶方案名），并用它的参数临时组一个调平方案
                var alignProfile = ParallelAlignHub.Find(step.Param1);
                var legacyNote = "";
                if (alignProfile is null)
                {
                    var pressProfile = PressureLoopHub.Find(step.Param1);
                    if (pressProfile is null)
                        return MotionResult.Fail(
                            $"调平方案「{step.Param1}」不存在（请到 耦合设置 → 调平方案设置 里建）");

                    alignProfile = new ParallelAlignProfile
                    {
                        Name = $"{pressProfile.Name}（临时调平）",
                        SensorName = pressProfile.SensorName,
                        ZAxisName = pressProfile.AxisName,
                        ThetaAxisName = step.Param2?.Trim() ?? "",
                        ThetaAxis2Name = "",
                        Rounds = 1,
                        TargetForce = pressProfile.TargetPressure,
                        ForceLimit = pressProfile.OverPressure > 0 ? pressProfile.OverPressure : 0,
                        HalfAngleDegrees = TryParseDouble(step.Param3, out var legacyAngle) && legacyAngle > 0
                            ? legacyAngle
                            : 1.5,
                        ApproachSpeed = pressProfile.ApproachSpeed,
                        PressSpeed = pressProfile.PressSpeed,
                        BackoffSpeed = pressProfile.BackoffSpeed,
                        Clearance = 100,
                        DwellMs = Math.Clamp(pressProfile.StopSettleMs, 50, 2000),
                        TimeoutSeconds = Math.Clamp(pressProfile.TimeoutSeconds * 3, 30, 3600)
                    };
                    legacyNote = $"（参数1 是压胶方案「{step.Param1}」，已按旧写法临时生成调平方案；" +
                                 "建议改用「调平方案设置」里配好的方案）";
                }

                var runProfile = alignProfile.Clone();

                // 几何类（四点 / 间隙三点）不扫 θ，参数2/3 对它没有意义 —— 忽略，免得把方案改坏
                if (!runProfile.IsGeometric)
                {
                    // 参数2：临时只调这一根 θ 轴（覆盖方案里的轴）
                    if (!string.IsNullOrWhiteSpace(step.Param2))
                    {
                        runProfile.ThetaAxisName = step.Param2.Trim();
                        runProfile.ThetaAxis2Name = "";
                    }

                    // 参数3：临时覆盖扫描半角
                    if (TryParseDouble(step.Param3, out var halfOverride) && halfOverride > 0)
                        runProfile.HalfAngleDegrees = halfOverride;
                }

                if (!string.IsNullOrWhiteSpace(legacyNote))
                    FlowLog.Write($"调平行{legacyNote}");
                if (!string.IsNullOrWhiteSpace(runProfile.Note))
                    FlowLog.Write($"调平方案提示：{runProfile.Note}");

                var progress = new Progress<string>(m => FlowLog.Write($"调平行：{m}"));
                var planResult = await ParallelAlignRunner.RunPlanAsync(runProfile, progress, ct).ConfigureAwait(false);
                return planResult.Success
                    ? MotionResult.Ok(planResult.Message)
                    : MotionResult.Fail(planResult.Message);
            }

            case FlowActionKind.WaitSensor:
            {
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return MotionResult.Fail("没有选传感器名");

                var sensor = SensorHub.Find(step.Param1);
                if (sensor is null)
                    return MotionResult.Fail(
                        $"传感器「{step.Param1}」不存在（请到 参数设置 → 传感器参数设置 里新建）");

                if (!SensorCondition.TryParse(step.Param2, out var condition, out var conditionError))
                    return MotionResult.Fail(conditionError);

                var timeoutSeconds = TryParseDouble(step.Param3, out var seconds) && seconds > 0 ? seconds : 300;
                var timeout = TimeSpan.FromSeconds(Math.Min(timeoutSeconds, 86400));
                var watch = Stopwatch.StartNew();
                SensorReading last = SensorReading.Fail("还没有读到");

                while (watch.Elapsed < timeout)
                {
                    ct.ThrowIfCancellationRequested();
                    if (MotionHub.IsEmergencyStop)
                        return MotionResult.Fail("软件急停已生效，请先「急停复位」");

                    last = await SensorService.ReadAsync(sensor, ct).ConfigureAwait(false);
                    if (last.Ok && condition.IsSatisfied(last.Value))
                        return MotionResult.Ok(
                            $"{sensor.Name} = {last.Text}（满足 {condition.Describe(sensor.Unit)}）");

                    await Task.Delay(100, ct).ConfigureAwait(false);
                }

                return MotionResult.Fail(last.Ok
                    ? $"{sensor.Name} 等了 {timeoutSeconds:0.#} 秒仍是 {last.Text}，" +
                      $"未满足 {condition.Describe(sensor.Unit)}"
                    : $"{sensor.Name} 读取失败：{last.Error}");
            }

            default:
                return MotionResult.Fail($"未实现的动作：{step.Kind}");
        }
    }

    private static Motor.AxisConfig? FindAxis(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        return MotionHub.Service.Get(text.Trim())
               ?? MotionHub.Axes.FirstOrDefault(a =>
                   string.Equals(a.DisplayName, text.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<bool> WaitAxisStoppedAsync(string axisKey, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < AxisMoveTimeout)
        {
            ct.ThrowIfCancellationRequested();
            var moving = await Task.Run(() => MotionHub.Service.IsMovingAsync(axisKey), ct).ConfigureAwait(false);
            if (moving is null)
                return false;  // 状态不可读时 fail-closed，禁止继续下一步
            if (!moving.Value)
                return true;

            await Task.Delay(100, ct).ConfigureAwait(false);
        }

        return false;
    }

    private static bool? ParseSwitch(string? text)
    {
        var value = (text ?? "").Trim().ToLowerInvariant();
        if (value is "通" or "开" or "on" or "1" or "true" or "是" or "打开")
            return true;
        if (value is "断" or "关" or "off" or "0" or "false" or "否" or "关闭")
            return false;
        return null;
    }

    private static bool TryParseDouble(string? text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
           || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}

/// <summary>耦合流程日志（Logs\CouplingFlow.log）：每步的开始/结果/耗时，排查“卡在第几步”。</summary>
public static class FlowLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("CouplingFlow");

    /// 耦合流程日志路径。
    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "CouplingFlow.log");

    /// 写一行耦合流程日志（委托统一 FileLog）。
    public static void Write(string message) => Log.Info(message);
}
