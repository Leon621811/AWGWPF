using System.Diagnostics;
using System.IO;
using System.Text;
using AwgWpf.Motion;
using AwgWpf.Motor;

namespace AwgWpf.Coupling;

/// <summary>耦合位置现场日志（Logs\Coupling.log）：记录每次移动的计划、下发结果与等待结果。</summary>
public static class CouplingLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("Coupling");

    /// 耦合位置日志路径。
    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "Coupling.log");

    /// 写一行耦合位置日志。
    public static void Write(string message) => Log.Info(message);
}

/// <summary>
/// 耦合位置执行器：把一行位置里勾选的轴移动到其设定位置。
/// 耦合流程（找光/预耦合/终检等）直接复用这里的实现，保证手动“移动到该位置”和流程一致。
/// <para>
/// 所有会调用控制卡 DLL 的操作都放到线程池执行：驱动/卡无响应时不会把界面线程卡死，
/// 每一步都写入 Logs\Coupling.log，方便现场定位“卡在哪一个轴”。
/// </para>
/// </summary>
public static class CouplingPositionRunner
{
    /// <summary>单轴预计运动时间上限（秒）：超过则视为设定值异常，拒绝下发。</summary>
    private const double MaxEstimatedSeconds = 600;

    /// <summary>
    /// 移动到一个耦合位置：先整体校验（轴存在、软限位、急停、卡就绪），
    /// 全部通过后才下发；任一下发失败会停住本批次已下发的轴并返回原因。
    /// </summary>
    /// <param name="position">目标位置。</param>
    /// <param name="progress">进度回调（界面状态栏用）。</param>
    /// <param name="ct">取消令牌：取消时会停住本批次已下发的轴。</param>
    public static async Task<MotionResult> MoveToAsync(
        CouplingPosition position,
        IProgress<string>? progress = null,
        CancellationToken ct = default)
    {
        if (position is null)
            return MotionResult.Fail("没有选择耦合位置");

        var name = string.IsNullOrWhiteSpace(position.Name) ? "（未命名位置）" : position.Name;
        if (position.IsEmpty)
            return MotionResult.Fail($"位置「{name}」没有配置任何轴");
        if (!MachineOperationCoordinator.TryAcquire($"移动到位置「{name}」", MachineOperationKind.Automation,
                out var operation, out var busyReason))
            return MotionResult.Fail(busyReason);
        using var operationScope = operation!;

        var service = MotionHub.Service;
        if (MotionHub.IsEmergencyStop)
            return MotionResult.Fail("软件急停已生效，请先「急停复位」");
        if (!service.IsReady)
            return MotionResult.Fail("运动控制卡未就绪（模拟模式），未下发定位");

        var total = Stopwatch.StartNew();
        CouplingLog.Write($"=== 移动到「{name}」开始：轴 {position.AxisCount} 个；{position.SpeedSummary}｜程序构建 {AwgWpf.AppInfo.Version} ===");

        try
        {
            // ---- 1) 整体校验 + 读当前值，任何一项不合格都不动 ----
            var plan = new List<(AxisConfig Axis, double Target, double Current, bool Known, bool AtTarget)>();
            var errors = new List<string>();
            var limitNotes = new List<string>();

            foreach (var pair in position.AxisTargets)
            {
                var axis = service.Get(pair.Key);
                if (axis is null)
                {
                    errors.Add($"轴「{pair.Key}」不在 Motor.ini 中");
                    continue;
                }

                if (axis.Channel is < 1 or > MotorConfigValidator.MaxChannel)
                {
                    errors.Add($"轴「{axis.DisplayName}」轴号无效：{axis.Channel}");
                    continue;
                }

                if (axis.Limit.Enabled && (pair.Value < axis.Limit.Min || pair.Value > axis.Limit.Max))
                {
                    errors.Add(
                        $"轴「{axis.DisplayName}」目标 {pair.Value:0.###} 超出软限位 [{axis.Limit.Min:0.###}, {axis.Limit.Max:0.###}]");
                    continue;
                }

                var (known, current) = await Task.Run(() => service.ReadPositionAsync(axis.Key), ct);

                // 预检：把卡状态写进日志，现场能一眼看出是“读位置失败/报警/仍在动/限位”卡在哪
                var moving = await Task.Run(() => service.IsMovingAsync(axis.Key), ct);
                var alarm = await Task.Run(() => service.ReadAlarmAsync(axis.Key), ct);
                var limitState = await Task.Run(() => service.ReadLimitStateAsync(axis.Key), ct);
                CouplingLog.Write(
                    $"预检 {axis.DisplayName}(#{axis.Channel})：" +
                    $"当前={(known ? current.ToString("0.###") : "读取失败")}{axis.UnitText} " +
                    $"目标={pair.Value:0.###}{axis.UnitText} " +
                    $"运动中={Format(moving)} 报警={Format(alarm)} 限位={limitState.Describe()}");

                if (alarm == true)
                {
                    errors.Add($"轴「{axis.DisplayName}」处于报警状态（A-ALM），禁止移动");
                    continue;
                }

                if (moving == true)
                {
                    errors.Add($"轴「{axis.DisplayName}」正在运动中，请等它停下再移动");
                    continue;
                }

                var atTarget = known && axis.ToPulses(Math.Abs(pair.Value - current)) == 0;

                // 限位：只提示，不拦（原工程定点移动不查限位）。
                // 但要记下来，移动结果里告诉现场“哪根轴在限位上”。
                // 方向用「脉冲方向」判断：绝对定位的 delta 与回读值同坐标系，不再按「运动方向」取反。
                if (known && !atTarget)
                {
                    var delta = pair.Value - current;
                    var sign = delta >= 0 ? 1 : -1;
                    if (limitState.BlocksDirection(sign))
                        limitNotes.Add($"{axis.DisplayName}({limitState.Describe()})");
                }

                if (known)
                {
                    var seconds = EstimateSeconds(axis, Math.Abs(pair.Value - current));
                    if (seconds > MaxEstimatedSeconds)
                    {
                        errors.Add(
                            $"轴「{axis.DisplayName}」移动距离异常：{current:0.###} → {pair.Value:0.###}{axis.UnitText}" +
                            $"（约需 {seconds:0} 秒），请检查设定位置");
                        continue;
                    }
                }

                plan.Add((axis, pair.Value, current, known, atTarget));
            }

            if (errors.Count > 0)
            {
                CouplingLog.Write($"校验未通过：{string.Join("；", errors)}");
                return MotionResult.Fail($"{name}：{string.Join("；", errors)}（未下发任何运动）");
            }

            if (plan.Count == 0)
                return MotionResult.Fail($"位置「{name}」没有可移动的轴");

            // ---- 2) 按步序分组下发：同一步的轴同时动，整步停稳后再走下一步 ----
            plan.Sort((a, b) => a.Axis.Channel.CompareTo(b.Axis.Channel));
            var steps = BuildStepPlans(position, plan);

            // ---- 2) 安全：只在「配置指定的耦合位置」先把 Z 轴顶到限位（每根轴单独正/负限位） ----
            if (MotorSafetyHub.ShouldLiftForPosition(name))
            {
                var liftConfig = MotorSafetyHub.Config;
                var liftText = $"安全：移动到「{name}」前先顶 Z（{string.Join("、", liftConfig.LiftAxes
                    .Where(a => a.Enabled && a.AxisName.Length > 0).Select(a => a.Describe()))}）";

                CouplingLog.Write(liftText);
                progress?.Report(liftText);

                MotionResult liftResult;
                try
                {
                    liftResult = await Task.Run(() => service.RaiseZLiftAxesAsync(ct), ct);
                }
                catch (OperationCanceledException)
                {
                    CouplingLog.Write("已取消（顶限位阶段）");
                    return MotionResult.Fail($"移动到「{name}」已取消");
                }

                CouplingLog.Write($"顶限位返回：{(liftResult.Success ? "OK" : "失败")} {liftResult.Message}");
                if (!liftResult.Success)
                    return MotionResult.Fail($"位置「{name}」：先顶 Z 失败 — {liftResult.Message}（未下发横移）");
            }
            else
            {
                CouplingLog.Write($"安全：位置「{name}」不在 Z 顶限位范围内（{MotorSafetyHub.Config.PositionScopeText}）");
            }

