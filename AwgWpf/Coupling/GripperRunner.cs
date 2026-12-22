using System.Diagnostics;
using AwgWpf.Io;
using AwgWpf.Motion;

namespace AwgWpf.Coupling;

/// <summary>
/// 电爪执行器：把原工程 `DZReset / DZOpen / DZClose` 的 IO 时序重写了一遍，并补上原工程缺的东西：
/// <list type="bullet">
/// <item>夹持/松开**先选步位**再脉冲运行（原工程两个函数一模一样，都没动步1/步2）</item>
/// <item>所有等待都有**超时**（原工程是死循环 while(true)，信号不来就永远卡住）</item>
/// <item>报警/超时/无到位信号都返回失败并写日志（原工程弹个框就继续）</item>
/// <item>没配到位信号时用固定等待，不至于完全不能跑</item>
/// </list>
/// </summary>
public static class GripperRunner
{
    /// <summary>电爪动作。</summary>
    public enum GripperAction
    {
        /// <summary>使能复位（上电后先做一次）。</summary>
        Reset = 0,

        /// <summary>夹持。</summary>
        Clamp = 1,

        /// <summary>松开/张开。</summary>
        Release = 2,

        /// <summary>回零。</summary>
        Home = 3
    }

    /// 夹爪动作的中文说明。
    public static string ActionText(GripperAction action) => action switch
    {
        GripperAction.Reset => "使能复位",
        GripperAction.Clamp => "夹持",
        GripperAction.Release => "松开",
        _ => "回零"
    };

    public static GripperAction? ParseAction(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0)
            return null;

        if (value.Contains("复位") || value.Contains("使能") || value.Equals("reset", StringComparison.OrdinalIgnoreCase))
            return GripperAction.Reset;
        if (value.Contains("夹") || value.Contains("合") || value.Contains("close", StringComparison.OrdinalIgnoreCase)
            || value.Contains("grip", StringComparison.OrdinalIgnoreCase))
            return GripperAction.Clamp;
        if (value.Contains("松") || value.Contains("张") || value.Contains("开") || value.Contains("放")
            || value.Contains("open", StringComparison.OrdinalIgnoreCase)
            || value.Contains("release", StringComparison.OrdinalIgnoreCase))
            return GripperAction.Release;
        if (value.Contains("回零") || value.Contains("零") || value.Equals("home", StringComparison.OrdinalIgnoreCase))
            return GripperAction.Home;

