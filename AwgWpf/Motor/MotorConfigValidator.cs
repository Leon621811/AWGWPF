namespace AwgWpf.Motor;

/// <summary>配置校验结果。</summary>
public sealed record MotorConfigReport
{
    /// 校验报告中的说明行。
    public IReadOnlyList<string> Lines { get; init; } = Array.Empty<string>();
    /// 致命错误列表（存在时禁止运动）。
    public IReadOnlyList<string> Errors { get; init; } = Array.Empty<string>();
    /// 警告列表。
    public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    /// 是否存在致命错误。
    public bool HasError => Errors.Count > 0;
}

/// <summary>
/// 轴配置校验：4 卡 × 4 轴 → 通道必须 1~16 且不重复；
/// 精度未标定（直线缺导程 / 旋转缺减速比）的轴单独告警并禁止点动。
/// </summary>
public static class MotorConfigValidator
{
    /// 最大物理通道号（1~16）。
    public const int MaxChannel = 16;

    /// 校验轴配置，返回含错误/警告的报告。
    public static MotorConfigReport Validate(IReadOnlyList<AxisConfig> axes)
    {
        var errors = new List<string>();
        var warnings = new List<string>();
        var lines = new List<string>();

        lines.Add($"轴配置：共 {axes.Count} 个轴");

        // 通道范围 / 重复
        var used = new Dictionary<int, List<string>>();
        foreach (var a in axes)
        {
            if (a.Channel < 1 || a.Channel > MaxChannel)
            {
                if (a.Channel == 0)
                    errors.Add($"轴「{a.DisplayName}」未设置轴号（当前 0）");
                else
                    errors.Add($"轴「{a.DisplayName}」轴号 {a.Channel} 超出范围 1~{MaxChannel}");

                continue;
            }

            if (!used.TryGetValue(a.Channel, out var list))
                used[a.Channel] = list = new List<string>();
            list.Add(a.DisplayName);
        }

        foreach (var (channel, names) in used.Where(kv => kv.Value.Count > 1))
            errors.Add($"轴号 {channel} 被重复占用：{string.Join(" / ", names)}");

        // 精度未标定
        foreach (var a in axes.Where(x => x.Channel is >= 1 and <= MaxChannel && !x.IsCalibrated))
        {
            var missing = a.Kind == AxisKind.Rotary ? "减速比" : "导程";
            warnings.Add($"轴「{a.DisplayName}」({a.Key}) 未填写{missing}，精度无法计算 → 该轴禁止点动");
        }

        // 汇总表
        lines.Add($"{"轴名",-10}{"轴号",-6}{"卡/轴",-8}{"型号",-14}{"类型",-6}{"精度",-16}");
        foreach (var a in axes.OrderBy(x => x.Channel))
        {
            var card = a.Channel is >= 1 and <= MaxChannel ? $"{a.CardNo}/{a.AxisInCard}" : "-";
            var precision = a.IsCalibrated
                ? $"{a.PulsePerUnit:0.#####} {a.UnitText}/脉冲"
                : "未标定";
            lines.Add($"{a.DisplayName,-10}{a.Channel,-6}{card,-8}{a.Model,-14}{(a.Kind == AxisKind.Rotary ? "旋转" : "直线"),-6}{precision,-16}");
        }

        var free = Enumerable.Range(1, MaxChannel).Where(c => !used.ContainsKey(c)).ToList();
        lines.Add(free.Count > 0
            ? $"空闲轴号：{string.Join(", ", free)}"
            : "空闲轴号：无（16 个轴位已全部占用）");

        return new MotorConfigReport { Lines = lines, Errors = errors, Warnings = warnings };
    }
}
