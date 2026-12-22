using AwgWpf.Coupling;
using AwgWpf.Motion;

namespace AwgWpf.Motor;

/// <summary>逻辑限位检查结果。</summary>
public sealed record InterlockCheck(bool Allowed, string Reason)
{
    /// 允许通过的检查结果单例。
    public static InterlockCheck Pass { get; } = new(true, "");

    /// 构造拒绝结果（带原因）。
    public static InterlockCheck Block(string reason) => new(false, reason);
}

/// <summary>
/// 逻辑限位执行者：在“推气缸 / 动某根轴”之前检查规则的条件是否满足。
/// <para>
/// 规则可以有多个条件，用「且 / 或」组合：
/// 且 = 全部满足才允许（任一不满足就拦）；或 = 任一满足即允许（全不满足才拦）。
/// </para>
/// <para>
/// 判定原则（fail-safe）：读不到条件轴位置、参考位置不存在、规则没有条件等，一律**拦下**并说明原因。
/// </para>
/// </summary>
public static class AxisInterlockGuard
{
    /// <summary>检查“打开某个 IO 输出功能”是否被逻辑限位拦住。</summary>
    public static Task<InterlockCheck> CheckIoOutputAsync(string functionName, CancellationToken ct = default)
        => CheckAsync(
            rule => rule.TargetKind == InterlockTargetKind.IoOutput && NameEquals(rule.TargetName, functionName),
            $"IO 输出「{functionName}」",
            ct);

    /// <summary>检查“某根轴运动”是否被逻辑限位拦住。</summary>
    public static Task<InterlockCheck> CheckAxisMoveAsync(string axisKey, CancellationToken ct = default)
        => CheckAsync(
            rule => rule.TargetKind == InterlockTargetKind.Axis &&
                    (NameEquals(rule.TargetName, axisKey) || NameEquals(rule.TargetName, DisplayNameOf(axisKey))),
            DescribeAxis(axisKey),
            ct);

    private static async Task<InterlockCheck> CheckAsync(
        Func<AxisInterlockRule, bool> match,
        string action,
        CancellationToken ct)
    {
        var rules = AxisInterlockHub.ActiveRules;
        if (rules.Count == 0)
            return InterlockCheck.Pass;

        foreach (var rule in rules)
        {
            if (!match(rule))
                continue;

            var blockReason = await EvaluateRuleAsync(rule, ct).ConfigureAwait(false);
            if (blockReason is null)
                continue;

            var name = string.IsNullOrWhiteSpace(rule.Name) ? "逻辑限位" : $"「{rule.Name}」";
            var extra = string.IsNullOrWhiteSpace(rule.Message) ? "" : $"（{rule.Message}）";
            return InterlockCheck.Block($"逻辑限位{name}不满足：{blockReason}{extra}；已阻止{action}");
        }

        return InterlockCheck.Pass;
    }

    /// <summary>返回 null = 条件满足（允许动作）；否则返回不满足的原因。</summary>
    private static async Task<string?> EvaluateRuleAsync(AxisInterlockRule rule, CancellationToken ct)
    {
        if (rule.ConditionCount == 0)
            return "规则没有配置任何条件（请到「限位设置」里补条件）";

        var failures = new List<string>();
        var satisfiedCount = 0;

        foreach (var condition in rule.Conditions)
        {
            var failure = await EvaluateConditionAsync(rule, condition, ct).ConfigureAwait(false);
            if (failure is null)
                satisfiedCount++;
            else
                failures.Add(failure);
        }

        // 且：全部满足才放行
        if (rule.Combine == InterlockCombine.All)
        {
            if (failures.Count == 0)
                return null;

            return $"要求同时满足 {rule.ConditionCount} 个条件（且），未满足 " +
                   string.Join("；", failures);
        }

        // 或：任一满足即放行
        if (satisfiedCount > 0)
            return null;

        return $"要求满足任一个条件（或），但 {rule.ConditionCount} 个条件都不满足：" +
               string.Join("；", failures);
    }