        return null;
    }

    /// <summary>电爪当前状态（供页面显示）。</summary>
    public sealed record GripperState(bool? Running, bool? Done, bool? Alarm, bool? ResetDone, bool? Enabled,
        string Detail);

    /// <summary>执行一次电爪动作。</summary>
    public static async Task<MotionResult> RunAsync(GripperProfile profile, GripperAction action,
        CancellationToken ct = default)
    {
        var watch = Stopwatch.StartNew();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "电爪" : profile.Name;

        MotionResult Fail(string message)
        {
            GripperLog.Write($"!!! {message}");
            return MotionResult.Fail(message);
        }

        if (!MachineOperationCoordinator.TryAcquire("电爪", MachineOperationKind.Automation,
                out var operation, out var busyReason))
            return Fail(busyReason);
        using var operationScope = operation!;

        if (!profile.Enabled)
            return Fail($"电爪「{name}」已停用（到「耦合设置 → 电爪设置」里勾启用）");

        if (!IoHub.Service.IsReady)
            return Fail("运动控制卡未就绪（模拟模式）：电爪的 IO 下发不了");

        var actionText = ActionText(action);
        GripperLog.Write($"=== 电爪「{name}」{actionText} 开始 ===");

        try
        {
            switch (action)
            {
                case GripperAction.Reset:
                    return await ResetCoreAsync(profile, name, watch, ct).ConfigureAwait(false);
                case GripperAction.Home:
                    return await HomeCoreAsync(profile, name, watch, ct).ConfigureAwait(false);
                default:
                    return await MoveCoreAsync(profile, name, action, watch, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            GripperLog.Write($"=== 电爪「{name}」{actionText} 已取消（{watch.ElapsedMilliseconds} ms） ===");
            try
            {
                await OutputAsync(profile.OutRun, false).ConfigureAwait(false);
            }
            catch
            {
                // 停不下来也不掩盖原始原因
            }

            return MotionResult.Fail($"电爪「{name}」{actionText} 已取消");
        }
        catch (Exception ex)
        {
            GripperLog.Write($"=== 电爪「{name}」{actionText} 异常：{ex.GetType().Name} - {ex.Message} ===");
            return MotionResult.Fail($"电爪「{name}」{actionText} 异常：{ex.GetType().Name} - {ex.Message}");
        }
    }

    // ---------------- 具体动作 ----------------

    private static async Task<MotionResult> ResetCoreAsync(GripperProfile p, string name, Stopwatch watch,
        CancellationToken ct)
    {
        // 原工程 DZReset：复位脉冲 → 使能 → 等 2s → 选步1 → 回零脉冲 → 等到位
        var reset = await PulseAsync(p.OutReset, p.ResetPulseMs, ct).ConfigureAwait(false);
        if (!reset.Success)
            return reset;

        var enable = await OutputAsync(p.OutEnable, true).ConfigureAwait(false);
        if (!enable.Success)
            return enable;

        GripperLog.Write($"   复位脉冲完成，已使能，等 {p.EnableWaitMs}ms");
        await Task.Delay(Math.Max(0, p.EnableWaitMs), ct).ConfigureAwait(false);

        if (p.RequireEnableFeedback && !string.IsNullOrWhiteSpace(p.InEnable))
        {
            var enabled = await ReadInputAsync(p.InEnable).ConfigureAwait(false);
            if (enabled is null)
                GripperLog.Write($"   注意：读不到「{p.InEnable}」输入，跳过使能检查");
            else if (!enabled.Value)
                return MotionResult.Fail($"电爪「{name}」使能后 {p.EnableWaitMs}ms 仍没读到「{p.InEnable}」= 有效：检查使能输出接线/极性");
        }

        // 选步位（原工程这里是步1=开、步2=关，固定选步1）
        var step = await SetStepAsync(p, code: 0).ConfigureAwait(false);   // 复位后回到 0 位（都不选）
        if (!step.Success)
            return step;

        var home = await PulseAsync(p.OutHome, p.ResetPulseMs, ct).ConfigureAwait(false);
        if (!home.Success)
            return home;

        var waited = await WaitForCompletionAsync(p, ReadInputAsync, p.HomeTimeoutMs, ct).ConfigureAwait(false);
        if (!waited.Success)
            return waited;

        await Task.Delay(Math.Max(0, p.SettleMs), ct).ConfigureAwait(false);
        var text = $"电爪「{name}」使能复位完成（{watch.ElapsedMilliseconds} ms）";
        GripperLog.Write($"=== {text} ===");
        return MotionResult.Ok(text);
    }

    private static async Task<MotionResult> HomeCoreAsync(GripperProfile p, string name, Stopwatch watch,
        CancellationToken ct)
    {
        var home = await PulseAsync(p.OutHome, p.ResetPulseMs, ct).ConfigureAwait(false);
        if (!home.Success)
            return home;

        var waited = await WaitForCompletionAsync(p, ReadInputAsync, p.HomeTimeoutMs, ct).ConfigureAwait(false);
        if (!waited.Success)
            return waited;

        await Task.Delay(Math.Max(0, p.SettleMs), ct).ConfigureAwait(false);
        var text = $"电爪「{name}」回零完成（{watch.ElapsedMilliseconds} ms）";
        GripperLog.Write($"=== {text} ===");
        return MotionResult.Ok(text);
    }

    private static async Task<MotionResult> MoveCoreAsync(GripperProfile p, string name, GripperAction action,
        Stopwatch watch, CancellationToken ct)
    {
        var clamp = action == GripperAction.Clamp;
        var code = ((clamp ? p.ClampCode : p.ReleaseCode) & 3);

        // 先选步位（原工程缺的就是这一步）
        var step = await SetStepAsync(p, code).ConfigureAwait(false);
        if (!step.Success)
            return step;

        await Task.Delay(Math.Max(0, p.SettleMs), ct).ConfigureAwait(false);

        // 脉冲「运行」：拉低 → 等 gap → 拉高 → 等 pulse → 拉低
        var down = await OutputAsync(p.OutRun, false).ConfigureAwait(false);
        if (!down.Success)
            return down;

        await Task.Delay(Math.Max(0, p.RunGapMs), ct).ConfigureAwait(false);

        var up = await OutputAsync(p.OutRun, true).ConfigureAwait(false);
        if (!up.Success)
            return up;

        await Task.Delay(Math.Max(0, p.RunPulseMs), ct).ConfigureAwait(false);

        var off = await OutputAsync(p.OutRun, false).ConfigureAwait(false);
        if (!off.Success)
            return off;

        GripperLog.Write($"   {ActionText(action)}：步位={GripperProfile.CodeText(code)}，已脉冲运行");

        var waited = await WaitForCompletionAsync(p, ReadInputAsync, p.MoveTimeoutMs, ct).ConfigureAwait(false);
        if (!waited.Success)
            return waited;

        await Task.Delay(Math.Max(0, p.SettleMs), ct).ConfigureAwait(false);

        var text = $"电爪「{name}」{ActionText(action)}完成（{watch.ElapsedMilliseconds} ms）";
        GripperLog.Write($"=== {text} ===");
        return MotionResult.Ok(text);
    }

    // ---------------- 时序辅助 ----------------

    /// <summary>脉冲一个输出：开 → 等 ms → 关。</summary>
    private static async Task<MotionResult> PulseAsync(string functionName, int pulseMs, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(functionName))
            return MotionResult.Ok("（未配置，跳过）");

        var on = await OutputAsync(functionName, true).ConfigureAwait(false);
        if (!on.Success)
            return on;

        await Task.Delay(Math.Max(20, pulseMs), ct).ConfigureAwait(false);

        var off = await OutputAsync(functionName, false).ConfigureAwait(false);
        return off;
    }

    /// <summary>
    /// 选步位：按编码写两个输出（bit0 = 步1，bit1 = 步2）。
    /// 顺序先关掉不该亮的、再点亮该亮的。
    /// </summary>
    public static async Task<MotionResult> SetStepAsync(GripperProfile p, int code)
    {
        if (string.IsNullOrWhiteSpace(p.OutStep1) && string.IsNullOrWhiteSpace(p.OutStep2))
            return MotionResult.Ok("（未配置步位，跳过）");

        var wantStep1 = (code & 1) != 0;
        var wantStep2 = (code & 2) != 0;

        // 把实际落到哪个卡/位写出来：现场“松开不动”最可能就是这两路没配或配错
        GripperLog.Write($"   步位={GripperProfile.CodeText(code)}：" +
                         $"步1={DescribeOutput(p.OutStep1)}(要求{(wantStep1 ? "开" : "关")})，" +
                         $"步2={DescribeOutput(p.OutStep2)}(要求{(wantStep2 ? "开" : "关")})");

        if (!wantStep1 && !string.IsNullOrWhiteSpace(p.OutStep1))
        {
            var off1 = await OutputAsync(p.OutStep1, false).ConfigureAwait(false);
            if (!off1.Success)
                return off1;
        }

        if (!wantStep2 && !string.IsNullOrWhiteSpace(p.OutStep2))
        {
            var off2 = await OutputAsync(p.OutStep2, false).ConfigureAwait(false);
            if (!off2.Success)
                return off2;
        }

        if (wantStep1 && !string.IsNullOrWhiteSpace(p.OutStep1))
        {
            var on1 = await OutputAsync(p.OutStep1, true).ConfigureAwait(false);
            if (!on1.Success)
                return on1;
        }

        if (wantStep2 && !string.IsNullOrWhiteSpace(p.OutStep2))
        {
            var on2 = await OutputAsync(p.OutStep2, true).ConfigureAwait(false);
            if (!on2.Success)
                return on2;
        }

        return MotionResult.Ok($"步位={GripperProfile.CodeText(code)}");
    }

    /// <summary>
    /// 等一次动作完成。核心是**先等动作真的启动**，再等「到位」：
    /// <para>
    /// 现场 11:21 的日志就是缺了这一步：上一位置留下的「到位」还是有效、「运行」又是无效，
    /// 于是脉冲后第一次读就判定“已完成”，305ms 就返回去了，电爪根本没动就被当成成功。
    /// </para>
    /// </summary>
    public static async Task<MotionResult> WaitForCompletionAsync(
        GripperProfile p,
        Func<string?, Task<bool?>> read,
        int timeoutMs,
        CancellationToken ct = default)
    {
        var hasRun = !string.IsNullOrWhiteSpace(p.InRun);
        var hasDone = !string.IsNullOrWhiteSpace(p.InDone);

        if (!hasRun && !hasDone)
        {
            var fixedWait = Math.Clamp(p.NoDoneWaitMs, 50, 60000);
            GripperLog.Write($"   没配运行/到位信号，固定等 {fixedWait}ms");
            await Task.Delay(fixedWait, ct).ConfigureAwait(false);
            return MotionResult.Ok("（按固定等待）");
        }

        var watch = Stopwatch.StartNew();
        var limit = Math.Max(500, timeoutMs);
        var startLimit = Math.Clamp(p.StartTimeoutMs, 200, 10000);
        var grace = Math.Clamp(p.AlarmGraceMs, 0, 5000);
        var confirmNeeded = Math.Clamp(p.AlarmConfirmCount, 1, 20);
        var tracker = new AlarmTracker(grace, confirmNeeded);
        var checkAlarm = p.AbortOnAlarm && !p.IgnoreAlarm && !string.IsNullOrWhiteSpace(p.InAlarm);

        // 先把脉冲后的反馈打出来：现场一眼能看出是“信号在抖”“到位是旧的”还是“真报警”
        var firstRun = hasRun ? await read(p.InRun).ConfigureAwait(false) : null;
        var firstDone = hasDone ? await read(p.InDone).ConfigureAwait(false) : null;
        var firstAlarm = checkAlarm ? await read(p.InAlarm).ConfigureAwait(false) : null;
        GripperLog.Write($"   起始反馈：运行={Flag(firstRun)} 到位={Flag(firstDone)} " +
                         (checkAlarm ? $"不报警={Flag(firstAlarm)}（_ = 读不到/未配置）" : "报警输入=不检查"));

        var started = false;
        var lastRun = firstRun;
        var lastDone = firstDone;

        while (watch.ElapsedMilliseconds < limit)
        {
            ct.ThrowIfCancellationRequested();

            var running = hasRun ? await read(p.InRun).ConfigureAwait(false) : false;
            var done = hasDone ? await read(p.InDone).ConfigureAwait(false) : null;
            lastRun = running;
            lastDone = done;

            if (hasRun && running is null)
            {
                // 读不到输入（没配置卡号/位号）：退化成固定等待，避免死等
                var wait = Math.Clamp(p.NoDoneWaitMs, 50, 60000);
                GripperLog.Write($"   读不到「{p.InRun}」，改固定等 {wait}ms");
                await Task.Delay(wait, ct).ConfigureAwait(false);
                return MotionResult.Ok("（按固定等待）");
            }

            if (!started)
            {
                if (MotionStarted(running, done))
                {
                    started = true;
                    GripperLog.Write($"   动作已启动（运行={Flag(running)} 到位={Flag(done)}，{watch.ElapsedMilliseconds}ms）");
                }
                else if (watch.ElapsedMilliseconds >= startLimit)
                {
                    GripperLog.Write($"   {startLimit}ms 内没检测到动作启动（运行={Flag(running)} 到位={Flag(done)}）：" +
                                     "脉冲没被接受 / 步位编码不对 / 使能没加上");
                    return MotionResult.Fail(
                        $"电爪没动：{startLimit}ms 内「运行」一直是无效、「到位」一直是有效（是上一个位置的旧信号）。" +
                        "请依次检查 ①「使能复位」是否先做过 ②「夹持/松开步位」编码对不对（4 种都试一下）" +
                        " ③「运行脉冲」是否太短（给 100~200ms） ④到位/运行信号是否接反；" +
                        "实在没有反馈就把这两个输入留空，走固定等待");
                }
            }
            else if (running is false or null)
            {
                if (!hasDone)
                    return MotionResult.Ok("（运行结束，未配到位信号）");

                if (done is true)
                    return MotionResult.Ok("（到位）");

                if (done is null)
                {
                    var wait = Math.Clamp(p.NoDoneWaitMs, 50, 60000);
                    GripperLog.Write($"   读不到「{p.InDone}」，改固定等 {wait}ms");
                    await Task.Delay(wait, ct).ConfigureAwait(false);
                    return MotionResult.Ok("（按固定等待）");
                }

                if (!p.RequireDone)
                    return MotionResult.Ok("（运行结束，不要求到位）");
            }

            // 报警只在「动作已启动 + 运行结束」之后才判：电爪运动过程中「不报警/就绪」本来就会失效
            var motionDone = started && (!hasRun || running is false);
            if (checkAlarm && motionDone)
            {
                var alarm = await read(p.InAlarm).ConfigureAwait(false);
                var previousHits = tracker.Hits;
                var verdict = tracker.Step(alarm, watch.ElapsedMilliseconds);
                if (verdict == AlarmTracker.Verdict.Alarm)
                {
                    GripperLog.Write($"   报警：输入「{p.InAlarm}」连续 {tracker.Hits} 次无效（已过 {grace}ms 宽限）");
                    return MotionResult.Fail($"电爪报警（「{p.InAlarm}」连续 {tracker.Hits} 次无效）：" +
                                             "请点「使能复位」复位后再试；若该输入其实没接，到「电爪设置」勾「忽略报警输入」");
                }

                if (verdict == AlarmTracker.Verdict.Recovered)
                    GripperLog.Write($"   「{p.InAlarm}」恢复有效（之前 {previousHits} 次无效，属抖动，继续）");
            }

            await Task.Delay(50, ct).ConfigureAwait(false);
        }

        var reason = started
            ? $"等「到位」超时（{limit}ms）：运行={Flag(lastRun)} 到位={Flag(lastDone)}"
            : $"等动作启动超时（{startLimit}ms）：运行={Flag(lastRun)} 到位={Flag(lastDone)}";
        return MotionResult.Fail($"电爪{reason} → 检查 ①到位信号接线/极性 ②电爪是否被工件卡住 " +
                                 "③「到位超时」/「启动超时」是否给太短");
    }

    /// <summary>动作启动的判据：运行变有效，或「到位」先落下去（不再是上一个位置的旧信号）。</summary>
    public static bool MotionStarted(bool? running, bool? done) => running is true || done is false;

    private static string Flag(bool? value) => value is null ? "_" : value.Value ? "有效" : "无效";

    /// <summary>
    /// 报警判定：脉冲后先给 <c>graceMs</c> 宽限，之后要连续 <c>confirmNeeded</c> 次无效才算真报警。
    /// 单独拆出来是为了能离线自测（现场 11:12 那次就是被“脉冲后立刻读”坑掉的）。
    /// </summary>
    public sealed class AlarmTracker(int graceMs, int confirmNeeded)
    {
        private int _hits;

        public int Hits => _hits;

        public enum Verdict
        {
            /// <summary>暂时没事（宽限内 / 还没连续够）。</summary>
            Ok = 0,

            /// <summary>读到了抖动后又恢复。</summary>
            Recovered = 1,

            /// <summary>判定为报警。</summary>
            Alarm = 2
        }

        public Verdict Step(bool? alarmActive, long elapsedMs)
        {
            if (alarmActive is null)
                return Verdict.Ok;                 // 读不到就当没报警

            if (alarmActive.Value)
            {
                var recovered = _hits > 0;
                _hits = 0;
                return recovered ? Verdict.Recovered : Verdict.Ok;
            }

            _hits++;
            if (elapsedMs < Math.Max(0, graceMs))
                return Verdict.Ok;                 // 宽限期内不算

            return _hits >= Math.Max(1, confirmNeeded) ? Verdict.Alarm : Verdict.Ok;
        }
    }

    /// <summary>把一个功能名的实际落点描述出来（卡/位/极性/是否配置），用于日志诊断。</summary>
    public static string DescribeOutput(string? functionName)
    {
        if (string.IsNullOrWhiteSpace(functionName))
            return "（空）";

        var config = IoHub.Store.Load().FirstOrDefault(f =>
            f.IsOutput &&
            (string.Equals(f.Name, functionName, StringComparison.OrdinalIgnoreCase)
             || string.Equals(f.Key, functionName, StringComparison.OrdinalIgnoreCase)));

        if (config is null)
            return $"「{functionName}」在 IO 设置里找不到";
        if (!config.IsConfigured)
            return $"「{config.Name}」未配置卡号/位号";
        if (!config.Enabled)
            return $"「{config.Name}」已停用";

        return $"「{config.Name}」=卡{config.Card}位{config.Bit} {config.LevelText}电平有效";
    }

    /// <summary>
    /// 回读卡上的输出状态，把几个关键点位“到底通没通”列出来。
    /// 这是区分「点位配错」和「线没接」的关键：卡上 bit 变了而电爪不动 = 线的问题。
    /// </summary>
    public static async Task<string> ReadOutputMaskTextAsync(GripperProfile p)
    {
        if (!IoHub.Service.IsReady)
            return "读不到输出状态（运动控制卡未就绪）";

        var configs = IoHub.Store.Load().Where(f => f.IsOutput && f.IsConfigured && f.Enabled).ToList();
        if (configs.Count == 0)
            return "IO 设置里没有已配置的输出";

        var cards = configs.Select(c => c.Card).Distinct().OrderBy(c => c).ToList();
        var masks = new Dictionary<int, int>();
        foreach (var card in cards)
        {
            var (ok, mask) = await IoHub.Service.ReadOutputsAsync(card).ConfigureAwait(false);
            if (ok)
                masks[card] = mask;
        }

        var parts = new List<string>();
        foreach (var (name, key) in new[]
                 {
                     ("步1", p.OutStep1), ("步2", p.OutStep2), ("运行", p.OutRun),
                     ("复位", p.OutReset), ("使能", p.OutEnable), ("回零", p.OutHome)
                 })
        {
            var config = configs.FirstOrDefault(c =>
                string.Equals(c.Name, key, StringComparison.OrdinalIgnoreCase)
                || string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));

            if (config is null)
            {
                parts.Add($"{name}=—");
                continue;
            }

            if (!masks.TryGetValue(config.Card, out var mask))
            {
                parts.Add($"{name}=?");
                continue;
            }

            var bit = (mask >> (config.Bit - 1)) & 1;
            parts.Add($"{name}={(bit == 1 ? "通" : "断")}");
        }

        return "卡上输出：" + string.Join("  ", parts);
    }

    /// <summary>手动置一个输出（「电爪设置」页的 IO 测试台用）。</summary>
    public static Task<MotionResult> SetOutputByNameAsync(string? functionName, bool on)
        => OutputAsync(functionName ?? "", on);

    /// <summary>按功能名置输出（内部走 IoHub，带逻辑限位检查与极性处理）。</summary>
    private static async Task<MotionResult> OutputAsync(string functionName, bool on)
    {
        if (string.IsNullOrWhiteSpace(functionName))
            return MotionResult.Ok("（未配置，跳过）");

        var result = await IoHub.SetFunctionAsync(functionName, on).ConfigureAwait(false);
        return result.Success ? MotionResult.Ok(result.Message) : MotionResult.Fail(result.Message);
    }

    /// <summary>按功能名读输入：true = 有效（按 IO 设置里的“有效电平”判）。读不到返回 null。</summary>
    public static async Task<bool?> ReadInputAsync(string? functionName)
    {
        if (string.IsNullOrWhiteSpace(functionName))
            return null;

        var config = IoHub.Store.Load().FirstOrDefault(f =>
            !f.IsOutput &&
            (string.Equals(f.Name, functionName, StringComparison.OrdinalIgnoreCase)
             || string.Equals(f.Key, functionName, StringComparison.OrdinalIgnoreCase)));

        if (config is null || !config.IsConfigured)
            return null;

        var result = await IoHub.Service.ReadInputAsync(config.Channel).ConfigureAwait(false);
        if (!result.Success)
            return null;

        var highLevel = result.Value != 0;
        return config.ActiveLow ? !highLevel : highLevel;
    }

    /// <summary>读一整套状态（页面定时刷新用）。</summary>
    public static async Task<GripperState> ReadStateAsync(GripperProfile p, CancellationToken ct = default)
    {
        if (!IoHub.Service.IsReady)
            return new GripperState(null, null, null, null, null, "运动控制卡未就绪（模拟模式）");

        var running = await ReadInputAsync(p.InRun).ConfigureAwait(false);
        var done = await ReadInputAsync(p.InDone).ConfigureAwait(false);
        var alarm = await ReadInputAsync(p.InAlarm).ConfigureAwait(false);
        var reset = await ReadInputAsync(p.InReset).ConfigureAwait(false);
        var enabled = await ReadInputAsync(p.InEnable).ConfigureAwait(false);

        var text = $"运行={(running is null ? "—" : running.Value ? "是" : "否")}  " +
                   $"到位={(done is null ? "—" : done.Value ? "是" : "否")}  " +
                   $"报警={(alarm is null ? "—" : alarm.Value ? "无" : "有")}  " +
                   $"复位={(reset is null ? "—" : reset.Value ? "完成" : "未完")}";

        return new GripperState(running, done, alarm, reset, enabled, text);
    }

    /// <summary>IO 功能名候选（输出/输入分开）。</summary>
    public static IReadOnlyList<string> OutputNames()
        => IoHub.Store.Load().Where(f => f.IsOutput && f.Enabled).Select(f => f.Name).ToArray();

    public static IReadOnlyList<string> InputNames()
        => IoHub.Store.Load().Where(f => !f.IsOutput && f.Enabled).Select(f => f.Name).ToArray();
}