            var issued = new List<string>(plan.Count);
            var skipped = new List<string>();
            var multiStep = steps.Count > 1;

            if (multiStep)
                CouplingLog.Write($"分 {steps.Count} 步执行：" +
                                  string.Join(" | ", steps.Select((s, i) =>
                                      $"第{i + 1}步[{string.Join("、", s.Select(p => p.Axis.DisplayName))}]")));

            for (var stepIndex = 0; stepIndex < steps.Count; stepIndex++)
            {
                var stepPlan = steps[stepIndex];
                var stepMove = stepPlan.Where(p => !p.AtTarget).ToList();
                var stepNo = stepIndex + 1;

                if (stepMove.Count == 0)
                {
                    foreach (var item in stepPlan)
                    {
                        skipped.Add(item.Axis.DisplayName);
                        CouplingLog.Write($"{item.Axis.DisplayName}：已在目标 {item.Target:0.###}{item.Axis.UnitText}，跳过");
                    }

                    continue;
                }

                foreach (var (axis, target, current, known, _) in stepMove)
                {
                    if (ct.IsCancellationRequested)
                    {
                        await StopIssuedAsync(issued);
                        CouplingLog.Write("已取消（下发阶段）");
                        return MotionResult.Fail($"移动到「{name}」已取消");
                    }

                    var from = known ? $"{current:0.###}" : "?";
                    progress?.Report(multiStep
                        ? $"第 {stepNo}/{steps.Count} 步：正在移动 {axis.DisplayName}：{from} → {target:0.###}{axis.UnitText}"
                        : $"正在移动 {axis.DisplayName}：{from} → {target:0.###}{axis.UnitText}");

                    // 关键：控制卡调用放到线程池，驱动/卡无响应时界面不会假死
                    var stepWatch = Stopwatch.StartNew();
                    CouplingLog.Write(
                        $"下发{(multiStep ? $" 第{stepNo}步" : "")} {axis.DisplayName}(#{axis.Channel}) {from} → {target:0.###} 开始");

                    MotionResult result;
                    try
                    {
                        var speed = Math.Max(axis.Speeds.MoveHigh, 1000);
                        var profile = position.BuildProfile(axis.Key);
                        // blockOnLimit: false —— 与原工程一致：限位已触发也照常下发，由控制卡 EL 输入保护。
                        // （原工程 frmMain 的“输入端/输出端移动到位置”直接 ConPmove，完全不查限位；
                        //   只有回零/复位时才用 CheckLimit 判断是否需要先退开。）
                        result = await Task.Run(
                            () => service.MoveToAsync(axis.Key, target, speed, ct, blockOnLimit: false, profile: profile), ct);
                    }
                    catch (OperationCanceledException)
                    {
                        await StopIssuedAsync(issued);
                        CouplingLog.Write("已取消（下发等待中）");
                        return MotionResult.Fail($"移动到「{name}」已取消");
                    }

                    CouplingLog.Write(
                        $"下发 {axis.DisplayName} 返回：{(result.Success ? "OK" : "失败")}（{stepWatch.ElapsedMilliseconds} ms）{result.Message}");

                    if (!result.Success)
                    {
                        await StopIssuedAsync(issued);
                        return MotionResult.Fail($"位置「{name}」：{axis.DisplayName} 定位失败 — {result.Message}");
                    }

                    issued.Add(axis.Key);
                }

                // 这一步下发完，等这一步的轴全部停稳才允许下一步
                var expected = EstimateWaitTimeout(stepMove);
                progress?.Report(multiStep
                    ? $"第 {stepNo}/{steps.Count} 步已下发 {stepMove.Count} 个轴，等待停稳（预计 {expected.TotalSeconds:0} 秒内）…"
                    : $"已下发 {stepMove.Count} 个轴，等待运动完成（预计 {expected.TotalSeconds:0} 秒内）…");

                var outcome = await WaitAllStoppedAsync(stepMove, expected, progress, ct);
                CouplingLog.Write(
                    $"第{stepNo}步等待结束：{outcome}，耗时 {total.ElapsedMilliseconds} ms（累计）");

                switch (outcome)
                {
                    case WaitOutcome.Stopped:
                        break;

                    case WaitOutcome.Cancelled:
                        await StopIssuedAsync(issued);
                        CouplingLog.Write("已取消（等待阶段）");
                        return MotionResult.Fail($"移动到「{name}」已取消，已停止本批次轴");

                    case WaitOutcome.Unknown:
                        // 多步时不能瞎猜这一步有没有停稳，否则下一步可能干涉
                        await StopIssuedAsync(issued);
                        return MotionResult.Fail(
                            $"「{name}」第 {stepNo} 步读不到运动状态（卡未响应），已停止并中止后续步骤；" +
                            "请检查控制卡连接后重试");

                    default:
                        // 超时：机器还在走，主动停住，避免无人值守时跑飞
                        await StopIssuedAsync(issued);
                        CouplingLog.Write($"第{stepNo}步等待超时（{expected.TotalSeconds:0}s），已停止本批次轴");
                        return MotionResult.Fail(
                            $"「{name}」第 {stepNo} 步超过预计时间（{expected.TotalSeconds:0} 秒）仍未停稳，已停止这些轴；" +
                            "请检查软限位/硬件限位/报警与设定位置");
                }
            }