    /// <summary>返回 null = 该条件满足；否则返回不满足的原因。</summary>
    private static async Task<string?> EvaluateConditionAsync(
        AxisInterlockRule rule,
        InterlockConditionItem condition,
        CancellationToken ct)
    {
        var service = MotionHub.Service;
        var axis = service.Get(condition.AxisKey)
                   ?? MotionHub.Axes.FirstOrDefault(a =>
                       string.Equals(a.DisplayName, condition.AxisKey, StringComparison.OrdinalIgnoreCase));

        if (axis is null)
            return $"条件轴「{condition.AxisKey}」不在 Motor.ini 中";

        if (rule.TargetKind == InterlockTargetKind.Axis &&
            string.Equals(rule.TargetName, axis.Key, StringComparison.OrdinalIgnoreCase))
            return null; // 自己保护自己没意义，直接当作满足

        var (ok, actual) = await Task.Run(() => service.ReadPositionAsync(axis.Key), ct).ConfigureAwait(false);
        if (!ok)
            return $"读不到「{axis.DisplayName}」当前位置（控制卡未就绪或轴号无效）";

        // 条件 = 在范围 / 不在范围：按 [下限, 上限] 坐标区间判断
        if (condition.IsRangeCondition)
        {
            var (min, max) = condition.NormalizedRange;
            var inRange = actual >= min && actual <= max;
            var rangeSatisfied = condition.Condition == InterlockCondition.InRange ? inRange : !inRange;
            if (rangeSatisfied)
                return null;

            var rangeText = $"[{min:0.###}, {max:0.###}]{axis.UnitText}";
            return condition.Condition == InterlockCondition.InRange
                ? $"要求 {axis.DisplayName} 在范围 {rangeText} 内，实际 {actual:0.###}{axis.UnitText}"
                : $"要求 {axis.DisplayName} 不在范围 {rangeText} 内，实际 {actual:0.###}{axis.UnitText}";
        }

        double target;
        string targetText;
        if (!string.IsNullOrWhiteSpace(condition.PositionName))
        {
            var position = CouplingHub.Find(condition.PositionName);
            if (position is null)
                return $"参考位置「{condition.PositionName}」不存在（请到「耦合位置设置」里建）";

            var value = position.ValueOf(axis.Key);
            if (value is null)
                return $"参考位置「{condition.PositionName}」里没有轴「{axis.DisplayName}」的点位";

            target = value.Value;
            targetText = $"「{condition.PositionName}」{target:0.###}{axis.UnitText}";
        }
        else
        {
            target = condition.PositionValue;
            targetText = $"{target:0.###}{axis.UnitText}";
        }

        var tolerance = Math.Abs(condition.Tolerance);
        var within = Math.Abs(actual - target) <= tolerance;
        var satisfied = condition.Condition == InterlockCondition.AtPosition ? within : !within;
        if (satisfied)
            return null;

        return condition.Condition == InterlockCondition.AtPosition
            ? $"要求 {axis.DisplayName} 在 {targetText} ±{tolerance:0.###} 内，实际 {actual:0.###}{axis.UnitText}"
            : $"要求 {axis.DisplayName} 不在 {targetText} ±{tolerance:0.###} 内，实际 {actual:0.###}{axis.UnitText}";
    }

    private static bool NameEquals(string? a, string? b)
        => !string.IsNullOrWhiteSpace(a)
           && !string.IsNullOrWhiteSpace(b)
           && string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    private static string DisplayNameOf(string axisKey)
        => MotionHub.Service.Get(axisKey)?.DisplayName ?? axisKey;

    private static string DescribeAxis(string axisKey)
    {
        var axis = MotionHub.Service.Get(axisKey);
        return axis is null ? $"轴「{axisKey}」运动" : $"轴「{axis.DisplayName}」运动";
    }
}
