using AwgWpf.Motor;

namespace AwgWpf.Motion;

/// <summary>
/// 轴运动服务实现。
/// 关键约束：
///  1) 所有 DLL 调用走同一把信号量 → 厂商库非线程安全；
///  2) 速度与移动在同一临界区内下发 → 杜绝"速度被别的流程覆盖"；
///  3) 移动前统一校验 就绪/已标定/报警/硬件限位（按方向）/软限位；
///  4) 对外只用工程单位（μm / 度），脉冲换算与方向取反在此收口。
///  5) 硬件限位只拦“继续压向限位”的方向，反向放行，轴被限位卡住时仍可点动脱离；
///     正负限位同时有效（check_limit=2）按原工程约定不拦截，交控制卡 EL 输入做方向保护。
/// </summary>
public sealed class AxisMotionService : IAxisMotionService
{
    private readonly SemaphoreSlim _gate = NativeCardGate.Semaphore;

    /// <summary>
    /// 运动指令排队上限：卡/驱动偶尔会卡在某个调用里不返回，若用无限等待，
    /// 之后的点动/回零/定位会全部“排队等到天荒地老”（表现就是界面显示在动、机器不动）。
    /// 超时就明确报错，让操作员知道是“上一条指令没结束”。
    /// </summary>
    private static readonly TimeSpan GateTimeout = TimeSpan.FromSeconds(5);
    private readonly Func<bool> _isReady;
    private volatile IReadOnlyList<AxisConfig> _axes = Array.Empty<AxisConfig>();

    /// <summary>正在回零的轴（防止同一轴重复回零）。</summary>
    private readonly HashSet<string> _homingAxes = new(StringComparer.Ordinal);

    /// <summary>回零最长时间（单轴/单方向），超时会紧急停止并报错。</summary>
    private static readonly TimeSpan HomingTimeout = TimeSpan.FromSeconds(60);

    /// <summary>原点回零单方向搜索时间；没找到就反向再找一次（碰到限位会提前结束）。</summary>
    private static readonly TimeSpan OriginSearchTimeout = TimeSpan.FromSeconds(60);

    /// <summary>已压住限位时反向退开的最长时间。</summary>
    private static readonly TimeSpan HomingBackOffTimeout = TimeSpan.FromSeconds(10);

    /// 构造轴运动服务：isReady 用于判断运动卡是否就绪。
    public AxisMotionService(Func<bool>? isReady = null) => _isReady = isReady ?? (() => true);

    /// 运动卡是否就绪。
    public bool IsReady => _isReady();

    /// 当前已配置的轴列表（只读）。
    public IReadOnlyList<AxisConfig> Axes => _axes;

    /// <summary>连续点动（按下箭头时调用）：常速 JOG，松开由 StopAsync 缓停。</summary>
    public async Task<MotionResult> StartJogAsync(string key, int direction, double? speed = null)
    {
        if (!MachineOperationCoordinator.IsMotionAllowed(out var busyReason))
            return MotionResult.Fail(busyReason);

        var axis = Get(key);
        if (axis is null)
            return MotionResult.Fail($"未找到轴：{key}");

        // Z 轴安全：连续点动也要先把 Z 抬到安全位置

        // sign 是真正下发给控制卡的脉冲方向（界面方向 XOR 运动方向取反）
        var sign = (direction >= 0) ^ axis.InvertDirection ? 1 : -1;
        // 逻辑限位（互锁）：例如“相机不在上点胶位时不允许该轴动作”
        var interlock = await AxisInterlockGuard.CheckAxisMoveAsync(axis.Key);
        if (!interlock.Allowed)
            return MotionResult.Fail(interlock.Reason);

        // 连续点动同样要过 报警 / 硬件限位（按方向）/ 运动中 / 软限位 前置检查
        var pre = Precheck(axis, sign, distance: null, out var limitState, blockOnLimit: true);
        if (!pre.Success)
            return pre;

        var sp = speed is > 0 ? speed.Value : axis.Speeds.HomeLow;

        var result = await RunAsync($"连续点动 {axis.DisplayName}", default, () =>
        {
            LtMcAxis.set_maxspeed(axis.Channel, Math.Max(sp, 10));
            var rcSpeed = LtMcAxis.set_conspeed(axis.Channel, sp);
            var rcMove = LtMcAxis.con_vmove(axis.Channel, sign);
            return (rcSpeed, rcMove, $"速度={sp:0.#}，方向={sign}");
        });

        return WithLimitWarning(result, limitState);
    }

    /// 载入轴配置（由 MotionHub 在初始化时调用）。
    public void LoadAxes(IReadOnlyList<AxisConfig> axes)
    {
        var snapshot = axes.ToArray();
        _axes = snapshot;
    }