            if (issued.Count == 0)
            {
                var skipText = skipped.Count > 0 ? $"（{string.Join("、", skipped)} 已在目标位置）" : "";
                CouplingLog.Write($"全部轴都已在目标位置，无需移动{skipText}");
                return MotionResult.Ok($"「{name}」已在目标位置{skipText}");
            }

            var skipSuffix = skipped.Count > 0 ? $"，{skipped.Count} 个轴已在目标位置" : "";
            var stepSuffix = multiStep ? $"，分 {steps.Count} 步" : "";
            var limitSuffix = limitNotes.Count > 0
                ? $"；注意 {string.Join("、", limitNotes)} 限位已触发，且目标在限位方向上——" +
                  "控制卡会挡住这个方向（这几根轴可能不动），请先把它们反向退开或修正设定位置"
                : "";

            return MotionResult.Ok($"已移动到「{name}」（{issued.Count} 个轴{stepSuffix}{skipSuffix}{limitSuffix}）");
        }
        catch (Exception ex)
        {
            CouplingLog.Write($"异常：{ex.GetType().Name} - {ex.Message}");
            return MotionResult.Fail($"移动到「{name}」异常：{ex.GetType().Name} - {ex.Message}");
        }
        finally
        {
            CouplingLog.Write($"=== 移动到「{name}」结束：{total.ElapsedMilliseconds} ms ===");
        }
    }

    /// <summary>读取指定轴的当前位置（读不到的轴不会出现在结果里）。</summary>
    public static async Task<Dictionary<string, double>> ReadCurrentAsync(IEnumerable<string> axisKeys)
    {
        var result = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var service = MotionHub.Service;
        foreach (var key in axisKeys)
        {
            var (ok, position) = await Task.Run(() => service.ReadPositionAsync(key)).ConfigureAwait(false);
            if (ok)
                result[key] = position;
        }

        return result;
    }

    /// <summary>三态（是 / 否 / 读取失败）显示。</summary>
    private static string Format(bool? value) => value switch
    {
        true => "是",
        false => "否",
        _ => "读取失败"
    };

    /// <summary>
    /// 耦合位置安全执行顺序：**先把该位置里的 Z 轴抬到抬升高度 → 横向/角轴走到位 → 最后把 Z 落到位置值**。
    /// 现场 Z 在低位时横向一走就可能撞件，所以只在执行耦合位置时做这个（点动不干预）。
    /// 返回非空字符串表示做了调整（用于日志/状态栏）。
    /// </summary>
    /// <summary>
    /// 预览「这个耦合位置会按什么顺序执行」（含 Z 先抬起）。不读当前位置、不下发运动，只算步骤，供界面/自检用。
    /// </summary>
    public static IReadOnlyList<string> PlanSafetyOrder(CouplingPosition position)
    {
        if (position is null || position.IsEmpty)
            return Array.Empty<string>();

        var service = MotionHub.Service;
        var plan = new List<(AxisConfig Axis, double Target, double Current, bool Known, bool AtTarget)>();

        foreach (var pair in position.AxisTargets)
        {
            var axis = service.Get(pair.Key);
            if (axis is null)
                continue;

            plan.Add((axis, pair.Value, double.NaN, false, false));
        }

        if (plan.Count == 0)
            return Array.Empty<string>();

        var steps = BuildStepPlans(position, plan);
        var liftNote = MotorSafetyHub.ShouldLiftForPosition(position.Name);

        var result = steps
            .Select((step, i) => $"第{i + 1}步：" + string.Join("、", step.Select(s =>
                $"{s.Axis.DisplayName}→{s.Target:0.###}")))
            .ToList();

        if (liftNote)
            result.Insert(0, "（执行前先把 Z 轴顶到限位：" +
                string.Join("、", MotorSafetyHub.Config.LiftAxes
                    .Where(a => a.Enabled && a.AxisName.Length > 0)
                    .Select(a => a.Describe())) + "）");

        return result;
    }
    /// <summary>按步序把校验后的轴分成若干步（步序小 → 大；步内按轴号）。</summary>
    private static List<List<(AxisConfig Axis, double Target, double Current, bool Known, bool AtTarget)>>
        BuildStepPlans(
            CouplingPosition position,
            List<(AxisConfig Axis, double Target, double Current, bool Known, bool AtTarget)> plan)
        => plan
            .GroupBy(p => position.StepOf(p.Axis.Key))
            .OrderBy(g => g.Key)
            .Select(g => g.OrderBy(p => p.Axis.Channel).ToList())
            .ToList();

    /// <summary>按脉冲/速度估算运动时间（秒），只用于“距离异常”判断与等待超时。</summary>
    private static double EstimateSeconds(AxisConfig axis, double distance)    {
        var pulses = Math.Abs(axis.ToPulses(distance));
        var speed = Math.Max(axis.Speeds.MoveHigh, 1);
        return pulses / speed;
    }

    /// <summary>等待超时 = 最慢那个轴的预计时间 + 10 秒余量，限制在 15~180 秒。</summary>
    private static TimeSpan EstimateWaitTimeout(
        IEnumerable<(AxisConfig Axis, double Target, double Current, bool Known, bool AtTarget)> plan)
    {
        var longest = 0.0;
        foreach (var item in plan)
        {
            if (item.AtTarget || !item.Known)
                continue;

            longest = Math.Max(longest, EstimateSeconds(item.Axis, Math.Abs(item.Target - item.Current)));
        }

        return TimeSpan.FromSeconds(Math.Clamp(longest + 10, 15, 180));
    }

    private enum WaitOutcome
    {
        Stopped,
        Timeout,
        Unknown,
        Cancelled
    }

    /// <summary>等这些轴全部停下：期间每 120ms 轮询一次，每秒回报一次进度。</summary>
    private static async Task<WaitOutcome> WaitAllStoppedAsync(
        IEnumerable<(AxisConfig Axis, double Target, double Current, bool Known, bool AtTarget)> plan,
        TimeSpan timeout,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var axes = plan.Where(p => !p.AtTarget).Select(p => p.Axis).ToList();
        if (axes.Count == 0)
            return WaitOutcome.Stopped;

        var service = MotionHub.Service;
        var watch = Stopwatch.StartNew();
        var lastReport = -1;

        while (watch.Elapsed < timeout)
        {
            if (ct.IsCancellationRequested)
                return WaitOutcome.Cancelled;

            var moving = false;
            foreach (var axis in axes)
            {
                bool? state;
                try
                {
                    state = await Task.Run(() => service.IsMovingAsync(axis.Key), ct);
                }
                catch (OperationCanceledException)
                {
                    return WaitOutcome.Cancelled;
                }

                if (state is null)
                    return WaitOutcome.Unknown; // 状态读不到就别假装等完了
                if (state.Value)
                {
                    moving = true;
                    break;
                }
            }

            if (!moving)
                return WaitOutcome.Stopped;

            var seconds = (int)watch.Elapsed.TotalSeconds;
            if (seconds != lastReport)
            {
                lastReport = seconds;
                progress?.Report($"运动中… {seconds} s（{axes.Count} 个轴）");
            }

            try
            {
                await Task.Delay(120, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return WaitOutcome.Cancelled;
            }
        }

        return WaitOutcome.Timeout;
    }

    /// <summary>下发失败/取消时停住本批次已下发的轴，避免机器停在半路继续走。</summary>
    private static async Task StopIssuedAsync(IReadOnlyList<string> issued)
    {
        if (issued.Count == 0)
            return;

        foreach (var key in issued)
        {
            try
            {
                await Task.Run(() => MotionHub.Service.StopAsync(key, emergency: false));
                CouplingLog.Write($"已停止已下发的轴：{key}");
            }
            catch (Exception ex)
            {
                CouplingLog.Write($"停止 {key} 失败：{ex.GetType().Name} - {ex.Message}");
            }
        }
    }
}
