namespace AwgWpf.Motor;

/// <summary>
/// 「马达复位 / 全部回零」的执行顺序。
/// <para>
/// 规则：先按 <see cref="AxisConfig.HomeOrder"/>（马达设置 → 回零设置里填，**小的先回零**），
/// 没填（0）的按轴号排在后面；顺序相同再按轴号。
/// </para>
/// <para>
/// 为什么需要：Z 没抬起来就动 X/Y 会撞工件/夹具。现场典型配法是 Z = 1、X/Y = 2、3。
/// 全部不填时行为和以前完全一样（纯按轴号），老配置不受影响。
/// </para>
/// </summary>
public static class HomingPlanner
{
    /// <summary>把一个轴集合按回零顺序排好（已过滤停用/轴号非法的轴）。</summary>
    public static List<AxisConfig> Plan(IEnumerable<AxisConfig> axes)
        => (axes ?? Enumerable.Empty<AxisConfig>())
            .Where(a => a.Enabled && a.Channel is >= 1 and <= MotorConfigValidator.MaxChannel)
            .OrderBy(a => a.HomeSortOrder)
            .ThenBy(a => a.Channel)
            .ToList();

    /// <summary>顺序说明（写日志/确认框用）。</summary>
    public static string Describe(IReadOnlyList<AxisConfig> plan)
        => string.Join("\n", plan.Select((a, i) =>
            $"{i + 1}. {a.DisplayName}（#{a.Channel}，{a.HomeMethodText}" +
            (a.HomeOrder > 0 ? $"，顺序 {a.HomeOrder}" : "") + "）"));
}