    /// 按逻辑轴 Key 取配置，找不到返回 null。
    public AxisConfig? Get(string key)
        => _axes.FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.Ordinal));

    /// 按物理通道号取轴配置。
    public AxisConfig? AxisAt(int channel) => _axes.FirstOrDefault(a => a.Channel == channel);

    /// <summary>
    /// 宽容查找轴：Motor.ini 的段名（Key）优先，其次显示名（例如界面上的「输入Z」），
    /// 再忽略大小写/首尾空格。界面上选的是显示名，配置里可能存的是任一形式，统一走这里。
    /// </summary>
    public AxisConfig? FindAxis(string? nameOrDisplay)
    {
        if (string.IsNullOrWhiteSpace(nameOrDisplay))
            return null;

        var name = nameOrDisplay.Trim();

        // 统一按「系统配置的显示名」匹配（输入Z / 输出Z / 输入X …）。
        // 段名（Input Z 之类）是旧叫法，只作为兼容兜底，不再对外使用。
        // 比较时忽略首尾空格、大小写，以及名字里所有空格（InputZ == Input Z）。
        static string Norm(string? s)
            => string.IsNullOrWhiteSpace(s)
                ? ""
                : new string(s.Where(ch => !char.IsWhiteSpace(ch)).ToArray()).ToUpperInvariant();

        var norm = Norm(name);

        return _axes.FirstOrDefault(a => Norm(a.DisplayName) == norm)
            ?? _axes.FirstOrDefault(a => Norm(a.Key) == norm);
    }

    /// 相对点动指定距离后停止。
    public Task<MotionResult> JogAsync(string key, double distance, double? speed = null, CancellationToken ct = default)
        => MoveRelativeAsync(key, distance, speed ?? Get(key)?.Speeds.StepHigh ?? 1000, ct);

    /// <summary>
    /// 相对移动。
    /// </summary>
    /// <param name="blockOnLimit">
    /// true（点动默认）：往已触发限位的方向直接拒绝，避免手点动把轴压在限位上；
    /// false（耦合位置/定点定位）：与原工程一致——限位只做提示，指令照常下发，由控制卡 EL 输入做保护。
    /// 原工程 frmMain 的“输入端/输出端移动到位置”就是直接 ConPmove，完全不查限位。
    /// </param>
    /// <param name="invertDirection">
    /// true（点动默认）：distance 是界面方向，按 Motor.ini「运动方向」取反成脉冲方向（原工程点动按钮就是这样）；
    /// false（绝对定位）：distance 是“目标 - 当前回读值”的工程单位差，回读值本身就是脉冲换算来的，
    /// 所以不能再按「运动方向」取反，否则定向往反方向走（会被限位挡住，表现就是“轴不动”）。
    /// </param>
    // ---------------- Z 轴抬升（只在执行指定耦合位置之前触发） ----------------

    /// <summary>防递归：抬 Z 自身也会走运动接口。</summary>
    private static int _zGuardDepth;

    /// <summary>
    /// 抬起所有启用的 Z 轴到各自的限位方向（每根轴单独正/负限位）。
    /// 只应由「执行耦合位置」按位置名单调用（马达设置 → 安全设置 里配作用范围）。
    /// </summary>
    public async Task<MotionResult> RaiseZLiftAxesAsync(CancellationToken ct = default)
    {
        var config = MotorSafetyHub.Config;
        if (!config.ZLiftEnabled)
            return MotionResult.Ok();

        var settings = config.LiftAxes
            .Where(a => a.Enabled && !string.IsNullOrWhiteSpace(a.AxisName))
            .ToList();

        if (settings.Count == 0)
            return MotionResult.Ok();

        Interlocked.Increment(ref _zGuardDepth);
        try
        {
            foreach (var setting in settings)
            {
                var axis = FindAxis(setting.AxisName);
                if (axis is null)
                {
                    var available = string.Join("、", _axes.Select(a => a.DisplayName).Take(12));
                    return MotionResult.Fail(
                        $"找不到 Z 轴「{setting.AxisName}」{Environment.NewLine}" +
                        $"系统里的轴：{available}{Environment.NewLine}" +
                        "请到「马达设置 → 安全设置」重新选一下 Z 轴（从下拉里选系统轴名）。");
                }

                var one = await LiftToLimitAsync(axis, setting.Direction, config, ct).ConfigureAwait(false);
                if (!one.Success)
                    return one;
            }

            return MotionResult.Ok();
        }
        finally
        {
            Interlocked.Decrement(ref _zGuardDepth);
        }
    }

    /// <summary>手动抬一次（按钮用）：忽略位置范围，直接抬所有启用的 Z 轴。</summary>
    public Task<MotionResult> RaiseZSafelyAsync(CancellationToken ct = default)
        => RaiseZLiftAxesAsync(ct);

    /// <summary>
    /// 把一根轴顶到指定方向的限位：
    /// 已在限位 → 跳过；配了软限位 → 定位到极值；否则点动到限位开关触发。
    /// </summary>
    private async Task<MotionResult> LiftToLimitAsync(
        AxisConfig axis, int direction, MotorSafetyConfig config, CancellationToken ct)
    {
        var wantPositive = direction >= 0;
        var wantState = wantPositive ? AxisLimitState.Positive : AxisLimitState.Negative;

        var state = await ReadLimitStateAsync(axis.Key).ConfigureAwait(false);
        if (state == wantState || state == AxisLimitState.Both)
            return MotionResult.Ok();

        if (axis.Limit.Enabled)
        {
            var target = wantPositive
                ? Math.Max(axis.Limit.Min, axis.Limit.Max)
                : Math.Min(axis.Limit.Min, axis.Limit.Max);
            var speed = config.LiftSpeedPps > 0 ? config.LiftSpeedPps : Math.Max(10, axis.DefaultSpeed);
            MotorSafetyHub.WriteLog($"[{axis.DisplayName}] 顶到软限位 {target:0.###}");
            return await MoveToAsync(axis.Key, target, speed, ct, blockOnLimit: false).ConfigureAwait(false);
        }

        // 方向按「脉冲方向」算：界面方向要按 InvertDirection 换算，否则反装轴会往反方向顶
        var uiDirection = wantPositive
            ? (axis.InvertDirection ? -1 : 1)
            : (axis.InvertDirection ? 1 : -1);

        var jogSpeed = config.LiftSpeedPps > 0 ? config.LiftSpeedPps : Math.Max(10, axis.Speeds.StepHigh);
        var start = await StartJogAsync(axis.Key, uiDirection, jogSpeed).ConfigureAwait(false);
        if (!start.Success)
            return start;

        MotorSafetyHub.WriteLog($"[{axis.DisplayName}] 开始点动到{(wantPositive ? "正" : "负")}限位（{jogSpeed:0} pps）");

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var reached = false;
        try
        {
            while (watch.ElapsedMilliseconds < Math.Max(1000, config.LiftTimeoutMs))
            {
                ct.ThrowIfCancellationRequested();
                await Task.Delay(20, ct).ConfigureAwait(false);

                var now = await ReadLimitStateAsync(axis.Key).ConfigureAwait(false);
                if (now == wantState || now == AxisLimitState.Both)
                {
                    reached = true;
                    break;
                }

                var moving = await IsMovingAsync(axis.Key).ConfigureAwait(false);
                if (moving == false)
                    break;
            }
        }
        finally
        {
            await StopAsync(axis.Key, emergency: false).ConfigureAwait(false);
        }

        var finalState = await ReadLimitStateAsync(axis.Key).ConfigureAwait(false);
        if (reached || finalState == wantState || finalState == AxisLimitState.Both)
        {
            MotorSafetyHub.WriteLog($"[{axis.DisplayName}] 已顶到限位（{finalState.Describe()}，{watch.ElapsedMilliseconds} ms）");
            return MotionResult.Ok();
        }

        return MotionResult.Fail(
            $"「{axis.DisplayName}」{watch.ElapsedMilliseconds}ms 内没顶到{(wantPositive ? "正" : "负")}限位" +
            $"（当前 {finalState.Describe()}），请检查限位开关或把该轴的顶向改一下");
    }


    /// 相对移动：从当前位置移动 distance（μm）。
    public async Task<MotionResult> MoveRelativeAsync(string key, double distance, double speed,
        CancellationToken ct = default, bool blockOnLimit = true, bool invertDirection = true,
        MotionProfile? profile = null)
    {
        if (!MachineOperationCoordinator.IsMotionAllowed(out var busyReason))
            return MotionResult.Fail(busyReason);

        var axis = Get(key);
        if (axis is null)
            return MotionResult.Fail($"未找到轴：{key}");
        // Z 轴安全：任何非 Z 轴运动前，先把配置的 Z 轴（输入Z/输出Z）抬到安全位置


        var pulses = axis.ToPulses(Math.Abs(distance));
        if (pulses == 0)
            return MotionResult.Fail($"轴「{axis.DisplayName}」步距过小（{distance} {axis.UnitText}），未下发");

        var sign = invertDirection
            ? ((distance >= 0) ^ axis.InvertDirection ? 1 : -1)
            : (distance >= 0 ? 1 : -1);

        // 逻辑限位（互锁）：例如“相机不在上点胶位时不允许该轴定位/点动”
        var interlock = await AxisInterlockGuard.CheckAxisMoveAsync(axis.Key, ct);
        if (!interlock.Allowed)
            return MotionResult.Fail(interlock.Reason);

        var pre = Precheck(axis, sign, distance, out var limitState, blockOnLimit);
        if (!pre.Success)
            return pre;

        var effective = profile?.Normalized(speed);

        var result = await RunAsync($"点动 {axis.DisplayName} {distance:+0.000;-0.000} {axis.UnitText}", ct, () =>
        {
            if (effective is null || !effective.UsesProfile)
            {
                // 常速：立即到设定速度、到点即停
                LtMcAxis.set_maxspeed(axis.Channel, Math.Max(speed, 10));
                var rcConstSpeed = LtMcAxis.set_conspeed(axis.Channel, speed);
                var rcConstMove = LtMcAxis.con_pmove(axis.Channel, pulses * sign);
                return (rcConstSpeed, rcConstMove, $"常速={speed:0.#}，脉冲={pulses * sign}");
            }

            // 加减速：set_profile(Vl, Vh, Ad, Dc) + fast_pmove；S 曲线再加平滑段
            LtMcAxis.set_maxspeed(axis.Channel, effective.SpeedPps);
            var rcVl = LtMcAxis.set_conspeed(axis.Channel, effective.StartSpeedPps);
            var rcProfile = LtMcAxis.set_profile(axis.Channel, effective.StartSpeedPps,
                effective.SpeedPps, effective.AccelPps2, effective.DecelPps2);
            if (rcProfile < 0)
                return (rcProfile, rcProfile, $"set_profile 失败（返回 {rcProfile}）");

            var sCurveNote = "";
            if (effective.Mode == MotionSpeedMode.SCurve)
            {
                var rcS = LtMcAxis.set_s_curve(axis.Channel, 1);
                var rcSec = LtMcAxis.set_s_section(axis.Channel, effective.SCurveSeconds, effective.SCurveSeconds);
                sCurveNote = rcS < 0 || rcSec < 0
                    ? $"（S 曲线设置失败，按梯形执行：{rcS}/{rcSec}）"
                    : $"（S 曲线 {effective.SCurveSeconds:0.###}s）";
            }

            var rcFastMove = LtMcAxis.fast_pmove(axis.Channel, pulses * sign);
            return (rcVl < 0 ? rcVl : rcProfile, rcFastMove,
                $"{effective.Describe()}{sCurveNote}，脉冲={pulses * sign}");
        });

        return WithLimitWarning(result, limitState, blockedButSent: !blockOnLimit && limitState.BlocksDirection(sign));
    }

    /// <summary>
    /// 绝对定位。
    /// </summary>
    /// <param name="blockOnLimit">
    /// false = 与原工程一致：限位已触发也照常下发（由控制卡 EL 输入保护），
    /// 只在下发结果里提示，不会因为“限位”把整批位置移动拒掉。
    /// </param>
    public async Task<MotionResult> MoveToAsync(string key, double target, double speed,
        CancellationToken ct = default, bool blockOnLimit = true, MotionProfile? profile = null)
    {
        var axis = Get(key);
        if (axis is null)
            return MotionResult.Fail($"未找到轴：{key}");

        var pos = await ReadPositionAsync(key);
        if (!pos.Ok)
            return MotionResult.Fail($"轴「{axis.DisplayName}」读取位置失败，无法定位");

        // 绝对定位：delta 是“目标 − 回读值”，两者同一坐标（回读值由脉冲换算而来），
        // 所以不能再按「运动方向」取反，否则会往反方向走（原工程定点移动也是直接用符号）。
        return await MoveRelativeAsync(key, target - pos.Position, speed, ct, blockOnLimit,
            invertDirection: false, profile: profile);
    }

    /// <summary>
    /// 回零：按每轴配置的方式执行（原点 / 负限位 / 正限位），成功后按“回零偏移”再相对移动一段并把该位置清零。
    /// 回零不受硬件限位的前置拦截（朝限位回零本身就是压向限位），方向保护由控制卡 EL 输入完成。
    /// </summary>
    public async Task<MotionResult> HomeAsync(string key, CancellationToken ct = default)
    {
        if (!MachineOperationCoordinator.IsMotionAllowed(out var busyReason))
            return MotionResult.Fail(busyReason);

        var axis = Get(key);
        if (axis is null)
            return MotionResult.Fail($"未找到轴：{key}");
        if (MotionHub.IsEmergencyStop)
            return MotionResult.Fail($"轴「{axis.DisplayName}」：软件急停已生效，请先「急停复位」");
        if (!IsReady)
            return MotionResult.Fail("运动控制卡未就绪（模拟模式），无法回零");
        if (axis.Channel is < 1 or > MotorConfigValidator.MaxChannel)
            return MotionResult.Fail($"轴「{axis.DisplayName}」轴号无效：{axis.Channel}");

        if (!_homingAxes.Add(axis.Key))
            return MotionResult.Fail($"轴「{axis.DisplayName}」正在回零，请等本次回零结束");

        try
        {
            // 回零前检查：报警 / 是否仍在运动
            try
            {
                var (alarm, moving) = NativeCardGate.RunSync(() =>
                    (LtMcAxis.check_alarm(axis.Channel), LtMcAxis.check_done(axis.Channel)));
                if (alarm > 0)
                    return MotionResult.Fail($"轴「{axis.DisplayName}」处于报警状态，禁止回零");
                if (moving > 0)
                    return MotionResult.Fail($"轴「{axis.DisplayName}」仍在运动中，请等停止后再回零");
            }
            catch (Exception ex)
            {
                return MotionResult.Fail($"轴「{axis.DisplayName}」回零前状态查询失败，已拒绝运动：{ex.Message}");
            }

            MotionResult result;
            try
            {
            MotorSafetyHub.WriteLog($"[{axis.DisplayName}] 回零开始：方式={axis.HomeMethodText}，" +
                                    $"方向反向={axis.InvertDirection}，回零方向={(axis.HomeDirection >= 0 ? "正向" : "负向")}，回零偏移={axis.HomeOffset:0.###}");
                result = axis.HomeMethod switch
                {
                    HomeMethod.NegativeLimit => await HomeToLimitAsync(axis, -1, ct),
                    HomeMethod.PositiveLimit => await HomeToLimitAsync(axis, +1, ct),
                    _ => await HomeToOriginAsync(axis, ct)
                };
            }
            catch (OperationCanceledException)
            {
                await StopAsync(axis.Key, emergency: true);
                return MotionResult.Fail($"轴「{axis.DisplayName}」回零已取消");
            }
            catch (Exception ex)
            {
                await StopAsync(axis.Key, emergency: true);
                return MotionResult.Fail($"轴「{axis.DisplayName}」回零异常：{ex.GetType().Name} - {ex.Message}");
            }

            if (!result.Success)
            {
                await StopAsync(axis.Key, emergency: true);
                return result;
            }

            var finish = await FinishHomingAsync(axis, ct);
            return finish.Success
                ? MotionResult.Ok($"轴「{axis.DisplayName}」回零完成（{axis.HomeMethodText}）：{result.Message}{finish.Message}")
                : finish;
        }
        finally
        {
            _homingAxes.Remove(axis.Key);
        }
    }

    /// <summary>
    /// 走原点开关：先按配置方向找（con_hmove），没找到（走到限位/停住/超时）就自动反向再找一次。
    /// </summary>
    private async Task<MotionResult> HomeToOriginAsync(AxisConfig axis, CancellationToken ct)
    {
        var mode = Math.Clamp(axis.HomeMode, 0, 3);
        // 和老软件 GoHome(ch,-1) 一样：先按「回零方向」定“坐标该往哪个方向变”，
        // 再用 200 脉冲方向自检换算成真实脉冲方向（这样回零走向和界面坐标/点动方向一致）。
        var homeDir = axis.HomeDirectionInvert ? -axis.HomeDirection : axis.HomeDirection;
        var desiredCoordSign = homeDir >= 0 ? 1 : -1;
        MotorSafetyHub.WriteLog($"[{axis.DisplayName}]（{axis.Model}，#{axis.Channel}）原点回零：方向={HomeMethods.DirectionToText(homeDir)}，模式={Math.Clamp(axis.HomeMode, 0, 3)}，行程保护 {axis.EffectiveHomeMaxTravel:0.###}{axis.UnitText}");
        var dir = await ProbePulseDirectionForCoordinateAsync(axis, desiredCoordSign, axis.Speeds.HomeHigh, ct).ConfigureAwait(false);
        var dirText = HomeMethods.DirectionToText(homeDir);

        var reverseDir = -dir;
        var reverseText = HomeMethods.DirectionToText(homeDir >= 0 ? -1 : 1);

        var first = await SearchOriginAsync(axis, mode, dir, dirText, ct);
        if (first.Outcome == HomeSearchOutcome.Found)
            return MotionResult.Ok(first.Message);

        if (first.Outcome is HomeSearchOutcome.Alarm or HomeSearchOutcome.Error)
        {
            await StopAsync(axis.Key, emergency: true);
            return MotionResult.Fail(first.Message);
        }

        // 第一段没找到：先停稳，再反向找一次
        await StopAsync(axis.Key, emergency: true);
        await WaitStoppedAsync(axis, TimeSpan.FromSeconds(5), ct);

        var second = await SearchOriginAsync(axis, mode, reverseDir, reverseText, ct);
        if (second.Outcome == HomeSearchOutcome.Found)
            return MotionResult.Ok($"{first.Message}；反向搜索：{second.Message}");

        if (second.Outcome is HomeSearchOutcome.Alarm or HomeSearchOutcome.Error)
        {
            await StopAsync(axis.Key, emergency: true);
            return MotionResult.Fail(second.Message);
        }

        await StopAsync(axis.Key, emergency: true);
        return MotionResult.Fail(
            $"轴「{axis.DisplayName}」正反两个方向都没有找到原点：{first.Message}；{second.Message}；" +
            "请检查原点开关使能、回原点模式与接线");
    }

    /// <summary>
    /// 回限位：**先做 200 脉冲方向自检**，确定「哪个脉冲方向让坐标变小/变大」，
    /// 然后朝「坐标变化方向 = 目标侧」的方向走（回负限位 = 坐标往负方向走，和点动负向一致），
    /// 因此不论「运动方向」怎么配、坐标正负怎么定义，回零走向永远和界面坐标一致。
    /// <para>
    /// 到达判定：朝正确坐标方向走的过程中，限位状态发生变化（任一限位出现/目标侧有效）即认为到端；
    /// 或轴被挡住停下（硬限位/EL 保护）也算到端，并记录实际读到的限位标签。
    /// </para>
    /// </summary>
    private async Task<MotionResult> HomeToLimitAsync(AxisConfig axis, int side, CancellationToken ct)
    {
        var speed = Math.Max(axis.Speeds.HomeHigh, 10);
        var sideText = side < 0 ? "负限位" : "正限位";
        var dirText = side < 0 ? "负向" : "正向";

        var startState = ReadLimitStateSync(axis);
        var startPosition = TryReadPositionPulses(axis.Channel);

        // 现场要求：本来就已经压在该侧限位上 → 直接清零，不要再走（避免把位置基准搞乱）
        var targetState = side < 0 ? AxisLimitState.Negative : AxisLimitState.Positive;
        if (startState == targetState || startState == AxisLimitState.Both)
        {
            MotorSafetyHub.WriteLog($"[{axis.DisplayName}]（{axis.Model}，#{axis.Channel}）回{sideText}：起步就压在该侧限位上（{startState.Describe()}），直接清零（不再运动）");
            // 注意：这里只返回成功，真正的「回零偏移 + 位置清零」由 HomeAsync 统一做（否则偏移会被算两遍）
            return MotionResult.Ok($"已压在{sideText}，直接清零（无需运动）");
        }

        // 期望的“坐标变化方向”：回负限位 → 坐标变小；回正限位 → 坐标变大；勾「回零反向」则相反
        var desiredCoordSign = side < 0 ? -1 : 1;
        if (axis.HomeDirectionInvert)
            desiredCoordSign = -desiredCoordSign;

        // 1) 方向自检：走 200 脉冲，量出「脉冲方向 → 坐标变化」的真实关系（反装轴/方向反向都适用）
        var pulseDir = await ProbePulseDirectionForCoordinateAsync(axis, desiredCoordSign, speed, ct).ConfigureAwait(false);

        var positionText = startPosition is null
            ? "读不到"
            : $"{startPosition.Value:0.###}脉冲 ≈ {axis.ToUnits(startPosition.Value):0.###}{axis.UnitText}";
        MotorSafetyHub.WriteLog($"[{axis.DisplayName}]（{axis.Model}，#{axis.Channel}）回{sideText}开始：位置 {positionText}，" +
                                $"限位={startState.Describe()}，方向反向={axis.InvertDirection}" +
                                (axis.HomeDirectionInvert ? "，回零方向反向=是" : "") +
                                $"，脉冲方向 {pulseDir}（目标是让坐标{dirText}变化，与点动{dirText}一致），行程保护 {axis.EffectiveHomeMaxTravel:0.###}{axis.UnitText}");

        var issued = await RunAsync($"回零 {axis.DisplayName}（{sideText}）", ct, () =>
        {
            LtMcAxis.set_maxspeed(axis.Channel, speed);
            var rcSpeed = LtMcAxis.set_conspeed(axis.Channel, speed);
            var rcMove = LtMcAxis.con_vmove(axis.Channel, pulseDir);
            return (rcSpeed, rcMove, $"目标={sideText}，方向={dirText}（脉冲 {pulseDir}），速度={speed:0.#}");
        });
        if (!issued.Success)
            return issued;

        var watch = System.Diagnostics.Stopwatch.StartNew();
        var sawMotion = false;
        var finalState = startState;
        double? finalPosition = startPosition;

        // 停住判定不用 check_done（厂商库偶尔会瞬间返回“未在动”，造成误判半路停住）：
        // 用「位置连续 5 次(约 250ms)都不变」来判定真的停了。
        double? lastSamplePosition = startPosition;
        var stableSamples = 0;
        var lastProgressLogMs = 0L;

        while (watch.Elapsed < HomingTimeout)
        {
            ct.ThrowIfCancellationRequested();

            if (MotionHub.IsEmergencyStop)
            {
                var stopIssue = EmergencyStopHomingAxis(axis, "限位回零途中急停");
                return MotionResult.Fail($"轴「{axis.DisplayName}」急停已生效，停止回零"
                    + (stopIssue is null ? "" : $"；{stopIssue}"));
            }

            await Task.Delay(50, ct);

            try
            {
                if (LtMcAxis.check_alarm(axis.Channel) > 0)
                    return MotionResult.Fail($"轴「{axis.DisplayName}」回零途中报警");

                finalState = ReadLimitStateSync(axis);
                finalPosition = TryReadPositionPulses(axis.Channel) ?? finalPosition;

                // 位置变化 → 说明在动；连续 5 次不变才算停住
                if (lastSamplePosition is not null && finalPosition is not null &&
                    Math.Abs(finalPosition.Value - lastSamplePosition.Value) >= 1)
                {
                    stableSamples = 0;
                    sawMotion = true;
                }
                else
                {
                    stableSamples++;
                }

                if (lastSamplePosition is not null && finalPosition is not null && Math.Abs(finalPosition.Value - lastSamplePosition.Value) >= 1)
                    lastSamplePosition = finalPosition;
                else if (lastSamplePosition is null)
                    lastSamplePosition = finalPosition;

                var moving = stableSamples < 5;

                // 每 1 秒打一条进度日志（方便现场判断到底走了多少、限位没有没触发）
                if (watch.ElapsedMilliseconds - lastProgressLogMs >= 1000)
                {
                    lastProgressLogMs = watch.ElapsedMilliseconds;
                    MotorSafetyHub.WriteLog($"[{axis.DisplayName}] 回{sideText}进行中：位置 {axis.ToUnits(finalPosition ?? 0):0.###}{axis.UnitText}，" +
                                            $"限位={finalState.Describe()}，已走 {axis.ToUnits(Math.Abs((finalPosition ?? 0) - (startPosition ?? 0))):0.###}{axis.UnitText}");
                }

                // 到达：朝正确坐标方向走的过程中，限位状态发生了变化（不限标签正负，EL 接反也算到端）
                var limitChanged = finalState != AxisLimitState.None && finalState != startState;
                if (limitChanged)
                {
                    await StopAsync(axis.Key, emergency: true);
                    await WaitStoppedAsync(axis, TimeSpan.FromSeconds(5), ct);
                    MotorSafetyHub.WriteLog($"[{axis.DisplayName}] 回{sideText}到达：限位={finalState.Describe()}，" +
                                            $"位置 {startPosition:0.###} → {finalPosition:0.###}，用时 {watch.ElapsedMilliseconds}ms");
                    return MotionResult.Ok($"已到{sideText}（{dirText}，{watch.Elapsed.TotalSeconds:0.0}s，限位={finalState.Describe()}）");
                }

                // 真的停住了：没有原点开关的轴就靠“撞到限位/被 EL 挡住停下”这一点回零。
                // 位置必须连续 5 次(约 250ms)不变才认定停住（避免厂商库 check_done 抖动导致误判）。
                if (!moving && sawMotion && watch.ElapsedMilliseconds > 800)
                {
                    await StopAsync(axis.Key, emergency: true);
                    await WaitStoppedAsync(axis, TimeSpan.FromSeconds(5), ct);

                    var movedPulses = Math.Abs((finalPosition ?? 0) - (startPosition ?? 0));
                    if (movedPulses < 100)
                    {
                        MotorSafetyHub.WriteLog($"[{axis.DisplayName}] 回{sideText}失败：轴几乎没动（{movedPulses:0.#} 脉冲）就停了（限位读数 {finalState.Describe()}）");
                        return MotionResult.Fail(
                            $"轴「{axis.DisplayName}」回{sideText}：朝{dirText}几乎没动就停住了（限位读数 {finalState.Describe()}），未清零。" +
                            "请检查限位/EL 接线与方向，或把回零方式改成原点");
                    }

                    MotorSafetyHub.WriteLog($"[{axis.DisplayName}] 回{sideText}到达：轴被挡住停下（限位读数 {finalState.Describe()}），" +
                                            $"位置 {startPosition:0.###} → {finalPosition:0.###}，按到达处理（无原点开关的轴靠限位停住）");
                    return MotionResult.Ok($"已到{sideText}（{dirText}，{watch.Elapsed.TotalSeconds:0.0}s，" +
                                           $"轴被挡住停下，限位={finalState.Describe()}）");
                }
                if (startPosition is not null && finalPosition is not null)
                {
                    var travelUnits = Math.Abs(axis.ToUnits(finalPosition.Value - startPosition.Value));
                    var maxTravel = axis.EffectiveHomeMaxTravel;
                    if (travelUnits > maxTravel)
                    {
                        await StopAsync(axis.Key, emergency: true);
                        var overshoot = $"{travelUnits:0.###}{axis.UnitText}";
                        MotorSafetyHub.WriteLog($"[{axis.DisplayName}] 回{sideText}中止：已经走了 {overshoot} 还没碰到限位（当前 {finalState.Describe()}）");
                        return MotionResult.Fail(
                            $"轴「{axis.DisplayName}」回{sideText}：已经走了 {overshoot} 还没碰到限位（当前 {finalState.Describe()}），已停止。" +
                            "请检查该轴限位开关/EL 接线；如果这根轴没有限位开关，把回零方式改成原点");
                    }
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                return MotionResult.Fail($"轴「{axis.DisplayName}」回零状态查询异常：{ex.Message}");
            }
        }

        await StopAsync(axis.Key, emergency: true);
        return MotionResult.Fail($"轴「{axis.DisplayName}」回{sideText}超时（{HomingTimeout.TotalSeconds:0}s）");
    }

    /// <summary>
    /// 方向自检：朝「坐标目标方向」走 200 脉冲，测量坐标变化，返回真正能让坐标朝 desiredCoordSign 变化的脉冲方向。
    /// 若量不出来（读不到位置/轴不动），退回按「运动方向」换算的方向。
    /// </summary>
    private async Task<int> ProbePulseDirectionForCoordinateAsync(AxisConfig axis, int desiredCoordSign, double speed, CancellationToken ct)
    {
        var fallback = ToPulseDirection(desiredCoordSign, axis.InvertDirection);
        var probeSpeed = Math.Min(speed, 5000);
        const int probePulses = 200;

        // 先试 +200 脉冲；如果压着限位这一步走不动，再试 -200（保证即使现在压着限位也能量出方向）
        var (moved, deltaForPlus) = await RunProbeAsync(axis, probePulses, probeSpeed, ct).ConfigureAwait(false);
        if (!moved)
        {
            var second = await RunProbeAsync(axis, -probePulses, probeSpeed, ct).ConfigureAwait(false);
            if (!second.Moved)
            {
                MotorSafetyHub.WriteLog($"[{axis.DisplayName}] 回零方向自检：两个方向都没走动（可能压着限位），按配置方向 {fallback} 继续");
                return fallback;
            }

            // -200 脉冲得到 second.DeltaPulses，等效 +200 的位移是它的相反数
            deltaForPlus = -second.DeltaPulses;
            moved = true;
        }

        if (!moved || Math.Abs(deltaForPlus) < 5)
            return fallback;

        // deltaForPlus > 0 表示“+脉冲让坐标变大”
        var pulseToCoordSign = deltaForPlus > 0 ? 1 : -1;
        var needed = desiredCoordSign * pulseToCoordSign;
        var result = needed >= 0 ? 1 : -1;

        MotorSafetyHub.WriteLog($"[{axis.DisplayName}] 回零方向自检：+200 脉冲 → 坐标{(deltaForPlus > 0 ? "变大" : "变小")}" +
                                $"（{axis.ToUnits(deltaForPlus):0.###}{axis.UnitText}），本次要让坐标{(desiredCoordSign > 0 ? "变大" : "变小")}" +
                                $"，改用脉冲方向 {result}（按配置算是 {fallback}）");
        return result;
    }

    /// <summary>走一小段（±200 脉冲）并读回脉冲位移，用于回零方向自检。</summary>
    private async Task<(bool Moved, double DeltaPulses)> RunProbeAsync(AxisConfig axis, int pulses, double probeSpeed, CancellationToken ct)
    {
        double? before = TryReadPositionPulses(axis.Channel);
        if (before is null)
            return (false, 0);

        var issued = await RunAsync($"回零方向自检 {axis.DisplayName}", ct, () =>
        {
            LtMcAxis.set_maxspeed(axis.Channel, probeSpeed);
            var rcSpeed = LtMcAxis.set_conspeed(axis.Channel, probeSpeed);
            var rcMove = LtMcAxis.con_pmove(axis.Channel, pulses);
            return (rcSpeed, rcMove, $"方向自检：{pulses} 脉冲");
        }).ConfigureAwait(false);

        if (!issued.Success)
            return (false, 0);

        // 等自检动作结束（最多 2 秒）
        var wait = System.Diagnostics.Stopwatch.StartNew();
        while (wait.Elapsed < TimeSpan.FromSeconds(2))
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(20, ct).ConfigureAwait(false);
            if (!IsMovingSync(axis))
                break;
        }

        var after = TryReadPositionPulses(axis.Channel);
        if (after is null)
            return (false, 0);

        var delta = after.Value - before.Value;
        return (Math.Abs(delta) >= 5, delta);
    }

    /// <summary>已经压在该侧限位上时，先朝反方向退开，保证回零终点是“走过去压到的”。</summary>
    private async Task<MotionResult> BackOffFromLimitAsync(AxisConfig axis, int side, double speed, string sideText, CancellationToken ct)
    {
        var issued = await RunAsync($"回零退离 {axis.DisplayName}", ct, () =>
        {
            LtMcAxis.set_maxspeed(axis.Channel, speed);
            var rcSpeed = LtMcAxis.set_conspeed(axis.Channel, speed);
            var pulseDir = ToPulseDirection(side, axis.InvertDirection);
            var rcMove = LtMcAxis.con_vmove(axis.Channel, -pulseDir);
            return (rcSpeed, rcMove, $"已压住{sideText}，先反向退开（脉冲方向 -{pulseDir}）");
        });
        if (!issued.Success)
            return issued;

        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < HomingBackOffTimeout)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(50, ct);

            if (!IsOnLimitSide(ReadLimitStateSync(axis), side))
            {
                await StopAsync(axis.Key, emergency: true);
                await WaitStoppedAsync(axis, TimeSpan.FromSeconds(5), ct);
                return MotionResult.Ok($"已退离{sideText}");
            }

            if (!IsMovingSync(axis))
                break;
        }

        await StopAsync(axis.Key, emergency: true);
        return MotionResult.Fail(
            $"轴「{axis.DisplayName}」压住{sideText}后无法退开（限位信号一直有效？请检查限位开关常开/常闭与 EL 电平逻辑）");
    }

    /// <summary>
    /// 单方向原点搜索：con_hmove 沿 dir 前进，轮询 check_home。
    /// 走到挡路的限位 / 运动停住 / 超时都算“这一段没找到”，由 HomeToOriginAsync 决定是否反向。
    /// </summary>
    private async Task<(HomeSearchOutcome Outcome, string Message)> SearchOriginAsync(
        AxisConfig axis, int mode, int dir, string dirText, CancellationToken ct)
    {
        var speed = Math.Max(axis.Speeds.HomeHigh, 10);

        var issued = await RunAsync($"回零 {axis.DisplayName}（原点 {dirText}）", ct, () =>
        {
            LtMcAxis.enable_org(axis.Channel, 1);
            LtMcAxis.set_home_mode(axis.Channel, mode);
            LtMcAxis.set_maxspeed(axis.Channel, speed);
            var rcSpeed = LtMcAxis.set_conspeed(axis.Channel, speed);
            var rcMove = LtMcAxis.con_hmove(axis.Channel, dir);
            return (rcSpeed, rcMove, $"原点模式={mode}，方向={dirText}，速度={speed:0.#}");
        });
        if (!issued.Success)
            return (HomeSearchOutcome.Error, issued.Message);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var sawHome = false;
        var sawMotion = false;
        var originStartPosition = TryReadPositionPulses(axis.Channel);
        var originMaxTravel = axis.EffectiveHomeMaxTravel;

        while (sw.Elapsed < OriginSearchTimeout)
        {
            ct.ThrowIfCancellationRequested();
            ct.ThrowIfCancellationRequested();

            if (MotionHub.IsEmergencyStop)
            {
                var stopIssue = EmergencyStopHomingAxis(axis, "原点回零途中急停");
                return (HomeSearchOutcome.Error, $"轴「{axis.DisplayName}」急停已生效，停止找原点"
                    + (stopIssue is null ? "" : $"；{stopIssue}"));
            }

            await Task.Delay(50, ct);

            int home;
            AxisLimitState limit;
            bool moving;
            try
            {
                home = LtMcAxis.check_home(axis.Channel);
                limit = ReadLimitStateSync(axis);
                moving = IsMovingSync(axis);

                if (LtMcAxis.check_alarm(axis.Channel) > 0)
                    return (HomeSearchOutcome.Alarm, $"轴「{axis.DisplayName}」回零途中报警");
            }
            catch (Exception ex)
            {
                return (HomeSearchOutcome.Error, $"轴「{axis.DisplayName}」回零状态查询异常：{ex.Message}");
            }

            if (moving)
                sawMotion = true;

            if (home == 1)
            {
                sawHome = true;
                return (HomeSearchOutcome.Found, $"已找到原点（{dirText}，{sw.Elapsed.TotalSeconds:0.0}s）");
            }

            if (originStartPosition is not null)
            {
                var nowPulses = TryReadPositionPulses(axis.Channel);
                if (nowPulses is not null)
                {
                    var travelUnits = Math.Abs(axis.ToUnits(nowPulses.Value - originStartPosition.Value));
                    if (travelUnits > originMaxTravel)
                    {
                        await StopAsync(axis.Key, emergency: true);
                        MotorSafetyHub.WriteLog($"[{axis.DisplayName}] 找原点中止：已经走了 {travelUnits:0.###}{axis.UnitText} 还没碰到原点/限位（行程保护 {originMaxTravel:0.###}{axis.UnitText}）");
                        return (HomeSearchOutcome.EndOfTravel,
                            $"朝{dirText}已经走了 {travelUnits:0.###}{axis.UnitText} 还没碰到原点/限位（行程保护 {originMaxTravel:0.###}{axis.UnitText}）");
                    }
                }
            }

            if (limit == AxisLimitState.Both)
                return (HomeSearchOutcome.Error,
                    $"轴「{axis.DisplayName}」正负限位同时有效，无法确认原点；请检查限位接线与 EL 电平逻辑");

            if (AxisLimitRules.BlocksDirection(limit, dir))
                return (HomeSearchOutcome.EndOfTravel, $"朝{dirText}走到{limit.Describe()}仍未找到原点");

            if (!moving && sw.Elapsed > TimeSpan.FromSeconds(2))
            {
                // 模式 1（减速停）/ 模式 2（Z脉冲停）可能停在开关边缘，check_home 已回 0；
                // 确实动过且见过原点信号（或本身就是 Z 脉冲模式）时按找到处理。
                if (sawMotion && (sawHome || mode == 2))
                    return (HomeSearchOutcome.Found, $"已找到原点（{dirText}，{sw.Elapsed.TotalSeconds:0.0}s）");

                return (HomeSearchOutcome.EndOfTravel,
                    $"朝{dirText}运动已停止，未检测到原点信号（模式 {mode}）");
            }
        }

        return (HomeSearchOutcome.Timeout, $"朝{dirText}搜索超时（{OriginSearchTimeout.TotalSeconds:0}s）");
    }

    /// <summary>轮询限位信号直到目标侧有效。</summary>
    private async Task<MotionResult> WaitForLimitAsync(AxisConfig axis, int side, string dirText, string sideText,
        AxisLimitState seekStartState, CancellationToken ct, double? seekStartPosition = null)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var target = side < 0 ? AxisLimitState.Negative : AxisLimitState.Positive;
        var opposite = side < 0 ? AxisLimitState.Positive : AxisLimitState.Negative;

        // 起步就压在对侧限位时，朝目标方向会先脱离它，不能立刻判成“方向错误”
        var oppositeCleared = seekStartState != opposite;

        while (sw.Elapsed < HomingTimeout)
        {
            ct.ThrowIfCancellationRequested();

            if (MotionHub.IsEmergencyStop)
            {
                // 急停：再补一刀，确保速度模式运动停住
                var stopIssue = EmergencyStopHomingAxis(axis, "等限位途中急停");
                return MotionResult.Fail($"轴「{axis.DisplayName}」急停已生效，停止回零"
                    + (stopIssue is null ? "" : $"；{stopIssue}"));
            }

            await Task.Delay(50, ct);

            AxisLimitState limit;
            bool moving;
            try
            {
                limit = ReadLimitStateSync(axis);
                moving = IsMovingSync(axis);

                if (LtMcAxis.check_alarm(axis.Channel) > 0)
                    return MotionResult.Fail($"轴「{axis.DisplayName}」回零途中报警");
            }
            catch (Exception ex)
            {
                return MotionResult.Fail($"轴「{axis.DisplayName}」回零状态查询异常：{ex.Message}");
            }

            if (limit == target)
                return MotionResult.Ok($"已到{sideText}（{dirText}，{sw.Elapsed.TotalSeconds:0.0}s）");

            if (limit == AxisLimitState.Both)
                return MotionResult.Fail(
                    $"轴「{axis.DisplayName}」正负限位同时有效，无法确认回零基准；请检查限位开关接线与 EL 电平逻辑");

            if (limit == opposite)
            {
                if (oppositeCleared)
                {
                    // 诊断：轴到底往哪边走了？据此区分「电机方向不对」和「限位信号接反了」
                    var rawLimit = TryReadRawLimit(axis.Channel);
                    var pos = TryReadPositionPulses(axis.Channel);
                    var movedText = "读不到位置，无法判断";
                    if (pos is not null && seekStartPosition is not null)
                    {
                        var delta = pos.Value - seekStartPosition.Value;
                        var movedExpected = side < 0 ? delta < -0.5 : delta > 0.5;
                        movedText = movedExpected
                            ? $"轴确实朝{dirText}走了（位置 {seekStartPosition:0.#} → {pos:0.#}），但触发了{limit.Describe()} → 限位开关接线/EL 电平接反了（或回零方式选到了另一侧）"
                            : $"轴朝反方向走了（位置 {seekStartPosition:0.#} → {pos:0.#}）→ 电机方向/「方向反向」配置不对";
                    }

                    return MotionResult.Fail(
                        $"轴「{axis.DisplayName}」回{sideText}失败：先触发了{limit.Describe()}（限位原始码 {rawLimit}）。{movedText}。" +
                        "已停止，不自动反向；请先点动确认方向，再检查 马达参数→方向反向/回零方式 与 限位接线/EL 电平");
                }
            }
            else
            {
                oppositeCleared = true;
            }

            if (!moving && sw.Elapsed > TimeSpan.FromSeconds(2))
                return MotionResult.Fail($"轴「{axis.DisplayName}」回零运动已停止但未触发{sideText}");
        }

        return MotionResult.Fail($"轴「{axis.DisplayName}」回零超时（{HomingTimeout.TotalSeconds:0}s）");
    }

    /// <summary>读限位原始码（诊断用，读不到返回 -99）。</summary>
    private static int TryReadRawLimit(int channel)
    {
        try
        {
            return NativeCardGate.RunSync(() => LtMcAxis.check_limit(channel));
        }
        catch
        {
            return -99;
        }
    }

    /// <summary>读当前位置脉冲（诊断用，读不到返回 null）。</summary>
    private static double? TryReadPositionPulses(int channel)
    {
        try
        {
            var (rc, pos) = NativeCardGate.RunSync(() =>
            {
                var result = LtMcAxis.get_abs_pos(channel, out var value);
                return (result, value);
            });
            return rc >= 0 ? pos : null;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>回零收尾：按“找到 Home 后相对位移”移动，然后把该位置清零。</summary>
    private async Task<MotionResult> FinishHomingAsync(AxisConfig axis, CancellationToken ct)
    {
        await StopAsync(axis.Key, emergency: true);
        await WaitStoppedAsync(axis, TimeSpan.FromSeconds(5), ct);

        var notes = new System.Text.StringBuilder();

        if (Math.Abs(axis.HomeOffset) > 1e-9)
        {
            var pulses = axis.ToPulses(Math.Abs(axis.HomeOffset));
            if (pulses != 0)
            {
                var engineeringDir = axis.HomeOffset >= 0 ? 1 : -1;
                var sign = ToPulseDirection(engineeringDir, axis.InvertDirection);
                var speed = Math.Max(axis.Speeds.HomeLow, 10);

                var move = await RunAsync($"回零偏移 {axis.DisplayName}", ct, () =>
                {
                    LtMcAxis.set_maxspeed(axis.Channel, speed);
                    var rcSpeed = LtMcAxis.set_conspeed(axis.Channel, speed);
                    var rcMove = LtMcAxis.con_pmove(axis.Channel, pulses * sign);
                    return (rcSpeed, rcMove, $"偏移={axis.HomeOffset:0.###}{axis.UnitText}");
                });
                if (!move.Success)
                    return move;

                await WaitStoppedAsync(axis, TimeSpan.FromSeconds(10), ct);
                notes.Append($"，已偏移 {axis.HomeOffset:0.###}{axis.UnitText}");
            }
        }

        try
        {
            if (!await _gate.WaitAsync(GateTimeout, ct))
                return MotionResult.Fail(
                    $"轴「{axis.DisplayName}」回零后位置清零未执行：等待运动指令通道超过 {GateTimeout.TotalSeconds:0} 秒");

            try
            {
                var rc = LtMcAxis.reset_pos(axis.Channel);
                if (rc < 0)
                    return MotionResult.Fail($"轴「{axis.DisplayName}」回零后位置清零失败，返回 {rc}");
            }
            finally
            {
                _gate.Release();
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return MotionResult.Fail($"轴「{axis.DisplayName}」回零后位置清零异常：{ex.GetType().Name} - {ex.Message}");
        }

        notes.Append("，坐标已清零");
        return MotionResult.Ok(notes.ToString());
    }

    private static async Task WaitStoppedAsync(AxisConfig axis, TimeSpan timeout, CancellationToken ct)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.Elapsed < timeout)
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(30, ct);
            if (!IsMovingSync(axis))
                return;
        }
    }

    /// <summary>原点单方向搜索的结果。</summary>
    private enum HomeSearchOutcome
    {
        /// <summary>找到原点。</summary>
        Found,

        /// <summary>走到挡路的限位 / 运动停住，本方向没找到。</summary>
        EndOfTravel,

        /// <summary>报警，必须停。</summary>
        Alarm,

        /// <summary>下发或查询异常，必须停。</summary>
        Error,

        /// <summary>本方向搜索超时。</summary>
        Timeout
    }

    private static int ToPulseDirection(int engineeringDirection, bool invert)
        => ((engineeringDirection >= 0) ^ invert) ? 1 : -1;

    /// <summary>该状态是否“压在该侧限位上”（含双限位同时有效）。</summary>
    private static bool IsOnLimitSide(AxisLimitState state, int side)
        => side < 0
            ? state is AxisLimitState.Negative or AxisLimitState.Both
            : state is AxisLimitState.Positive or AxisLimitState.Both;

    private static AxisLimitState ReadLimitStateSync(AxisConfig axis)
    {
        try
        {
            return AxisLimitRules.FromCheckLimitResult(
                NativeCardGate.RunSync(() => LtMcAxis.check_limit(axis.Channel)));
        }
        catch
        {
            return AxisLimitState.Unknown;
        }
    }

    private static bool IsMovingSync(AxisConfig axis)
    {
        try
        {
            return NativeCardGate.RunSync(() => LtMcAxis.check_done(axis.Channel)) > 0;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// 回零/找原点途中遇到软件急停时的补停：记录返回码与异常，失败信息随结果返回给界面。
    /// 补停失败不改变"立即中止回零"的控制流，但必须让操作员看到停轴是否真的成功。
    /// </summary>
    private static string? EmergencyStopHomingAxis(AxisConfig axis, string context)
    {
        try
        {
            var rc = LtMcAxis.sudden_stop(axis.Channel);
            if (rc >= 0)
            {
                MotorSafetyHub.WriteLog($"[{axis.DisplayName}] {context}：补发 sudden_stop(#{axis.Channel}) 成功，rc={rc}");
                return null;
            }
            var msg = $"补发 sudden_stop(#{axis.Channel}) 失败，rc={rc}";
            MotorSafetyHub.WriteLog($"!!! [{axis.DisplayName}] {context}：{msg}——请立即拍硬件急停");
            return msg;
        }
        catch (Exception ex)
        {
            var msg = $"补发 sudden_stop(#{axis.Channel}) 异常：{ex.GetType().Name} - {ex.Message}";
            MotorSafetyHub.WriteLog($"!!! [{axis.DisplayName}] {context}：{msg}——请立即拍硬件急停");
            return msg;
        }
    }

    /// 停止指定轴；emergency=true 走厂商急停调用。
    public async Task<MotionResult> StopAsync(string key, bool emergency)
    {
        var axis = Get(key);
        if (axis is null)
            return MotionResult.Fail($"未找到轴：{key}");
        if (!IsReady)
            return MotionResult.Fail("运动控制卡未就绪（模拟模式）");

        if (!await _gate.WaitAsync(GateTimeout).ConfigureAwait(false))
            return MotionResult.Fail(
                $"轴「{axis.DisplayName}」停止未执行：等待运动指令通道超过 {GateTimeout.TotalSeconds:0} 秒");
        try
        {
            var rc = emergency
                ? LtMcAxis.sudden_stop(axis.Channel)
                : LtMcAxis.decel_stop(axis.Channel);
            return rc >= 0
                ? MotionResult.Ok($"轴「{axis.DisplayName}」已{(emergency ? "急停" : "缓停")}")
                : MotionResult.Fail($"轴「{axis.DisplayName}」停止失败，返回 {rc}");
        }
        catch (Exception ex)
        {
            return MotionResult.Fail($"停止异常：{ex.GetType().Name} - {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// 读速度状态（调试页用）：常速设置、梯形四参数、当前实际速度 get_rate。
    /// </summary>
    public async Task<AxisSpeedState> ReadSpeedStateAsync(string key)
    {
        var axis = Get(key);
        if (axis is null)
            return AxisSpeedState.Fail("未找到轴");

        if (!IsReady || axis.Channel is < 1 or > MotorConfigValidator.MaxChannel)
            return AxisSpeedState.Fail("运动控制卡未就绪（模拟模式）");

        try
        {
            return await NativeCardGate.RunAsync(() =>
            {
                var conspeed = LtMcAxis.get_conspeed(axis.Channel);
                var rate = LtMcAxis.get_rate(axis.Channel);
                var rc = LtMcAxis.get_profile(axis.Channel, out var vl, out var vh, out var ad, out var dc);
                return new AxisSpeedState(true, conspeed, vl, vh, ad, dc, rate,
                    rc < 0 ? $"get_profile 返回 {rc}" : "");
            }).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            return AxisSpeedState.Fail($"{ex.GetType().Name} - {ex.Message}");
        }
    }

    /// 读取轴当前位置（μm），返回 (是否成功, 位置)。
    public async Task<(bool Ok, double Position)> ReadPositionAsync(string key)
    {
        var axis = Get(key);
        if (axis is null || !IsReady || axis.Channel is < 1 or > MotorConfigValidator.MaxChannel)
            return (false, 0.0);

        try
        {
            var (rc, pulses) = await NativeCardGate.RunAsync(() =>
            {
                var result = LtMcAxis.get_abs_pos(axis.Channel, out var value);
                return (result, value);
            }).ConfigureAwait(false);
            return rc >= 0 ? (true, axis.ToUnits(pulses)) : (false, 0.0);
        }
        catch
        {
            return (false, 0.0);
        }
    }

    /// 读取轴的正负限位/原点状态；读不到时按 fail-closed 处理。
    public async Task<AxisLimitState> ReadLimitStateAsync(string key)
    {
        var axis = Get(key);
        if (axis is null || !IsReady || axis.Channel is < 1 or > MotorConfigValidator.MaxChannel)
            return AxisLimitState.Unknown;

        try
        {
            var raw = await NativeCardGate.RunAsync(() => LtMcAxis.check_limit(axis.Channel)).ConfigureAwait(false);
            return AxisLimitRules.FromCheckLimitResult(raw);
        }
        catch
        {
            return AxisLimitState.Unknown;
        }
    }

    /// 读取轴报警状态；读不到返回 null（fail-closed）。
    public async Task<bool?> ReadAlarmAsync(string key)
    {
        var axis = Get(key);
        if (axis is null || !IsReady || axis.Channel is < 1 or > MotorConfigValidator.MaxChannel)
            return null;

        try
        {
            var rc = await NativeCardGate.RunAsync(() => LtMcAxis.check_alarm(axis.Channel)).ConfigureAwait(false);
            return rc > 0;
        }
        catch
        {
            return null;
        }
    }

    /// 读取轴是否正在运动；读不到返回 null（fail-closed）。
    public async Task<bool?> IsMovingAsync(string key)
    {
        var axis = Get(key);
        if (axis is null || !IsReady || axis.Channel is < 1 or > MotorConfigValidator.MaxChannel)
            return null;

        try
        {
            var rc = await NativeCardGate.RunAsync(() => LtMcAxis.check_done(axis.Channel)).ConfigureAwait(false);
            return rc > 0; // 1=运动中 0=停止 <0=错误
        }
        catch
        {
            return null;
        }
    }

    /// <summary>读取 get_last_err() 并翻译成中文，拼在失败信息后面便于现场定位。</summary>
    private static string DescribeLastError()
    {
        try
        {
            var code = LtMcAxis.get_last_err();
            if (code == 0)
                return "｜get_last_err()=0（无错误记录）";

            var u = unchecked((uint)code);
            return $"｜0x{u:X8} — {AwgWpf.Services.MotionCardErrorCodes.Describe(u)}";
        }
        catch
        {
            return "";
        }
    }

    /// <summary>
    /// 移动前置检查：就绪 / 轴号 / 精度标定 / 报警 / 硬件限位（按方向）/ 运动中 / 软限位。
    /// </summary>
    /// <param name="axis">目标轴。</param>
    /// <param name="sign">本次下发给控制卡的脉冲方向（+1 正向 / -1 负向，已按 InvertDirection 取反）。</param>
    /// <param name="distance">相对位移（工程单位）；null = 连续点动，只按方向校验软限位边界。</param>
    /// <param name="limitState">读到的硬件限位状态，供成功信息追加“双侧限位”提示。</param>
    /// <param name="blockOnLimit">
    /// true = 压向已触发限位的方向直接拒绝（点动用）；
    /// false = 只提示不拦截，照常下发（耦合位置等定点移动，与原工程一致，由控制卡 EL 保护）。
    /// </param>
    private MotionResult Precheck(AxisConfig axis, int sign, double? distance, out AxisLimitState limitState,
        bool blockOnLimit = true)
    {
        limitState = AxisLimitState.Unknown;

        if (MotionHub.IsEmergencyStop)
            return MotionResult.Fail($"轴「{axis.DisplayName}」：软件急停已生效，请先「急停复位」");

        if (!IsReady)
            return MotionResult.Fail("运动控制卡未就绪（模拟模式），未下发运动指令");
        if (axis.Channel is < 1 or > MotorConfigValidator.MaxChannel)
            return MotionResult.Fail($"轴「{axis.DisplayName}」轴号无效：{axis.Channel}（需 1~16）");
        if (!axis.IsCalibrated)
        {
            var missing = axis.Kind == AxisKind.Rotary ? "减速比" : "导程";
            return MotionResult.Fail($"轴「{axis.DisplayName}」未标定（缺{missing}），已禁止点动");
        }

        // 硬件状态前置检查：报警 / 限位 / 仍在运动中（手册提示运动中新指令会被抛弃）。
        // 安全状态查询失败时 fail-closed，不能带着未知状态继续下发运动。
        try
        {
            if (LtMcAxis.check_alarm(axis.Channel) > 0)
                return MotionResult.Fail($"轴「{axis.DisplayName}」处于报警状态，已禁止点动");

            // 限位按方向判断：正限位只拦正向、负限位只拦负向，反向必须能走（脱离限位）；
            // 正负同时有效（2）按原工程约定不拦，交控制卡 EL 输入做方向保护。
            // 原工程 frmMain 的定点移动（ConPmove）根本不查限位，所以 blockOnLimit=false 时只提示不拦。
            limitState = AxisLimitRules.FromCheckLimitResult(LtMcAxis.check_limit(axis.Channel));
            if (blockOnLimit)
            {
                var limitBlock = BlockedByLimit(axis, limitState, sign);
                if (limitBlock is not null)
                    return limitBlock;
            }

            if (LtMcAxis.check_done(axis.Channel) > 0)
                return MotionResult.Fail($"轴「{axis.DisplayName}」仍在运动中，请等停止后再点动");
        }
        catch (Exception ex)
        {
            return MotionResult.Fail(
                $"轴「{axis.DisplayName}」安全状态查询失败，已拒绝运动：{ex.GetType().Name} - {ex.Message}");
        }

        // 软限位：正/负两侧都校验，同样只拦“往界外走”的方向，反向永远放行
        if (axis.Limit.Enabled)
        {
            var pos = ReadPositionAsync(axis.Key).GetAwaiter().GetResult();
            if (pos.Ok)
            {
                if (distance is { } delta)
                {
                    var target = pos.Position + delta;
                    if (target < axis.Limit.Min || target > axis.Limit.Max)
                    {
                        var escape = target > axis.Limit.Max ? "负向" : "正向";
                        return MotionResult.Fail(
                            $"轴「{axis.DisplayName}」超出软限位：目标 {target:0.###} 不在 [{axis.Limit.Min:0.###}, {axis.Limit.Max:0.###}]（可{escape}移动）");
                    }
                }
                else if (sign > 0 && pos.Position >= axis.Limit.Max)
                {
                    return MotionResult.Fail(
                        $"轴「{axis.DisplayName}」已在软限位上限 {axis.Limit.Max:0.###}，已阻止正向点动（可负向移动）");
                }
                else if (sign < 0 && pos.Position <= axis.Limit.Min)
                {
                    return MotionResult.Fail(
                        $"轴「{axis.DisplayName}」已在软限位下限 {axis.Limit.Min:0.###}，已阻止负向点动（可正向移动）");
                }
            }
        }

        return MotionResult.Ok();
    }

    /// <summary>
    /// 硬件限位方向拦截：只禁止“继续压向已触发限位”的方向，反方向（脱离限位）放行。
    /// 例：正限位有效时，正向点动拒绝、负向点动照常下发。
    /// 正负同时有效（2）不在拦截范围内，见 <see cref="AxisLimitRules.BlocksDirection"/>。
    /// </summary>
    private static MotionResult? BlockedByLimit(AxisConfig axis, AxisLimitState state, int sign)
    {
        if (!state.BlocksDirection(sign))
            return null;

        var direction = sign > 0 ? "正向" : "负向";
        var escape = sign > 0 ? "负向" : "正向";
        return MotionResult.Fail(
            $"轴「{axis.DisplayName}」{state.Describe()}已触发，已阻止{direction}点动；可{escape}点动脱离限位");
    }

    /// <summary>
    /// 限位相关提示追加到成功信息里（不阻断运动）：
    /// · 正负限位同时有效（2）：原工程也是忽略的（frmMain 用 Math.Abs(CheckLimit(...)) == 1 判断单侧限位）；
    /// · blockedButSent：本次是往已触发限位方向下发，按原工程逻辑照常下发，由控制卡 EL 输入保护。
    /// </summary>
    private static MotionResult WithLimitWarning(MotionResult result, AxisLimitState limitState,
        bool blockedButSent = false)
    {
        if (!result.Success)
            return result;

        if (blockedButSent)
            return MotionResult.Ok(
                result.Message + "｜注意：该方向限位已触发，已按原工程逻辑照常下发（控制卡 EL 会保护）；" +
                "若轴不动请查限位开关/EL 电平逻辑");

        return limitState == AxisLimitState.Both
            ? MotionResult.Ok(result.Message + "｜注意：正负限位同时有效，已放行（轴不动请查 EL 接线/电平）")
            : result;
    }

    private async Task<MotionResult> RunAsync(string action, CancellationToken ct,
        Func<(int RcSpeed, int RcMove, string Detail)> body)
    {
        if (!await _gate.WaitAsync(GateTimeout, ct).ConfigureAwait(false))
            return MotionResult.Fail(
                $"{action} 未执行：等待运动指令通道超过 {GateTimeout.TotalSeconds:0} 秒（上一条指令仍未结束）");
        try
        {
            var (rcSpeed, rcMove, detail) = body();
            if (rcSpeed < 0)
                return MotionResult.Fail($"{action} 设置速度失败，返回 {rcSpeed}{DescribeLastError()}");
            if (rcMove < 0)
                return MotionResult.Fail($"{action} 下发失败，返回 {rcMove}{DescribeLastError()}");

            return MotionResult.Ok($"{action} 已下发（{detail}）");
        }
        catch (DllNotFoundException)
        {
            return MotionResult.Fail("未找到 LtMcLv1P1.dll，请确认 native\\x86 已随程序复制");
        }
        catch (Exception ex)
        {
            return MotionResult.Fail($"{action} 异常：{ex.GetType().Name} - {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }
}
