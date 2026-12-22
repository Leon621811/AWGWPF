using System.Diagnostics;
using AwgWpf.Beam;
using AwgWpf.Motion;
using AwgWpf.Sensor;

namespace AwgWpf.Coupling;

/// <summary>找光斑用到的外部世界（硬件实现 / 测试替身）。</summary>
public interface IBeamSpotFindIo
{
    /// <summary>轴绝对移动（μm）。</summary>
    Task MoveAxisToAsync(string axisName, double target, double speedPps, CancellationToken ct);

    /// <summary>读轴当前位置（μm）。</summary>
    Task<double?> ReadAxisPositionAsync(string axisName, CancellationToken ct);

    /// <summary>读光斑（质心、宽度、峰值强度）。</summary>
    Task<BeamSpotFindRunner.SpotSample?> ReadSpotAsync(CancellationToken ct);

    /// <summary>读功率（mW）。</summary>
    Task<double?> ReadPowerAsync(string sensorName, CancellationToken ct);

    /// <summary>切光开关。</summary>
    Task SwitchChannelAsync(int channel, CancellationToken ct);

    /// <summary>回命名耦合位置。</summary>
    Task<bool> MoveToCouplingPositionAsync(string name, CancellationToken ct);

    /// <summary>把轴当前位置保存进命名耦合位置。</summary>
    Task<bool> SaveCouplingPositionAsync(string name, IReadOnlyList<string> axisKeys, CancellationToken ct);
}

/// <summary>
/// 多通道找最小光斑：支持首/尾/首尾 × 输入/输出/双端 × 判据（功率/宽度/峰值）。
/// <para>流程（以「首尾 + 输入输出 + 功率」为例）：</para>
/// <code>
/// for 通道 in 选中的通道:
///     切光开关 → 回耦合位置 → 按通道间距平移分析仪
///     for 端 in 选的端:
///         粗扫 X → 精扫 X → 移到最佳
///         粗扫 Y → 精扫 Y → 移到最佳
///         把光斑居中到分析仪中心
///         再扫确认（X、Y 各再精扫一次）
///     参考通道：保存当前分析仪位置到耦合位置
/// 首尾都找：用最佳 X 差 + θZ 反推角度，迭代把首尾对齐
/// 回最佳位置
/// </code>
/// </summary>
public static class BeamSpotFindRunner
{
    /// <summary>居中轴灵敏度缓存：轴组合 → (j11,j21,j12,j22)，避免每次都重新标定（每次省约 1 秒）。</summary>
    private static readonly Dictionary<string, (double J11, double J21, double J12, double J22)> CenterJacobianCache = new();

    /// <summary>
    /// 一次光斑读数：质心、宽度、峰值强度，以及高斯拟合信息
    /// （GaussDiameter 高斯直径、GaussFitPercent 高斯拟合度 %）。
    /// 假光（鬼像/杂散光）通常「峰值不低，但拟合度差、直径也不对」，靠后两项识别。
    /// </summary>
    public readonly record struct SpotSample(
        double CentroidX,
        double CentroidY,
        double WidthX,
        double WidthY,
        double Peak,
        double GaussDiameter = 0,
        double GaussFitPercent = 0)
    {
        /// 读数是否有效（质心/宽度均为有限数）。
        public bool IsValid => double.IsFinite(CentroidX) && double.IsFinite(WidthX) && double.IsFinite(WidthY);

        /// <summary>判据取值：宽度越小越好；峰值/高斯质量越大越好。</summary>
        public double ValueOf(SpotFindMetric metric) => metric switch
        {
            SpotFindMetric.Width => (WidthX + WidthY) / 2.0,
            SpotFindMetric.GaussQuality => Peak * (GaussFitPercent > 0 ? GaussFitPercent / 100.0 : 1.0),
            _ => Peak
        };

        /// <summary>
        /// 拟合度换算成百分比：不同驱动刻度不一样（BP209 现场返回 0.5 这种 0~1 小数）。
        /// GaussFitScale：0 自动（≤1 当小数 ×100），1 强制 ×100，2 就是百分比。
        /// </summary>
        public static double NormalizeFitPercent(BeamSpotFindProfile profile, double raw)
        {
            if (!double.IsFinite(raw) || raw <= 0)
                return 0;   // 0 = 驱动没给，跳过这项判断

            return profile.GaussFitScale switch
            {
                1 => raw * 100,
                2 => raw,
                _ => raw <= 1.0 ? raw * 100 : raw
            };
        }

        /// <summary>
        /// 是不是「真光」：高斯拟合度、高斯直径、峰值是否都在阈值内（防假光）。
        /// 任何一项不满足就当假光，该点不参与比较。
        /// </summary>
        public bool IsRealLight(BeamSpotFindProfile profile, out string reason)
        {
                reason = "";

            if (!profile.RejectFakeLight)
                return true;

            if (profile.GaussMinPeak > 0 && Peak < profile.GaussMinPeak)
            {
                reason = $"峰值 {Peak:0.#} < 下限 {profile.GaussMinPeak:0.#}";
                return false;
            }

            // 拟合度换算（驱动可能返回 0~1 小数）：0 表示驱动没给，跳过这一项
            var fitPercent = NormalizeFitPercent(profile, GaussFitPercent);
            if (profile.GaussMinFitPercent > 0 && fitPercent > 0 &&
                fitPercent < profile.GaussMinFitPercent)
            {
                reason = $"高斯拟合度 {fitPercent:0.#}% < 下限 {profile.GaussMinFitPercent:0.#}%（原始值 {GaussFitPercent:0.####}）";
                return false;
            }

            if (profile.GaussMaxDiameterUm > 0 && GaussDiameter > 0 &&
                GaussDiameter > profile.GaussMaxDiameterUm)
            {
                reason = $"高斯直径 {GaussDiameter:0.#}μm > 上限 {profile.GaussMaxDiameterUm:0.#}μm";
                return false;
            }


            return true;
        }
    }

    /// <summary>按显示名（忽略大小写）或段名找轴：现场「输出y」是小写，配置里常写成「输出Y」。</summary>
    private static AwgWpf.Motor.AxisConfig? FindAxis(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var axis = BeamSpotRunner.FindAxis(name);
        if (axis is not null)
            return axis;

        return MotionHub.Axes.FirstOrDefault(a =>
            string.Equals(a.DisplayName, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }
    /// <summary>从某个判据源读一次值（多次采样取中值）。</summary>
    private static async Task<double?> MeasureAsync(
        BeamSpotFindProfile profile, IBeamSpotFindIo io, CancellationToken ct)
        => (await MeasureCoreAsync(profile, io, ct).ConfigureAwait(false)).Value;

    /// <summary>读一次判据值 + 高斯直径（「扫到直径够小就停」用）。</summary>
    private static Task<(double? Value, double Diameter)> MeasureDetailedAsync(
        BeamSpotFindProfile profile, IBeamSpotFindIo io, CancellationToken ct)
        => MeasureCoreAsync(profile, io, ct);

    private static async Task<(double? Value, double Diameter)> MeasureCoreAsync(
        BeamSpotFindProfile profile, IBeamSpotFindIo io, CancellationToken ct)
    {
        var samples = Math.Max(1, Math.Clamp(profile.Samples, 1, 10));
        var values = new List<double>(samples);
        var diameters = new List<double>(samples);

        for (var i = 0; i < samples; i++)
        {
            ct.ThrowIfCancellationRequested();

            if (profile.Metric == SpotFindMetric.Power)
            {
                var power = await io.ReadPowerAsync(profile.PowerSensorName, ct).ConfigureAwait(false);
                if (power is null || !double.IsFinite(power.Value))
                    continue;

                // 功率判据也要防假光：读一张光斑图，拟合度/直径不合格就判这个点无效
                if (profile.RejectFakeLight)
                {
                    var check = await io.ReadSpotAsync(ct).ConfigureAwait(false);
                    if (check is not null && !check.Value.IsRealLight(profile, out var whyPower))
                    {
                        BeamSpotFindLog.Write($"   已过滤假光点（功率 {power.Value:0.###}）：{whyPower}");
                        continue;
                    }

                    if (check is not null && check.Value.GaussDiameter > 0)
                        diameters.Add(check.Value.GaussDiameter);
                }

                values.Add(power.Value);
            }
            else
            {
                var spot = await io.ReadSpotAsync(ct).ConfigureAwait(false);
                if (spot is null || !spot.Value.IsValid)
                    continue;

                if (!spot.Value.IsRealLight(profile, out var why))
                {
                    BeamSpotFindLog.Write($"   已过滤假光点：{why}");
                    continue;
                }

                var v = spot.Value.ValueOf(profile.Metric);
                if (double.IsFinite(v))
                    values.Add(v);

                if (spot.Value.GaussDiameter > 0)
                    diameters.Add(spot.Value.GaussDiameter);
            }

            if (i < samples - 1)
                await Task.Delay(40, ct).ConfigureAwait(false);
        }

        var diameter = diameters.Count == 0 ? 0 : Median(diameters);
        return (values.Count == 0 ? null : Median(values), diameter);
    }

    /// <summary>判据是不是「直径类」（宽度 / 高斯质量），早停阈值只对这类有意义。</summary>
    private static bool IsDiameterMetric(SpotFindMetric metric)
        => metric is SpotFindMetric.Width or SpotFindMetric.GaussQuality;

    /// <summary>扫一根轴：粗扫 → 精扫，找最优（越大或越小由判据决定）。</summary>
    public static async Task<SpotAxisScan> ScanAxisAsync(
        BeamSpotFindProfile profile,
        IBeamSpotFindIo io,
        string axisName,
        double range,
        double step,
        string label,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var maximize = SpotFindMetrics.IsMaximize(profile.Metric);
        var axis = FindAxis(axisName);
        if (axis is null)
            throw new InvalidOperationException($"轴「{axisName}」不在 Motor.ini 中");

        var center = await io.ReadAxisPositionAsync(axisName, ct).ConfigureAwait(false)
                     ?? throw new InvalidOperationException($"读不到「{axis.Key}」当前位置");

        var points = new List<(double Position, double Value)>();
        var diameters = new List<double>();
        // 点数上限：范围填太大时自动放大步距，避免一次扫几十个点（现场 41 点要 25 秒）
        var maxPoints = Math.Clamp(profile.MaxCoarsePoints, 3, 60);
        var count = Math.Max(3, (int)Math.Floor(2 * range / Math.Max(step, 0.1)) + 1);
        if (maxPoints > 0 && count > maxPoints)
        {
            step = 2 * range / (maxPoints - 1);
            count = maxPoints;
            BeamSpotFindLog.Write($"   {label} {axis.DisplayName} 点数太多，步距自动放大到 {step:0.###}μm（{count} 点）");
        }
        var start = center - range;
        var filtered = 0;
        var belowThreshold = false;
        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (MotionHub.IsEmergencyStop)
                throw new InvalidOperationException("软件急停已生效");

            var target = start + i * step;
            progress?.Report($"{label}：扫 {axis.DisplayName} {target:0.#}（{i + 1}/{count}）");

            await io.MoveAxisToAsync(axisName, target, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);

            var measured = await MeasureDetailedAsync(profile, io, ct).ConfigureAwait(false);
            if (measured.Value is null)
            {
                filtered++;
            }
            else
            {
                points.Add((target, measured.Value.Value));
                diameters.Add(measured.Diameter);
                // 直径早停：不能「一低于阈值就停」——起点附近偶尔也会低于阈值，
                // 那样会把最佳点判在扫描边缘。改成：达标后继续扫，直径开始回升（过谷底）再停。
                if (IsDiameterMetric(profile.Metric) && profile.StopWhenBelowUm > 0 &&
                    measured.Diameter > 0 && measured.Diameter <= profile.StopWhenBelowUm)
                {
                    belowThreshold = true;
                    BeamSpotFindLog.Write($"   {label} {axis.DisplayName} 在 {target:0.###} 处直径 " +
                                          $"{measured.Diameter:0.#}μm ≤ 早停阈值 {profile.StopWhenBelowUm:0.#}μm，继续扫过谷底");
                }
                else if (belowThreshold && diameters.Count >= 3 && diameters[^1] > diameters[^2])
                {
                    BeamSpotFindLog.Write($"   {label} {axis.DisplayName} 直径开始回升（{diameters[^2]:0.#} → {diameters[^1]:0.#}μm），谷底已过，提前结束");
                    progress?.Report($"{label}：已过谷底，提前结束");
                    break;
                }
            }
        }

        if (points.Count < 3)
        {
            var hint = profile.RejectFakeLight
                ? $"（无效 {filtered} 个点。若全是防假光过滤掉的，多半是驱动返回的拟合度刻度不同：" +
                  $"改「拟合度刻度」为 ×100 或「就是百分比」，或先把拟合度下限调低；" +
                  $"当前下限 {profile.GaussMinFitPercent:0.#}%、直径上限 {profile.GaussMaxDiameterUm:0.#}μm）"
                : "：检查判据来源（功率计/光斑仪）是否连着、光是否够强";

            throw new InvalidOperationException($"{axis.DisplayName} 扫描有效点太少（{points.Count}）{hint}");
        }

        var bestIndex = 0;
        for (var i = 1; i < points.Count; i++)
        {
            var better = maximize ? points[i].Value > points[bestIndex].Value : points[i].Value < points[bestIndex].Value;
            if (better)
                bestIndex = i;
        }

        var best = points[bestIndex];
        var atEdge = bestIndex == 0 || bestIndex == points.Count - 1;

        // 最佳点落在边缘 = 真正的最佳在范围之外：往那个方向自动扩展再扫（最多 EdgeExtendMax 次）
        if (atEdge && profile.EdgeExtend && profile.EdgeExtendMax > 0)
        {
            var direction = bestIndex == 0 ? -1 : 1;
            var factor = Math.Max(1.2, profile.EdgeExtendFactor);
            var rounds = Math.Clamp(profile.EdgeExtendMax, 0, 5);

            for (var round = 1; round <= rounds; round++)
            {
                var newRange = range * factor;
                var newCount = Math.Min(Math.Clamp(profile.MaxCoarsePoints, 3, 60),
                    Math.Max(3, (int)Math.Floor(2 * newRange / Math.Max(step, 0.1)) + 1));
                var newStep = 2 * newRange / Math.Max(1, newCount - 1);
                var newStart = direction < 0 ? best.Position - 2 * newRange : best.Position;

                BeamSpotFindLog.Write($"   {label} {axis.DisplayName} 最佳点在边缘，向" +
                                      $"{(direction < 0 ? "负" : "正")}向扩展第 {round} 次（±{newRange:0.#}μm，{newCount} 点）");

                var extra = new List<(double Position, double Value)>();
                for (var i = 0; i < newCount; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    var target = newStart + i * newStep;
                    await io.MoveAxisToAsync(axisName, target, profile.SpeedPps, ct).ConfigureAwait(false);
                    await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);

                    var value = await MeasureAsync(profile, io, ct).ConfigureAwait(false);
                    if (value is not null)
                        extra.Add((target, value.Value));
                }

                if (extra.Count < 3)
                    break;

                var all = points.Concat(extra).ToList();
                var idx = 0;
                for (var i = 1; i < all.Count; i++)
                {
                    var better = maximize ? all[i].Value > all[idx].Value : all[i].Value < all[idx].Value;
                    if (better)
                        idx = i;
                }

                points = all;
                best = all[idx];
                bestIndex = idx;
                atEdge = idx == 0 || idx == all.Count - 1;
                range = newRange;

                if (!atEdge)
                    break;
            }
        }

        // 移到最佳点（不动就不下发）
        await io.MoveAxisToAsync(axisName, best.Position, profile.SpeedPps, ct).ConfigureAwait(false);
        await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);

        BeamSpotFindLog.Write($"   {label} {axis.DisplayName} 扫描 {points.Count} 点，" +
                              $"最佳 {best.Position:0.###}（{best.Value:0.###}）{(atEdge ? "（在扫描边缘，建议加大范围）" : "")}");

        return new SpotAxisScan(axis.DisplayName, start, best.Position, best.Value,
            start + (count - 1) * step, points.Count, atEdge, maximize);
    }

    /// <summary>
    /// 快速精扫：三点抛物线迭代。相比等步精扫（21 个点）只需 6~9 个点，
    /// 而且越迭代步长越小，分辨率比固定步距更高。
    /// </summary>
    public static async Task<SpotAxisScan> FineSearchAsync(
        BeamSpotFindProfile profile,
        IBeamSpotFindIo io,
        string axisName,
        double center,
        double range,
        double step,
        string label,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var maximize = SpotFindMetrics.IsMaximize(profile.Metric);
        var axis = FindAxis(axisName)
                   ?? throw new InvalidOperationException($"轴「{axisName}」不在 Motor.ini 中");

        var iterations = Math.Clamp(profile.FineIterations, 1, 5);
        var points = new List<(double Position, double Value)>();
        var position = center;
        var currentStep = Math.Max(step, 1);

        async Task<double?> MeasureAtAsync(double target)
        {
            ct.ThrowIfCancellationRequested();
            await io.MoveAxisToAsync(axisName, target, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);
            var value = await MeasureAsync(profile, io, ct).ConfigureAwait(false);
            if (value is not null)
                points.Add((target, value.Value));
            return value;
        }

        for (var iter = 1; iter <= iterations; iter++)
        {
            // 三点：position-step, position, position+step
            var left = position - currentStep;
            var right = position + currentStep;

            var vLeft = await MeasureAtAsync(left).ConfigureAwait(false);
            var vMid = await MeasureAtAsync(position).ConfigureAwait(false);
            var vRight = await MeasureAtAsync(right).ConfigureAwait(false);

            if (vLeft is null || vMid is null || vRight is null)
                break;

            // 抛物线顶点（最大/最小）
            if (CouplingMath.TryVertex3(left, vLeft.Value, position, vMid.Value, right, vRight.Value,
                    maximize, out var vertex))
            {
                position = Math.Clamp(vertex, left, right);
                progress?.Report($"{label}：第 {iter} 轮顶点 {position:0.###}");
            }
            else
            {
                // 三点不构成有效抛物线：取当前最好的点
                var bestOf3 = maximize
                    ? new[] { (left, vLeft.Value), (position, vMid.Value), (right, vRight.Value) }.MaxBy(p => p.Item2)
                    : new[] { (left, vLeft.Value), (position, vMid.Value), (right, vRight.Value) }.MinBy(p => p.Item2);
                position = bestOf3.Item1;
            }

            currentStep = Math.Max(0.5, currentStep / 2.5);
        }

        // 取全部采点里最好的
        var bestPosition = position;
        var bestValue = double.NaN;
        foreach (var point in points)
        {
            if (double.IsNaN(bestValue) ||
                (maximize ? point.Value > bestValue : point.Value < bestValue))
            {
                bestPosition = point.Position;
                bestValue = point.Value;
            }
        }

        // 移到最佳点再读一次（作为最终值）
        await io.MoveAxisToAsync(axisName, bestPosition, profile.SpeedPps, ct).ConfigureAwait(false);
        await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);
        var finalValue = await MeasureAsync(profile, io, ct).ConfigureAwait(false);
        if (finalValue is not null)
            bestValue = finalValue.Value;

        BeamSpotFindLog.Write($"   {label} {axis.DisplayName} 三点精扫 {points.Count} 点，" +
                              $"最佳 {bestPosition:0.###}（{bestValue:0.###}）");

        return new SpotAxisScan(axis.DisplayName, center, bestPosition, bestValue,
            position, points.Count, false, maximize);
    }

    /// <summary>把光斑挪到分析仪中心（先标定两根轴的方向/交叉，再迭代）。</summary>
    public static async Task<bool> CenterSpotAsync(
        BeamSpotFindProfile profile, IBeamSpotFindIo io, IProgress<string>? progress, CancellationToken ct,
        bool force = false)
    {
        if (!force && !profile.CenterAfterScan)
            return true;

        var tol = Math.Max(1, profile.CenterToleranceUm);
        var maxIterations = Math.Max(1, Math.Clamp(profile.CenterMaxIterations, 1, 30));
        var maxStep = Math.Max(20, profile.CenterMaxStepUm);
        var probe = Math.Clamp(profile.CenterProbeStepUm, 20, 2000);

        var p0 = await io.ReadSpotAsync(ct).ConfigureAwait(false);
        if (p0 is null || !p0.Value.IsValid)
            return false;

        await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);

        double j11 = 0, j21 = 0, j12 = 0, j22 = 0;
        var haveJ = false;

        // 居中轴的灵敏度标定一次就够了（轴方向/交叉不会变），缓存复用：
        // 现场每次居中都要花 ~1 秒标定，找回光斑过程中会调用好几次
        var cacheKey = $"{profile.CenterAxis1}|{profile.CenterAxis2}|{profile.CenterProbeStepUm:0.#}";
        if (CenterJacobianCache.TryGetValue(cacheKey, out var cached))
        {
            (j11, j21, j12, j22) = cached;
            haveJ = Math.Abs(j11 * j22 - j12 * j21) > 1e-6;
            BeamSpotFindLog.Write($"   居中用上次标定（{profile.CenterAxis1}/{profile.CenterAxis2}），跳过标定");
        }

        if (!haveJ)
        {
            try
            {
                var base1 = await io.ReadAxisPositionAsync(profile.CenterAxis1, ct).ConfigureAwait(false) ?? 0;
                await io.MoveAxisToAsync(profile.CenterAxis1, base1 + probe, profile.SpeedPps, ct).ConfigureAwait(false);
                await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);
                var p1 = await io.ReadSpotAsync(ct).ConfigureAwait(false);
                await io.MoveAxisToAsync(profile.CenterAxis1, base1, profile.SpeedPps, ct).ConfigureAwait(false);

                var base2 = await io.ReadAxisPositionAsync(profile.CenterAxis2, ct).ConfigureAwait(false) ?? 0;
                await io.MoveAxisToAsync(profile.CenterAxis2, base2 + probe, profile.SpeedPps, ct).ConfigureAwait(false);
                await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);
                var p2 = await io.ReadSpotAsync(ct).ConfigureAwait(false);
                await io.MoveAxisToAsync(profile.CenterAxis2, base2, profile.SpeedPps, ct).ConfigureAwait(false);

                if (p1 is { IsValid: true } && p2 is { IsValid: true })
                {
                    j11 = (p1.Value.CentroidX - p0.Value.CentroidX) / probe;
                    j21 = (p1.Value.CentroidY - p0.Value.CentroidY) / probe;
                    j12 = (p2.Value.CentroidX - p0.Value.CentroidX) / probe;
                    j22 = (p2.Value.CentroidY - p0.Value.CentroidY) / probe;
                    // 合理性校验：1μm 移动让光斑跑几十上百 μm、或行列式退化，都是标定到了假光/散光，
                    // 不能拿来居中更不能缓存（现场「输出Z → -4447.4μm」就是这样）。
                    var det0 = Math.Abs(j11 * j22 - j12 * j21);
                    var sane = det0 > 0.05 && det0 < 100 &&
                               Math.Abs(j11) > 0.1 && Math.Abs(j11) < 10 &&
                               Math.Abs(j22) > 0.1 && Math.Abs(j22) < 10;
                    haveJ = sane;
                    if (sane)
                        CenterJacobianCache[cacheKey] = (j11, j21, j12, j22);
                    else
                        BeamSpotFindLog.Write($"   居中标定结果不合理（行列式 {det0:0.###}，j11={j11:0.###}，j22={j22:0.###}），改用逐轴试步且不缓存");

                    BeamSpotFindLog.Write($"   居中标定：{profile.CenterAxis1} → ({j11 * probe:+0.#;-0.#}, {j21 * probe:+0.#;-0.#})μm；" +
                                          $"{profile.CenterAxis2} → ({j12 * probe:+0.#;-0.#}, {j22 * probe:+0.#;-0.#})μm");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                BeamSpotFindLog.Write($"   居中标定失败（{ex.Message}），退回逐轴试步");
            }
        }
        for (var iter = 1; iter <= maxIterations; iter++)
        {
            ct.ThrowIfCancellationRequested();
            var spot = await io.ReadSpotAsync(ct).ConfigureAwait(false);
            if (spot is null || !spot.Value.IsValid)
                return false;

            var dx = profile.CenterTargetX - spot.Value.CentroidX;
            var dy = profile.CenterTargetY - spot.Value.CentroidY;
            if (Math.Abs(dx) <= tol && Math.Abs(dy) <= tol)
            {
                BeamSpotFindLog.Write($"   居中完成（第 {iter} 次）：位置 ({spot.Value.CentroidX:0.###}, {spot.Value.CentroidY:0.###})");
                progress?.Report("光斑已居中");
                return true;
            }

            double step1, step2;
            if (haveJ)
            {
                var det = j11 * j22 - j12 * j21;
                step1 = Math.Clamp((dx * j22 - dy * j12) / det, -maxStep, maxStep);
                step2 = Math.Clamp((dy * j11 - dx * j21) / det, -maxStep, maxStep);
            }
            else
            {
                step1 = Math.Clamp(dx, -maxStep, maxStep);
                step2 = Math.Clamp(dy, -maxStep, maxStep);
            }

            progress?.Report($"居中：{profile.CenterAxis1} {step1:0.#}μm，{profile.CenterAxis2} {step2:0.#}μm");

            var a1 = await io.ReadAxisPositionAsync(profile.CenterAxis1, ct).ConfigureAwait(false);
            if (a1 is not null && Math.Abs(step1) > 0.5)
                await io.MoveAxisToAsync(profile.CenterAxis1, a1.Value + step1, profile.SpeedPps, ct).ConfigureAwait(false);

            var a2 = await io.ReadAxisPositionAsync(profile.CenterAxis2, ct).ConfigureAwait(false);
            if (a2 is not null && Math.Abs(step2) > 0.5)
                await io.MoveAxisToAsync(profile.CenterAxis2, a2.Value + step2, profile.SpeedPps, ct).ConfigureAwait(false);

            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);
        }

        BeamSpotFindLog.Write("   居中没收敛（检查居中两根轴是否配错/行程不够）");
        // 没收敛说明这次标定或环境不可靠：把缓存清掉，下次重新标定
        CenterJacobianCache.Remove(cacheKey);
        return false;
    }

    /// <summary>「只扫 X / 只扫 Y」模式下，没扫的那个轴用当前位置占位（不做任何移动）。</summary>
    private static async Task<SpotAxisScan> CurrentScanAsync(
        BeamSpotFindProfile profile, IBeamSpotFindIo io, string axisName, string label, CancellationToken ct)
    {
        var axis = FindAxis(axisName);
        var current = await io.ReadAxisPositionAsync(axisName, ct).ConfigureAwait(false) ?? 0;
        var value = await MeasureAsync(profile, io, ct).ConfigureAwait(false) ?? 0;

        BeamSpotFindLog.Write($"   {label} {axis?.DisplayName ?? axisName}：保持在 {current:0.###}（不扫描）");
        return new SpotAxisScan(axis?.DisplayName ?? axisName, current, current, value, current,
            0, false, SpotFindMetrics.IsMaximize(profile.Metric));
    }
    /// <summary>找一端的 X、Y（粗扫+精扫+居中+再扫确认）。</summary>
    public static async Task<SideFindResult> FindSideAsync(
        BeamSpotFindProfile profile,
        IBeamSpotFindIo io,
        string sideText,
        string xAxis,
        string yAxis,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        BeamSpotFindLog.Write($"  --- {sideText}：找最小光斑（判据 {profile.MetricText}，" +
                              $"扫描轴 {profile.ScanAxisModeText}）---");

        // 扫描轴模式：原工程是 X/Y 两个独立命令，现场有时只调一个方向
        var scanX = profile.ScanAxisMode != 2;
        var scanY = profile.ScanAxisMode != 1;

        // 失败回原位：记下扫描前的 X/Y 位置（原工程「扫不到就回原位」）
        var startX = scanX ? await io.ReadAxisPositionAsync(xAxis, ct).ConfigureAwait(false) : null;
        var startY = scanY ? await io.ReadAxisPositionAsync(yAxis, ct).ConfigureAwait(false) : null;

        try
        {
            return await FindSideCoreAsync(profile, io, sideText, xAxis, yAxis, scanX, scanY,
                progress, ct).ConfigureAwait(false);
        }
        catch when (profile.RestoreOnFail)
        {
            BeamSpotFindLog.Write($"   {sideText} 扫描没成功，把轴退回扫描前的位置");
            try
            {
                if (startX is not null)
                    await io.MoveAxisToAsync(xAxis, startX.Value, profile.SpeedPps, ct).ConfigureAwait(false);
                if (startY is not null)
                    await io.MoveAxisToAsync(yAxis, startY.Value, profile.SpeedPps, ct).ConfigureAwait(false);
            }
            catch
            {
                // 回原位失败不掩盖原始错误
            }

            throw;
        }
    }

    private static async Task<SideFindResult> FindSideCoreAsync(
        BeamSpotFindProfile profile,
        IBeamSpotFindIo io,
        string sideText,
        string xAxis,
        string yAxis,
        bool scanX,
        bool scanY,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        // 先 X 后 Y（按「扫描轴」模式可只扫一个方向）；X/Y 各自的范围和步距（0 = 用通用值）
        var coarseX = scanX
            ? await ScanAxisAsync(profile, io, xAxis, profile.RangeOfX, profile.StepOfX,
                $"{sideText} 粗扫X", progress, ct).ConfigureAwait(false)
            : await CurrentScanAsync(profile, io, xAxis, $"{sideText}（不扫X）", ct).ConfigureAwait(false);

        var fineX = !scanX
            ? coarseX
            : profile.FastFineSearch
                ? await FineSearchAsync(profile, io, xAxis, coarseX.BestPosition, profile.FineRangeOfX,
                    Math.Max(1, profile.StepOfX / 2), $"{sideText} 精扫X", progress, ct).ConfigureAwait(false)
                : await ScanAxisAsync(profile, io, xAxis, profile.FineRangeOfX, profile.FineStepOfX,
                    $"{sideText} 精扫X", progress, ct).ConfigureAwait(false);

        var coarseY = scanY
            ? await ScanAxisAsync(profile, io, yAxis, profile.RangeOfY, profile.StepOfY,
                $"{sideText} 粗扫Y", progress, ct).ConfigureAwait(false)
            : await CurrentScanAsync(profile, io, yAxis, $"{sideText}（不扫Y）", ct).ConfigureAwait(false);

        var fineY = !scanY
            ? coarseY
            : profile.FastFineSearch
                ? await FineSearchAsync(profile, io, yAxis, coarseY.BestPosition, profile.FineRangeOfY,
                    Math.Max(1, profile.StepOfY / 2), $"{sideText} 精扫Y", progress, ct).ConfigureAwait(false)
                : await ScanAxisAsync(profile, io, yAxis, profile.FineRangeOfY, profile.FineStepOfY,
                    $"{sideText} 精扫Y", progress, ct).ConfigureAwait(false);

        var detail = new List<string>
        {
            scanX ? coarseX.Summary : $"{coarseX.AxisName}：不扫X，保持 {coarseX.BestPosition:0.###}",
            scanX ? fineX.Summary : $"{fineX.AxisName}：不精扫X",
            scanY ? coarseY.Summary : $"{coarseY.AxisName}：不扫Y，保持 {coarseY.BestPosition:0.###}",
            scanY ? fineY.Summary : $"{fineY.AxisName}：不精扫Y"
        };

        var centered = await CenterSpotAsync(profile, io, progress, ct).ConfigureAwait(false);
        detail.Add(centered ? "已居中" : "居中未完成");

        var bestX = fineX.BestPosition;
        var bestY = fineY.BestPosition;
        var bestValue = Math.Min(fineX.BestValue, fineY.BestValue);
        // 再扫确认一次（只对实际扫了的轴做）
        if (profile.ConfirmRescan && (scanX || scanY))
        {
            var confirmX = !scanX
                ? fineX
                : profile.FastFineSearch
                    ? await FineSearchAsync(profile, io, xAxis, bestX, profile.FineRangeOfX / 2,
                        Math.Max(1, profile.FineStepOfX), $"{sideText} 确认X", progress, ct).ConfigureAwait(false)
                    : await ScanAxisAsync(profile, io, xAxis, profile.FineRangeOfX, profile.FineStepOfX,
                        $"{sideText} 确认X", progress, ct).ConfigureAwait(false);

            var confirmY = !scanY
                ? fineY
                : profile.FastFineSearch
                    ? await FineSearchAsync(profile, io, yAxis, bestY, profile.FineRangeOfY / 2,
                        Math.Max(1, profile.FineStepOfY), $"{sideText} 确认Y", progress, ct).ConfigureAwait(false)
                    : await ScanAxisAsync(profile, io, yAxis, profile.FineRangeOfY, profile.FineStepOfY,
                        $"{sideText} 确认Y", progress, ct).ConfigureAwait(false);

            bestX = confirmX.BestPosition;
            bestY = confirmY.BestPosition;
            bestValue = Math.Min(confirmX.BestValue, confirmY.BestValue);
            detail.Add($"确认：{confirmX.Summary}；{confirmY.Summary}");

            if (profile.CenterAfterScan)
            {
                var centered2 = await CenterSpotAsync(profile, io, progress, ct).ConfigureAwait(false);
                detail.Add(centered2 ? "确认后已居中" : "确认后居中未完成");
                centered = centered && centered2;
            }
        }

        BeamSpotFindLog.Write($"  {sideText} 最佳：X={bestX:0.###}，Y={bestY:0.###}（{profile.MetricText} {bestValue:0.###}）");
        return new SideFindResult(sideText, bestX, bestY, bestValue, string.Join("；", detail)) with { };
    }

    /// <summary>把某个通道切到位：切光开关 + 按通道间距平移分析仪。</summary>
    private static async Task GotoChannelAsync(
        BeamSpotFindProfile profile,
        IBeamSpotFindIo io,
        int channel,
        int referenceChannel,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        if (profile.UseOpticalSwitch)
        {
            progress?.Report($"切换光开关 CH{channel}");
            await io.SwitchChannelAsync(channel, ct).ConfigureAwait(false);
            if (profile.SwitchSettleMs > 0)
                await Task.Delay(profile.SwitchSettleMs, ct).ConfigureAwait(false);
        }

        if (profile.MoveChannelAxis && channel != referenceChannel)
        {
            var delta = (channel - referenceChannel) * profile.ChannelStepMicrons;
            var current = await io.ReadAxisPositionAsync(profile.ChannelAxisName, ct).ConfigureAwait(false);
            if (current is not null)
            {
                progress?.Report($"分析仪平移 {delta:0.#}μm → CH{channel}");
                await io.MoveAxisToAsync(profile.ChannelAxisName, current.Value + delta, profile.SpeedPps, ct)
                    .ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// 把分析仪（通道轴，现场 输出y）**绝对**移到某个通道的位置。
    /// 基准 = 「当前分析仪所在的通道 + 它的位置」，按通道间距换算，避免相对移动累积误差；
    /// 已经在目标 ±1μm 内就不动。
    /// </summary>
    private static async Task MoveProfilerToChannelAsync(
        BeamSpotFindProfile profile, IBeamSpotFindIo io,
        int channel, int baseChannel, double basePosition, CancellationToken ct)
    {
        if (!profile.MoveChannelAxis || string.IsNullOrWhiteSpace(profile.ChannelAxisName))
            return;

        var target = basePosition + (channel - baseChannel) * profile.ChannelStepMicrons;
        var current = await io.ReadAxisPositionAsync(profile.ChannelAxisName, ct).ConfigureAwait(false);
        if (current is not null && Math.Abs(current.Value - target) < 1)
            return;

        await io.MoveAxisToAsync(profile.ChannelAxisName, target, profile.SpeedPps, ct).ConfigureAwait(false);
        await Task.Delay(120, ct).ConfigureAwait(false);
        BeamSpotFindLog.Write($"   分析仪 {profile.ChannelAxisName} → CH{channel}：{target:0.###}μm" +
                              $"（基准 CH{baseChannel} = {basePosition:0.###}）");
    }

    /// <summary>整次找光斑。</summary>
    /// <summary>
    /// 预扫描定位光斑：切完光开关、回耦合位置后，先用分析仪横向轴（现场 输出y）扫一遍，
    /// 看光斑大约落在哪，把光斑仪挪到峰值最大的位置，再开始正式的找光斑。
    /// 返回 (是否看到光斑, 说明)。
    /// </summary>
    public static async Task<(bool Seen, string Message)> ProbeSpotAsync(
        BeamSpotFindProfile profile, IBeamSpotFindIo io,
        IProgress<string>? progress, CancellationToken ct)
    {
        var axisName = profile.ProbeAxisName;
        if (string.IsNullOrWhiteSpace(axisName))
            return (false, "没配预扫描轴");

        var axis = FindAxis(axisName);
        if (axis is null)
            return (false, $"预扫描轴「{axisName}」不在系统里");

        var center = await io.ReadAxisPositionAsync(axisName, ct).ConfigureAwait(false);
        if (center is null)
            return (false, $"读不到「{axis.DisplayName}」当前位置");

        var range = Math.Max(10, Math.Abs(profile.ProbeRange));
        var coarseStep = Math.Max(1, Math.Abs(profile.ProbeStep));

        // ---- 第一步：粗扫（大步距，最多 15 点），快速找到光斑大致位置 ----
        var coarseCount = Math.Clamp((int)Math.Floor(2 * range / coarseStep) + 1, 3, 15);
        if (coarseCount >= 15)
            coarseStep = 2 * range / (coarseCount - 1);

        BeamSpotFindLog.Write($"   预扫描 {axis.DisplayName}：粗扫以 {center.Value:0.###} 为中心 ±{range:0.#}，步距 {coarseStep:0.#}，{coarseCount} 点");

        var samples = new List<(double Position, double Peak, double Diameter)>();
        var start = center.Value - range;

        for (var i = 0; i < coarseCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var target = start + i * coarseStep;
            progress?.Report($"预扫 {axis.DisplayName} {target:0.#}（粗 {i + 1}/{coarseCount}）");

            await io.MoveAxisToAsync(axisName, target, profile.ProbeSpeedPps > 0 ? profile.ProbeSpeedPps : profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.ProbeSettleMs, 0, 3000), ct).ConfigureAwait(false);

            var spot = await io.ReadSpotAsync(ct).ConfigureAwait(false);
            var peak = spot is null ? 0 : spot.Value.Peak;
            var diameter = spot is null ? 0 : spot.Value.GaussDiameter;
            samples.Add((target, peak, diameter));

            // 日志降噪：只在峰值明显（>5）或每 3 点写一条，避免每点一行拖慢
            if (peak > 5 || i % 3 == 0)
                BeamSpotFindLog.Write($"     预扫 {target:0.###}：峰值 {peak:0.##}，直径 {diameter:0.#}μm");
        }

        // 光斑“像不像”：直径要在合理范围（假光/散光的直径上万 μm，峰值也可能很高）
        var maxSpotDiameter = profile.GaussMaxDiameterUm > 0
            ? Math.Max(500, profile.GaussMaxDiameterUm)
            : 2000;
        bool SpotLike((double Position, double Peak, double Diameter) s)
            => s.Peak > 0 && s.Diameter > 0 && s.Diameter <= maxSpotDiameter;

        var coarseBest = samples.Where(SpotLike).OrderByDescending(s => s.Peak).FirstOrDefault();
        if (coarseBest.Peak <= 0)
        {
            // 粗扫里没有“像光斑”的点（全是大直径散光/假光），不要拿假点去居中
            var fakeCount = samples.Count(s => s.Peak > 0);
            await io.MoveAxisToAsync(axisName, center.Value, profile.SpeedPps, ct).ConfigureAwait(false);
            var none = $"预扫没看到真正的光斑：{samples.Count} 点里有峰值 {fakeCount} 个，但直径都 > {maxSpotDiameter:0.#}μm（散光/假光），已退回中心 {center.Value:0.###}";
            BeamSpotFindLog.Write($"   {none}");
            return (false, none);
        }

        // ---- 第二步：在粗扫里“像光斑”的最高点附近细扫（±2 格），把峰值位置找准 ----
        var fineRange = coarseStep * 2;
        var fineStep = Math.Max(0.5, coarseStep / 3);
        var fineCount = Math.Clamp((int)Math.Floor(2 * fineRange / fineStep) + 1, 3, 13);
        var fineStart = coarseBest.Position - fineRange;

        BeamSpotFindLog.Write($"   预扫描 {axis.DisplayName}：细扫 {coarseBest.Position - fineRange:0.###}~{coarseBest.Position + fineRange:0.###}，步距 {fineStep:0.#}，{fineCount} 点");

        for (var i = 0; i < fineCount; i++)
        {
            ct.ThrowIfCancellationRequested();
            var target = fineStart + i * fineStep;
            progress?.Report($"预扫 {axis.DisplayName} {target:0.#}（细 {i + 1}/{fineCount}）");

            await io.MoveAxisToAsync(axisName, target, profile.ProbeSpeedPps > 0 ? profile.ProbeSpeedPps : profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.ProbeSettleMs, 0, 3000), ct).ConfigureAwait(false);

            var spot = await io.ReadSpotAsync(ct).ConfigureAwait(false);
            var peak = spot is null ? 0 : spot.Value.Peak;
            var diameter = spot is null ? 0 : spot.Value.GaussDiameter;
            samples.Add((target, peak, diameter));
        }

        // 选点时同样只要“像光斑”的点，按峰值最高挑
        var best = samples.Where(SpotLike).OrderByDescending(s => s.Peak).FirstOrDefault();
        var maxPeak = samples.Max(s => s.Peak);
        var threshold = profile.ProbeMinPeak > 0 ? profile.ProbeMinPeak : maxPeak * 0.5;
        var aboveThreshold = samples.Count(s => SpotLike(s) && s.Peak >= threshold);

        BeamSpotFindLog.Write($"   预扫结果：{samples.Count} 点（粗 {coarseCount} + 细 {fineCount}），峰值最大 {maxPeak:0.##}，" +
                              $"“像光斑”且过阈值 {aboveThreshold} 点（直径上限 {maxSpotDiameter:0.#}μm），阈值 {threshold:0.##}" +
                              $"（{(profile.ProbeMinPeak > 0 ? "手填" : "自动=最大峰值一半")}）");

        var seen = best.Peak > 0 && aboveThreshold > 0 && best.Peak >= threshold && threshold > 0;
        if (!seen)
        {
            await io.MoveAxisToAsync(axisName, center.Value, profile.SpeedPps, ct).ConfigureAwait(false);
            var msg = $"预扫没看到光斑（“像光斑”且过阈值的点 0 个，峰值最大 {maxPeak:0.##}，直径上限 {maxSpotDiameter:0.#}μm），已退回中心 {center.Value:0.###}";
            BeamSpotFindLog.Write($"   {msg}");
            return (false, msg);
        }

        await io.MoveAxisToAsync(axisName, best.Position, profile.SpeedPps, ct).ConfigureAwait(false);
        await Task.Delay(Math.Clamp(profile.ProbeSettleMs, 0, 3000), ct).ConfigureAwait(false);

        var msg2 = $"预扫定位到光斑：{axis.DisplayName} {center.Value:0.###} → {best.Position:0.###}" +
                   $"（峰值 {best.Peak:0.##}，直径 {best.Diameter:0.#}μm，阈值 {threshold:0.##}）";
        BeamSpotFindLog.Write($"   {msg2}");
        return (true, msg2);
    }

    /// <summary>把当前各轴坐标记成「最好位置」（输入XY/θZ、输出XYZ）。</summary>
    private static async Task<SpotBestPosition?> SaveBestPositionAsync(
        BeamSpotFindProfile profile, IBeamSpotFindIo io, int channel, string side,
        double peak, double diameter, double fitPercent, CancellationToken ct)
    {
        // 固定记这几根：输入X/Y/θZ + 输出X/Y/Z（用系统显示名，找不到再退回方案里配的轴名）
        var axisNames = new List<string> { "输入X", "输入Y", "输入θZ", "输出X", "输出Y", "输出Z" };
        foreach (var fallback in new[]
                 {
                     profile.InputXAxis, profile.InputYAxis, profile.InputThetaZAxis,
                     profile.OutputXAxis, profile.OutputYAxis
                 })
        {
            if (!string.IsNullOrWhiteSpace(fallback) &&
                !axisNames.Contains(fallback, StringComparer.OrdinalIgnoreCase))
                axisNames.Add(fallback);
        }

        // 光斑质量太差（散光/假光）不要记成「最好位置」，否则点「回到最好位置」会回到垃圾位置
        var maxDiameter = profile.GaussMaxDiameterUm > 0 ? Math.Max(2000, profile.GaussMaxDiameterUm) : 2000;
        if (diameter > maxDiameter || (profile.GaussMinFitPercent > 0 && fitPercent > 0 && fitPercent < profile.GaussMinFitPercent * 0.5))
        {
            BeamSpotFindLog.Write($"   光斑质量太差（直径 {diameter:0.#}μm、拟合 {fitPercent:0.#}%），不保存为 CH{channel} 最好位置");
            return null;
        }

        var targets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in axisNames.Where(n => !string.IsNullOrWhiteSpace(n)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var axis = FindAxis(name);
            if (axis is null)
                continue;

            var position = await io.ReadAxisPositionAsync(name, ct).ConfigureAwait(false);
            if (position is not null)
                targets[axis.DisplayName] = position.Value;
        }

        if (targets.Count == 0)
            return null;

        var record = new SpotBestPosition(channel, DateTime.Now, side, targets, peak, diameter, fitPercent)
        {
            SwitchChannel = profile.UseOpticalSwitch ? channel : 0,
            SwitchSettleMs = Math.Max(100, profile.SwitchSettleMs)
        };
        SpotBestPositionHub.Save(record);
        BeamSpotFindLog.Write($"   已保存 {record.Summary}");
        return record;
    }
    /// 执行完整找光斑流程（多通道 × 端 × 判据）。
    public static async Task<BeamSpotFindResult> RunAsync(
        BeamSpotFindProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        IBeamSpotFindIo? io = null)
    {
        var watch = Stopwatch.StartNew();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "（未命名）" : profile.Name;

        BeamSpotFindResult Fail(string message)
        {
            BeamSpotFindLog.Write($"!!! {message}");
            return new BeamSpotFindResult(false, message, Array.Empty<ChannelFindResult>(), null, null, null);
        }

        if (!MachineOperationCoordinator.TryAcquire("多通道找光斑", MachineOperationKind.Automation,
                out var operation, out var busyReason))
            return Fail(busyReason);
        using var operationScope = operation!;
        var usingHardware = io is null;

        if (!profile.Enabled)
            return Fail($"方案「{name}」已停用");
        if (profile.ScanStep <= 0 || profile.FineStep <= 0)
            return Fail("扫描步距必须大于 0");
        if (profile.ScanRange <= 0 || profile.FineRange <= 0)
            return Fail("扫描范围必须大于 0");

        var channels = (profile.Channels switch
        {
            SpotFindChannels.First => new List<int> { Math.Clamp(profile.FirstChannel, 1, 4) },
            SpotFindChannels.Last => new List<int> { Math.Clamp(profile.LastChannel, 1, 4) },
            _ => new List<int> { Math.Clamp(profile.FirstChannel, 1, 4), Math.Clamp(profile.LastChannel, 1, 4) }
        }).Distinct().ToList();

        var sides = profile.Sides switch
        {
            SpotFindSides.Input => new[] { "输入端" },
            SpotFindSides.Output => new[] { "输出端" },
            _ => new[] { "输入端", "输出端" }
        };

        io ??= new HardwareBeamSpotFindIo(profile);

        BeamSpotFindLog.Write($"=== 找最小光斑「{name}」开始：{profile.Describe()} ===");

        var results = new List<ChannelFindResult>();

        try
        {
            var referenceChannel = channels[0];

            if (profile.UseCouplingPosition)
            {
                progress?.Report($"回耦合位置「{profile.CouplingPositionName}」");
                var ok = await io.MoveToCouplingPositionAsync(profile.CouplingPositionName, ct).ConfigureAwait(false);
                if (!ok)
                    return Fail($"回不到耦合位置「{profile.CouplingPositionName}」");
                BeamSpotFindLog.Write($"   已回到耦合位置「{profile.CouplingPositionName}」");
            }

            foreach (var channel in channels)
            {
                ct.ThrowIfCancellationRequested();

                var channelText = channel == referenceChannel && channels.Count > 1
                    ? $"CH{channel}（参考）"
                    : $"CH{channel}";
                progress?.Report($"找光斑：{channelText}");

                if (channel != referenceChannel)
                {
                    await GotoChannelAsync(profile, io, channel, referenceChannel, progress, ct).ConfigureAwait(false);
                }
                else if (profile.UseOpticalSwitch)
                {
                    await io.SwitchChannelAsync(channel, ct).ConfigureAwait(false);
                    if (profile.SwitchSettleMs > 0)
                        await Task.Delay(profile.SwitchSettleMs, ct).ConfigureAwait(false);
                }

                // 智能化：切完光开关后先扫一遍分析仪横向轴，看光斑大概在哪，把光斑仪挪过去再找
                if (profile.ProbeBeforeFind)
                {
                    var probe = await ProbeSpotAsync(profile, io, progress, ct).ConfigureAwait(false);
                    if (!probe.Seen)
                    {
                        BeamSpotFindLog.Write($"   注意：{probe.Message}（继续按原流程找）");
                    }
                    else if (profile.CenterAfterProbe)
                    {
                        // 预扫只保证「看得到」：先把光斑挪到光斑仪中心，再开始后面的找光斑
                        progress?.Report("预扫后把光斑居中");
                        BeamSpotFindLog.Write("   预扫后先居中：把光斑移到光斑仪中心");
                        var centered = await CenterSpotAsync(profile, io, progress, ct, force: true).ConfigureAwait(false);
                        BeamSpotFindLog.Write(centered ? "   预扫后居中完成" : "   预扫后居中没收敛（继续原流程）");
                    }
                }

                var sideResults = new List<SideFindResult>();

                foreach (var side in sides)
                {
                    var isInput = side == "输入端";
                    var xAxis = isInput ? profile.InputXAxis : profile.OutputXAxis;
                    var yAxis = isInput ? profile.InputYAxis : profile.OutputYAxis;

                    var one = await FindSideAsync(profile, io, side, xAxis, yAxis, progress, ct).ConfigureAwait(false);
                    sideResults.Add(one);
                }

                var saved = false;
                if (profile.SaveCouplingPosition && channel == referenceChannel)
                {
                    var keys = new List<string> { profile.CenterAxis1, profile.CenterAxis2 };
                    saved = await io.SaveCouplingPositionAsync(profile.CouplingPositionName, keys, ct).ConfigureAwait(false);
                    BeamSpotFindLog.Write(saved
                        ? $"   已把 CH{channel} 的最佳位置保存到耦合位置「{profile.CouplingPositionName}」"
                        : "   保存耦合位置失败");
                }

                results.Add(new ChannelFindResult(channel, channelText, sideResults,
                    sideResults.All(s => s.Detail.Contains("已居中")), saved,
                    string.Join("\n", sideResults.Select(s => $"{s.SideText}：X={s.BestX:0.###} Y={s.BestY:0.###}"))));

                BeamSpotFindLog.Write($"  {channelText} 完成：{results[^1].Detail}");

                // 把 输入XY/θZ + 输出XYZ 的坐标记成这个通道的「最好位置」
                if (profile.SaveBestPositions)
                {
                    var bestSpot = sideResults.FirstOrDefault();

                    // 记录当时的光斑质量（峰值/高斯直径/拟合度）
                    var quality = await io.ReadSpotAsync(ct).ConfigureAwait(false);
                    var peak = quality?.Peak ?? 0;
                    var diameter = quality?.GaussDiameter ?? 0;
                    var fit = quality?.GaussFitPercent ?? 0;
                    if (fit > 0 && fit <= 1)
                        fit *= 100;

                    var savedBest = await SaveBestPositionAsync(profile, io, channel,
                        bestSpot?.SideText ?? "", peak, diameter, fit, ct).ConfigureAwait(false);

                    if (savedBest is not null)
                        progress?.Report($"已保存 {savedBest.ChannelText} 最好位置");
                }
            }

            // ---- θZ 扫角（可选）：找首尾通道 XY 最接近的角度 ----
            double? deltaBefore = null;
            double? deltaAfter = null;
            double? thetaDelta = null;
            IReadOnlyList<ThetaSweepPoint> thetaSweepPoints = Array.Empty<ThetaSweepPoint>();
            var sweepDone = false;

            if (profile.ThetaSweepEnabled && results.Count >= 2)
            {
                await GotoChannelAsync(profile, io, referenceChannel, referenceChannel, progress, ct).ConfigureAwait(false);

                var sweep = await SweepThetaZAsync(profile, io, results, progress, ct).ConfigureAwait(false);
                thetaSweepPoints = sweep.Points;

                if (sweep.Ok)
                {
                    deltaBefore = sweep.BeforeDistance;
                    deltaAfter = sweep.AfterDistance;
                    thetaDelta = sweep.MovedDeg;
                    sweepDone = true;
                    progress?.Report(sweep.Summary);
                    BeamSpotFindLog.Write($"   {sweep.Summary}");
                }
                else
                {
                    BeamSpotFindLog.Write($"   注意：θZ 扫角没完成（{sweep.Message}），继续用插值对齐");
                }
            }

            // ---- 首尾对齐（θZ 插值，扫角开了且成功就不重复做）----
            if (!sweepDone && profile.AlignChannels && results.Count >= 2)
            {
                var alignSide = profile.AlignSide == SpotFindSides.Output ? "输出端" : "输入端";
                var first = results[0].Sides.FirstOrDefault(s => s.SideText == alignSide);
                var last = results[^1].Sides.FirstOrDefault(s => s.SideText == alignSide);

                if (first?.BestX is not null && last?.BestX is not null)
                {
                    await GotoChannelAsync(profile, io, referenceChannel, referenceChannel, progress, ct).ConfigureAwait(false);

                    var thetaAxis = profile.AlignSide == SpotFindSides.Output
                        ? profile.OutputThetaZAxis
                        : profile.InputThetaZAxis;

                    var r = await AlignChannelsAsync(profile, io, thetaAxis, alignSide,
                        results, progress, ct).ConfigureAwait(false);

                    deltaBefore = r.Before;
                    deltaAfter = r.After;
                    thetaDelta = r.ThetaMoved;

                    if (r.Ok is false)
                        BeamSpotFindLog.Write($"   注意：首尾对齐没到公差内（ΔX {r.After:0.###}μm）：{r.Message}");
                }
            }

            // ---- 回最佳位置 ----
            if (profile.RestoreBest && results.Count > 0)
            {
                progress?.Report("回到最佳位置");
                var refResult = results.FirstOrDefault(r => r.ChannelText.Contains("参考")) ?? results[0];
                foreach (var side in sides)
                {
                    var isInput = side == "输入端";
                    var one = refResult.Sides.FirstOrDefault(s => s.SideText == side);
                    if (one?.BestX is not null)
                        await io.MoveAxisToAsync(isInput ? profile.InputXAxis : profile.OutputXAxis, one.BestX.Value, profile.SpeedPps, ct).ConfigureAwait(false);
                    if (one?.BestY is not null)
                        await io.MoveAxisToAsync(isInput ? profile.InputYAxis : profile.OutputYAxis, one.BestY.Value, profile.SpeedPps, ct).ConfigureAwait(false);
                }
            }

            var final = new BeamSpotFindResult(true,
                $"找光斑完成：{results.Count} 个通道，用时 {watch.ElapsedMilliseconds} ms",
                results, deltaBefore, deltaAfter, thetaDelta)
            {
                ThetaSweepPoints = thetaSweepPoints
            };

            BeamSpotFindLog.Write($"=== {final.Message} ===");
            return final;
        }
        catch (OperationCanceledException)
        {
            BeamSpotFindLog.Write($"=== 找光斑已取消（{watch.ElapsedMilliseconds} ms） ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(false);
            return new BeamSpotFindResult(false, "已取消", results, null, null, null);
        }
        catch (Exception ex)
        {
            BeamSpotFindLog.Write($"=== 找光斑异常：{ex.GetType().Name} - {ex.Message} ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(false);
            return new BeamSpotFindResult(false, $"异常：{ex.GetType().Name} - {ex.Message}", results, null, null, null);
        }
    }

    /// <summary>
    /// 首尾对齐（插值法）：用「ΔX(θZ) 近似直线」这个物理事实，先测一个点，
    /// 之后每次用已测点做最小二乘拟合，直接算出过零点（ΔX=0 的角度），迭代收敛。
    /// 比「每次试探一个方向再回退」少一半测量。
    /// <para>ΔX = 尾通道最佳 X − 首通道最佳 X（按光斑直径找的最佳位置）</para>
    /// </summary>
    // ================= θZ 扫角：找首尾通道 XY 最接近的角度 =================

    /// <summary>一次扫角的结果。</summary>
    public sealed record ThetaSweepResult(
        bool Ok,
        string Message,
        double BestThetaDeg,
        double MovedDeg,
        double BeforeDistance,
        double AfterDistance,
        double FinalXFirst,
        double FinalYFirst,
        double FinalXLast,
        double FinalYLast,
        IReadOnlyList<ThetaSweepPoint> Points)
    {
        /// 结果摘要文本。
        public string Summary => Ok
            ? $"θZ 扫角：最佳 {BestThetaDeg:0.####}°（转了 {MovedDeg:+0.####;-0.####}°），首尾 XY 距离 {BeforeDistance:0.###} → {AfterDistance:0.###}μm"
            : Message;
    }

    /// <summary>
    /// θZ 扫角：以首通道最好位置为参考，在 ±ThetaSweepRangeDeg 内按步距转 θZ，
    /// 每个角度下分别局部找首通道、尾通道的最佳 XY，取「两者 XY 距离最小」的角度。
    /// 最后停在该角度，并把两通道的最终 XY 写日志、保存最好位置。
    /// <para>
    /// 比「按灵敏度插值」慢（每个角度要扫两通道 XY），但结果直接就是实测最优角度，
    /// 适合 X/Y 存在交叉影响、或者现场想让程序自己找的情况。
    /// </para>
    /// </summary>
    public static async Task<ThetaSweepResult> SweepThetaZAsync(
        BeamSpotFindProfile profile,
        IBeamSpotFindIo io,
        IReadOnlyList<ChannelFindResult> results,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var thetaAxisName = profile.ThetaSweepAxisName?.Trim() ?? "";
        if (thetaAxisName.Length == 0)
            return new ThetaSweepResult(false, "没配扫角轴", 0, 0, 0, 0, 0, 0, 0, 0, Array.Empty<ThetaSweepPoint>());

        var thetaAxis = FindAxis(thetaAxisName);
        if (thetaAxis is null)
            return new ThetaSweepResult(false, $"扫角轴「{thetaAxisName}」不在系统里", 0, 0, 0, 0, 0, 0, 0, 0, Array.Empty<ThetaSweepPoint>());

        var alignSide = profile.AlignSide == SpotFindSides.Output ? "输出端" : "输入端";
        var isInput = alignSide == "输入端";
        var xAxis = isInput ? profile.InputXAxis : profile.OutputXAxis;
        var yAxis = isInput ? profile.InputYAxis : profile.OutputYAxis;

        var firstResult = results[0];
        var lastResult = results[^1];
        var firstSide = firstResult.Sides.FirstOrDefault(s => s.SideText == alignSide);
        var lastSide = lastResult.Sides.FirstOrDefault(s => s.SideText == alignSide);

        var start = await io.ReadAxisPositionAsync(thetaAxisName, ct).ConfigureAwait(false);
        if (start is null)
            return new ThetaSweepResult(false, "读不到 θZ 当前位置", 0, 0, 0, 0, 0, 0, 0, 0, Array.Empty<ThetaSweepPoint>());

        var range = Math.Max(0.01, Math.Abs(profile.ThetaSweepRangeDeg));
        var step = Math.Max(0.002, Math.Abs(profile.ThetaSweepStepDeg));
        var localRange = Math.Max(2, Math.Abs(profile.ThetaSweepLocalRangeUm));
        var localStep = Math.Max(0.5, Math.Abs(profile.ThetaSweepLocalStepUm));

        var firstX = firstSide?.BestX;
        var firstY = firstSide?.BestY;
        var lastX = lastSide?.BestX;
        var lastY = lastSide?.BestY;
        if (firstX is null || firstY is null || lastX is null || lastY is null)
            return new ThetaSweepResult(false, "首/尾通道没有最佳 XY（先各自找完再扫角）", 0, 0, 0, 0, 0, 0, 0, 0, Array.Empty<ThetaSweepPoint>());

        BeamSpotFindLog.Write($"=== θZ 扫角开始：轴 {thetaAxis.DisplayName}，当前 {start.Value:0.###}°，" +
                              $"范围 ±{range:0.###}°，步距 {step:0.###}°，每点局部 {localRange:0.#}/{localStep:0.#}μm，" +
                              $"首通道 {firstResult.Channel}，尾通道 {lastResult.Channel}，找 {alignSide} XY ===");

        // 扫角时切通道必须把分析仪（通道轴）也挪到对应通道，否则光斑根本不在视场里
        var profilerBaseChannel = lastResult.Channel;
        double? profilerBasePosition = null;
        if (profile.MoveChannelAxis && !string.IsNullOrWhiteSpace(profile.ChannelAxisName))
        {
            profilerBasePosition = await io.ReadAxisPositionAsync(profile.ChannelAxisName, ct).ConfigureAwait(false);
            if (profilerBasePosition is not null)
                BeamSpotFindLog.Write($"   扫角起始时分析仪在 CH{profilerBaseChannel} 位置 {profilerBasePosition:0.###}μm（通道轴 {profile.ChannelAxisName}，间距 {profile.ChannelStepMicrons:0.###}μm）");
        }

        var maximize = SpotFindMetrics.IsMaximize(profile.Metric);

        // 在 center 附近扫一小段，返回最佳位置（不用直径早停，避免扫角时误停）
        async Task<double> ScanSmallAsync(string axisName, double center, double range, double step, string label)
        {
            range = Math.Max(1, range);
            step = Math.Max(0.2, step);
            var count = Math.Clamp((int)Math.Floor(2 * range / step) + 1, 3, 15);
            var useStep = 2 * range / (count - 1);
            var startPos = center - range;

            var samples = new List<(double Position, double Value)>(count);
            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var target = startPos + i * useStep;
                await io.MoveAxisToAsync(axisName, target, profile.SpeedPps, ct).ConfigureAwait(false);
                await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);
                var value = await MeasureAsync(profile, io, ct).ConfigureAwait(false);
                if (value is not null)
                    samples.Add((target, value.Value));
            }

            if (samples.Count == 0)
                return center;

            var bestIndex = 0;
            for (var i = 1; i < samples.Count; i++)
            {
                var better = maximize ? samples[i].Value > samples[bestIndex].Value : samples[i].Value < samples[bestIndex].Value;
                if (better)
                    bestIndex = i;
            }

            var bestPos = samples[bestIndex].Position;

            // 三点抛物线求亚步距顶点：扫角时距离会被网格量化，靠它才能分辨出真实最佳角度
            if (bestIndex > 0 && bestIndex < samples.Count - 1)
            {
                var x1 = samples[bestIndex - 1].Position;
                var y1 = samples[bestIndex - 1].Value;
                var x2 = samples[bestIndex].Position;
                var y2 = samples[bestIndex].Value;
                var x3 = samples[bestIndex + 1].Position;
                var y3 = samples[bestIndex + 1].Value;
                var h = x2 - x1;
                var a = (y1 - 2 * y2 + y3) / (2 * h * h);
                if ((maximize && a < 0) || (!maximize && a > 0))
                {
                    var b = (y3 - y1) / (2 * h) - 2 * a * x2;
                    var vertex = -b / (2 * a);
                    if (vertex > x1 && vertex < x3)
                        bestPos = vertex;
                }
            }

            await io.MoveAxisToAsync(axisName, bestPos, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);
            return bestPos;
        }

        async Task<(double X, double Y, double Peak, double Diameter, double Fit)> LocalBestAsync(
            int channel, double cx, double cy, double range, double step)
        {
            // 先切光开关、再把分析仪挪到该通道位置（两步都要，缺一个光斑就不在视场）
            if (profilerBasePosition is not null)
                await MoveProfilerToChannelAsync(profile, io, channel, profilerBaseChannel, profilerBasePosition.Value, ct).ConfigureAwait(false);

            if (profile.UseOpticalSwitch)
            {
                await io.SwitchChannelAsync(channel, ct).ConfigureAwait(false);
                if (profile.SwitchSettleMs > 0)
                    await Task.Delay(profile.SwitchSettleMs, ct).ConfigureAwait(false);
            }

            var x = await ScanSmallAsync(xAxis, cx, range, step, $"CH{channel} X").ConfigureAwait(false);
            var y = await ScanSmallAsync(yAxis, cy, range, step, $"CH{channel} Y").ConfigureAwait(false);

            var spot = await io.ReadSpotAsync(ct).ConfigureAwait(false);
            var peak = spot?.Peak ?? 0;
            var diameter = spot?.GaussDiameter ?? 0;
            var fit = spot?.GaussFitPercent ?? 0;
            if (fit > 0 && fit <= 1)
                fit *= 100;

            return (x, y, peak, diameter, fit);
        }

        async Task<ThetaSweepPoint?> MeasureAtAngleAsync(double theta, double range, double step)
        {
            await io.MoveAxisToAsync(thetaAxisName, theta, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs * 2, 20, 3000), ct).ConfigureAwait(false);

            var f = await LocalBestAsync(firstResult.Channel, firstX.Value, firstY.Value, range, step).ConfigureAwait(false);
            var l = await LocalBestAsync(lastResult.Channel, lastX.Value, lastY.Value, range, step).ConfigureAwait(false);

            var point = new ThetaSweepPoint(theta, f.X, f.Y, l.X, l.Y);
            BeamSpotFindLog.Write($"   {point.Summary}");
            progress?.Report($"θZ 扫角 {point.ThetaText}：距离 {point.Distance:0.###}μm");
            return point;
        }

        var points = new List<ThetaSweepPoint>();
        // 细化后的分辨率（角度及局部找峰）
        var fineRangeForFinal = Math.Max(4, localRange / 2);
        var fineLocalStepForFinal = Math.Max(0.5, localStep / 3);
        var count0 = Math.Clamp((int)Math.Floor(2 * range / step) + 1, 3, 41);
        var actualStep = 2 * range / (count0 - 1);

        for (var i = 0; i < count0; i++)
        {
            ct.ThrowIfCancellationRequested();
            var theta = start.Value - range + i * actualStep;
            var point = await MeasureAtAngleAsync(theta, localRange, localStep).ConfigureAwait(false);
            if (point is not null)
                points.Add(point);
        }

        if (points.Count == 0)
            return new ThetaSweepResult(false, "扫角没测到有效点", 0, 0, 0, 0, 0, 0, 0, 0, points);

        var startPoint = points.OrderBy(p => Math.Abs(p.ThetaDeg - start.Value)).First();
        var best = points.OrderBy(p => p.Distance).First();

        // 细化：在最佳角度附近再扫一次（步距/5）
        if (profile.ThetaSweepRefine && points.Count >= 3)
        {
            // 细化时局部找峰也收紧（范围/2、步距/3），否则距离会被粗网格量化，看不出真实最佳角
            var fineRange = Math.Max(4, localRange / 2);
            var fineLocalStep = Math.Max(0.5, localStep / 3);
            var fineStep = Math.Max(0.002, actualStep / 5);
            var fineCount = Math.Clamp((int)Math.Floor(2 * actualStep / fineStep) + 1, 3, 9);
            var fineStart = best.ThetaDeg - actualStep;
            BeamSpotFindLog.Write($"   θZ 扫角细化：{fineStart:0.###}~{best.ThetaDeg + actualStep:0.###}°，步距 {fineStep:0.###}°");

            for (var i = 0; i < fineCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                var theta = fineStart + i * fineStep;
                if (points.Any(p => Math.Abs(p.ThetaDeg - theta) < fineStep * 0.2))
                    continue;

                var point = await MeasureAtAngleAsync(theta, fineRange, fineLocalStep).ConfigureAwait(false);
                if (point is not null)
                    points.Add(point);
            }

            best = points.OrderBy(p => p.Distance).First();
        }

        // 停到最佳角度，再测一次做最终确认（用细化后的分辨率）
        var final = await MeasureAtAngleAsync(best.ThetaDeg, fineRangeForFinal, fineLocalStepForFinal).ConfigureAwait(false);
        if (final is not null)
        {
            best = final;
            points.Add(final);
        }

        // 把首尾最终位置保存成「最好位置」：先切到该通道、挪到它的最佳 XY、读质量再保存
        if (profile.SaveBestPositions)
        {
            foreach (var (channel, x, y) in new[]
                     {
                         (firstResult.Channel, best.XFirst, best.YFirst),
                         (lastResult.Channel, best.XLast, best.YLast)
                     })
            {
                if (profile.UseOpticalSwitch)
                {
                    await io.SwitchChannelAsync(channel, ct).ConfigureAwait(false);
                    if (profile.SwitchSettleMs > 0)
                        await Task.Delay(profile.SwitchSettleMs, ct).ConfigureAwait(false);
                }

                await io.MoveAxisToAsync(xAxis, x, profile.SpeedPps, ct).ConfigureAwait(false);
                await io.MoveAxisToAsync(yAxis, y, profile.SpeedPps, ct).ConfigureAwait(false);
                await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);

                var spot = await io.ReadSpotAsync(ct).ConfigureAwait(false);
                var peak = spot?.Peak ?? 0;
                var diameter = spot?.GaussDiameter ?? 0;
                var fit = spot?.GaussFitPercent ?? 0;
                if (fit > 0 && fit <= 1)
                    fit *= 100;

                await SaveBestPositionAsync(profile, io, channel, alignSide, peak, diameter, fit, ct).ConfigureAwait(false);
            }
        }

        // 分析仪挪回首通道位置（扫角过程中停在尾通道）
        if (profilerBasePosition is not null)
            await MoveProfilerToChannelAsync(profile, io, firstResult.Channel, profilerBaseChannel, profilerBasePosition.Value, ct).ConfigureAwait(false);

        // 回到参考通道
        if (profile.UseOpticalSwitch)
        {
            try
            {
                await io.SwitchChannelAsync(Math.Clamp(firstResult.Channel, 1, 4), ct).ConfigureAwait(false);
                if (profile.SwitchSettleMs > 0)
                    await Task.Delay(profile.SwitchSettleMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch
            {
                // 切不回去不影响结果
            }
        }

        var moved = best.ThetaDeg - start.Value;
        var message = $"θZ 扫角完成：{points.Count} 个角度，最佳 {best.ThetaDeg:0.####}°（{moved:+0.####;-0.####}°），" +
                      $"首尾 XY 距离 {startPoint.Distance:0.###} → {best.Distance:0.###}μm" +
                      $"（首 ({best.XFirst:0.###},{best.YFirst:0.###})、尾 ({best.XLast:0.###},{best.YLast:0.###})）";
        BeamSpotFindLog.Write($"=== {message} ===");

        return new ThetaSweepResult(true, message, best.ThetaDeg, moved, startPoint.Distance, best.Distance,
            best.XFirst, best.YFirst, best.XLast, best.YLast, points);
    }

    private static async Task<(bool Ok, double Before, double After, double ThetaMoved, string Message)> AlignChannelsAsync(
        BeamSpotFindProfile profile,
        IBeamSpotFindIo io,
        string thetaAxisName,
        string alignSideText,
        IReadOnlyList<ChannelFindResult> results,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        // 对齐时要切通道，分析仪（通道轴）必须跟着挪到对应通道；基准取「当前所在通道 + 位置」
        var alignBaseChannel = results[^1].Channel;
        double? alignBasePosition = null;
        if (profile.MoveChannelAxis && !string.IsNullOrWhiteSpace(profile.ChannelAxisName))
            alignBasePosition = await io.ReadAxisPositionAsync(profile.ChannelAxisName, ct).ConfigureAwait(false);

        double BestXOf(int index)
            => results[index].Sides.FirstOrDefault(s => s.SideText == alignSideText)?.BestX ?? double.NaN;

        var xFirst = BestXOf(0);
        var xLast = BestXOf(results.Count - 1);
        var before = xLast - xFirst;

        if (double.IsNaN(before))
            return (false, double.NaN, double.NaN, 0, "首尾最佳 X 缺失，无法对齐");

        var tol = Math.Max(0.5, profile.AlignToleranceUm);
        if (Math.Abs(before) <= tol)
        {
            BeamSpotFindLog.Write($"   首尾本来就对齐（ΔX {before:0.###}μm ≤ {tol:0.###}μm）");
            if (alignBasePosition is not null)
                await MoveProfilerToChannelAsync(profile, io, results[0].Channel, alignBaseChannel, alignBasePosition.Value, ct).ConfigureAwait(false);

            return (true, before, before, 0, "");
        }

        var thetaAxis = FindAxis(thetaAxisName)
                        ?? throw new InvalidOperationException($"轴「{thetaAxisName}」不在 Motor.ini 中");
        var start = await io.ReadAxisPositionAsync(thetaAxisName, ct).ConfigureAwait(false)
                    ?? throw new InvalidOperationException($"读不到「{thetaAxis.DisplayName}」当前位置");

        var probe = Math.Clamp(profile.AlignProbeDeg, 0.001, 5);
        var maxStep = Math.Max(0.01, Math.Abs(profile.AlignMaxStepDeg));
        var iterations = Math.Max(1, Math.Clamp(profile.AlignMaxIterations, 1, 10));

        // 已测点：(θZ 角度, 对应的 ΔX)。用这些点拟合直线 ΔX = a + b·θZ，取 ΔX=0 的角度。
        var points = new List<(double Theta, double Delta)> { (start, before) };
        var position = start;
        var delta = before;

        for (var iter = 1; iter <= iterations; iter++)
        {
            ct.ThrowIfCancellationRequested();

            if (Math.Abs(delta) <= tol)
            {
                BeamSpotFindLog.Write($"   首尾对齐完成（第 {iter} 次）：ΔX {before:0.###} → {delta:0.###}μm，" +
                                      $"θZ 共转 {position - start:0.####}°");
                break;
            }

            double candidate;
            if (points.Count == 1)
            {
                // 第一个试探：不知道灵敏度方向，先朝使 ΔX 变小的方向试一个 probe
                candidate = position - Math.Sign(delta) * probe;
                BeamSpotFindLog.Write($"   对齐试探：θZ {position - start:0.####}° → {candidate - start:0.####}°（试探 ±{probe:0.###}°）");
            }
            else
            {
                var (a, b) = FitLine(points);
                if (Math.Abs(b) < 1e-6)
                    return (false, before, delta, position - start, "θZ 转了但首尾差没变化：检查对齐轴/光开关配置");

                var zero = -a / b;
                candidate = Math.Clamp(zero, position - maxStep, position + maxStep);
                BeamSpotFindLog.Write($"   对齐插值：{points.Count} 个点拟合 ΔX = {a:0.###} + {b:0.###}·θZ，" +
                                      $"过零点 θZ={zero:0.####}°，本次走到 {candidate - start:0.####}°");
            }

            if (Math.Abs(candidate - position) < 1e-5)
            {
                BeamSpotFindLog.Write("   对齐插值算出的角度和当前角度一样，停止迭代");
                break;
            }

            position = candidate;
            progress?.Report($"首尾对齐：θZ {position - start:+0.####;-0.####}°");
            await io.MoveAxisToAsync(thetaAxisName, position, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);

            var measured = await MeasureAlignDeltaAsync(profile, io, alignSideText, results, alignBaseChannel, alignBasePosition, ct).ConfigureAwait(false);
            if (measured is null)
                return (false, before, double.NaN, position - start, "对齐测量失败");

            delta = measured.Value;
            points.Add((position, delta));
            BeamSpotFindLog.Write($"   → θZ {position - start:0.####}°，ΔX 实测 {delta:0.###}μm");
        }

        // 对齐成功：把输入 X 平移回首通道原来的最佳 X（避免整体偏移）
        if (Math.Abs(delta) <= tol && profile.InterpCompensateX && !double.IsNaN(xFirst))
        {
            var currentX = await io.ReadAxisPositionAsync(profile.InputXAxis, ct).ConfigureAwait(false);
            if (currentX is not null && Math.Abs(currentX.Value - xFirst) > 1)
            {
                BeamSpotFindLog.Write($"   对齐后补偿：输入X {currentX.Value:0.###} → {xFirst:0.###}（回到首通道原最佳）");
                await io.MoveAxisToAsync(profile.InputXAxis, xFirst, profile.SpeedPps, ct).ConfigureAwait(false);
                await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);
            }
        }

        var finalOk = Math.Abs(delta) <= tol;
        if (!finalOk)
            BeamSpotFindLog.Write($"   注意：迭代 {iterations} 次后 ΔX 仍是 {delta:0.###}μm（公差 {tol:0.###}）");

        // 分析仪挪回首通道（对齐过程中停在最后通道）
        if (alignBasePosition is not null)
            await MoveProfilerToChannelAsync(profile, io, results[0].Channel, alignBaseChannel, alignBasePosition.Value, ct).ConfigureAwait(false);

        return (finalOk, before, delta, position - start,
            finalOk ? "" : $"迭代 {iterations} 次后 ΔX 仍是 {delta:0.###}μm（公差 {tol:0.###}）");
    }

    /// <summary>最小二乘拟合直线 y = a + b·x（点少于 2 个时返回 (y0, 0)）。</summary>
    private static (double A, double B) FitLine(List<(double Theta, double Delta)> points)
    {
        if (points.Count < 2)
            return (points.Count == 1 ? points[0].Delta : 0, 0);

        var n = points.Count;
        var meanX = points.Average(p => p.Theta);
        var meanY = points.Average(p => p.Delta);

        var sxx = points.Sum(p => (p.Theta - meanX) * (p.Theta - meanX));
        var sxy = points.Sum(p => (p.Theta - meanX) * (p.Delta - meanY));

        if (Math.Abs(sxx) < 1e-12)
            return (meanY, 0);

        var b = sxy / sxx;
        return (meanY - b * meanX, b);
    }

    /// <summary>
    /// 重新测量首尾的最佳 X 差：在每个通道「上次最佳 X」附近做局部三点抛物线找峰（直径最小），
    /// 只测一小段（InterpLocalRangeUm），比整段细扫快很多。
    /// </summary>
    private static async Task<double?> MeasureAlignDeltaAsync(
        BeamSpotFindProfile profile,
        IBeamSpotFindIo io,
        string alignSideText,
        IReadOnlyList<ChannelFindResult> results,
        int baseChannel,
        double? basePosition,
        CancellationToken ct)
    {
        var isInput = alignSideText == "输入端";
        var xAxis = isInput ? profile.InputXAxis : profile.OutputXAxis;
        var range = Math.Max(2, profile.InterpLocalRangeUm);
        var step = Math.Clamp(profile.InterpLocalStepUm, 0.5, 20);

        var values = new List<double>();
        foreach (var channelResult in results)
        {
            await io.SwitchChannelAsync(channelResult.Channel, ct).ConfigureAwait(false);
            if (profile.SwitchSettleMs > 0)
                await Task.Delay(profile.SwitchSettleMs, ct).ConfigureAwait(false);

            var previousBest = channelResult.Sides.FirstOrDefault(s => s.SideText == alignSideText)?.BestX;
            if (previousBest is null)
            {
                var coarse = await ScanAxisAsync(profile, io, xAxis, profile.RangeOfX, profile.StepOfX,
                    $"对齐 CH{channelResult.Channel} 粗扫X", null, ct).ConfigureAwait(false);
                previousBest = coarse.BestPosition;
            }

            // 先在实际轴位置附近做一次小范围扫描（覆盖上次最佳 ±range），
            // 再用三点抛物线收敛：θZ 转过之后最佳 X 可能已经跑出几 μm，只靠抛物线会追不上。
            var compactStep = Math.Max(1, Math.Min(step, range / 2));
            var localScan = await ScanAxisAsync(profile, io, xAxis, range, compactStep,
                $"对齐 CH{channelResult.Channel} 局部扫描", null, ct).ConfigureAwait(false);

            var fine = await FineSearchAsync(profile, io, xAxis, localScan.BestPosition,
                Math.Max(1, compactStep / 2), Math.Max(0.5, compactStep / 4),
                $"对齐 CH{channelResult.Channel} 局部找峰", null, ct).ConfigureAwait(false);

            values.Add(fine.BestPosition);
        }

        return values.Count == 2 ? values[1] - values[0] : null;
    }

    private static double Median(IEnumerable<double> values) => CouplingMath.Median(values);

    /// <summary>真实硬件实现。</summary>
    private sealed class HardwareBeamSpotFindIo : IBeamSpotFindIo
    {
        private readonly BeamSpotFindProfile _profile;

        public HardwareBeamSpotFindIo(BeamSpotFindProfile profile) => _profile = profile;

        public async Task MoveAxisToAsync(string axisName, double target, double speedPps, CancellationToken ct)
        {
            var axis = FindAxis(axisName)
                       ?? throw new InvalidOperationException($"轴「{axisName}」不在 Motor.ini 中");

            await WaitIdleAsync(axis.Key, ct).ConfigureAwait(false);

            var current = await ReadAxisPositionAsync(axisName, ct).ConfigureAwait(false);
            if (current is not null && Math.Abs(target - current.Value) < 1)
                return;

            var speed = speedPps > 0 ? speedPps : Math.Max(10, axis.DefaultSpeed > 0 ? axis.DefaultSpeed : 2000);
            var result = await MotionHub.Service.MoveToAsync(axis.Key, target, speed, ct).ConfigureAwait(false);

            if (!result.Success)
            {
                if (result.Message.Contains("步距过小"))
                    return;

                throw new InvalidOperationException(result.Message);
            }

            await WaitIdleAsync(axis.Key, ct).ConfigureAwait(false);
        }

        public async Task<double?> ReadAxisPositionAsync(string axisName, CancellationToken ct)
        {
            var axis = FindAxis(axisName);
            if (axis is null)
                return null;

            var (ok, value) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
            return ok ? value : null;
        }

        public async Task<SpotSample?> ReadSpotAsync(CancellationToken ct)
        {
            var service = BeamProfilerHub.Service;
            if (!service.IsConnected)
                return null;

            var slit = Math.Max(1, BeamProfilerHub.Settings.SlitWidthMicrons);
            var frame = await service.AcquireAsync(ct).ConfigureAwait(false);
            if (frame is null || !frame.Valid)
                return null;

            var px = frame.FindProfile(slit, 0);
            var py = frame.FindProfile(slit, 1);
            if (px is null || !px.HasData || py is null || !py.HasData)
                return null;

            var widthX = px.Calculation.BeamWidthClip > 0 ? px.Calculation.BeamWidthClip : px.Calculation.Sigma * 4;
            var widthY = py.Calculation.BeamWidthClip > 0 ? py.Calculation.BeamWidthClip : py.Calculation.Sigma * 4;
            var peak = Math.Max(px.Calculation.PeakIntensity, py.Calculation.PeakIntensity);


            // 高斯拟合信息（防假光）：直径取两方向较大者，拟合度取较小者（有一边不像高斯就不算真光）
            var gaussDia = Math.Max(px.Calculation.GaussianFitDiameter, py.Calculation.GaussianFitDiameter);
            var fitPercent = Math.Min(px.Calculation.GaussianFitPercentage, py.Calculation.GaussianFitPercentage);

            return new SpotSample(px.Calculation.PeakPosition, py.Calculation.PeakPosition, widthX, widthY, peak,
                gaussDia, fitPercent);
        }

        public async Task<double?> ReadPowerAsync(string sensorName, CancellationToken ct)
        {
            var sensor = SensorHub.EnabledSensors
                .FirstOrDefault(s => string.Equals(s.Name, sensorName, StringComparison.OrdinalIgnoreCase))
                ?? SensorHub.EnabledSensors.FirstOrDefault(s => s.Kind == SensorKinds.Power);

            if (sensor is null)
                return null;

            var reading = await SensorService.ReadAsync(sensor, ct).ConfigureAwait(false);
            return reading.Ok ? reading.Value : null;
        }

        public async Task SwitchChannelAsync(int channel, CancellationToken ct)
        {
            if (!_profile.UseOpticalSwitch || channel <= 0)
                return;

            await AwgWpf.OpticalSwitch.OpticalSwitchHub.Service.SwitchChannelAsync(channel, ct).ConfigureAwait(false);
        }

        public async Task<bool> MoveToCouplingPositionAsync(string name, CancellationToken ct)
        {
            var position = CouplingHub.Find(name);
            if (position is null)
            {
                BeamSpotFindLog.Write($"   !!! 找不到耦合位置「{name}」");
                return false;
            }

            foreach (var axisKey in position.AxisTargets.Keys.ToList())
            {
                try
                {
                    await WaitIdleAsync(axisKey, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch
                {
                    throw;
                }
            }

            var result = await CouplingPositionRunner.MoveToAsync(position, null, ct).ConfigureAwait(false);
            if (!result.Success)
                BeamSpotFindLog.Write($"   !!! 回耦合位置「{name}」失败：{result.Message}");

            return result.Success;
        }

        public async Task<bool> SaveCouplingPositionAsync(string name, IReadOnlyList<string> axisKeys, CancellationToken ct)
        {
            var targets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in axisKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var axis = FindAxis(key);
                if (axis is null)
                    continue;

                var (ok, value) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
                if (ok)
                    targets[axis.Key] = value;
            }

            if (targets.Count == 0)
                return false;

            var existing = CouplingHub.Find(name)?.Clone();
            var position = existing ?? new CouplingPosition { Name = name };
            foreach (var pair in targets)
                position.Set(pair.Key, pair.Value);

            var list = CouplingHub.Positions.Select(p => p.Clone()).ToList();
            var index = list.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                list[index] = position;
            else
                list.Add(position);

            CouplingHub.Update(list);
            // 日志用系统显示名（不要用 Motor.ini 段名，如 Output θZ）
            static string DisplayOf(string key)
                => MotionHub.Axes.FirstOrDefault(a => string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase))?.DisplayName ?? key;

            BeamSpotFindLog.Write($"   已保存耦合位置「{name}」：" +
                                  string.Join("，", targets.Select(t => $"{DisplayOf(t.Key)}={t.Value:0.###}")));
            return true;
        }

        private static async Task WaitIdleAsync(string axisKey, CancellationToken ct, int timeoutMs = 15000)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < timeoutMs)
            {
                ct.ThrowIfCancellationRequested();
                bool? moving;
                try
                {
                    moving = await MotionHub.Service.IsMovingAsync(axisKey).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    throw new InvalidOperationException($"读不到轴「{axisKey}」的运动状态", ex);
                }

                if (moving is null)
                    throw new InvalidOperationException($"轴「{axisKey}」运动状态不可用");
                if (!moving.Value)
                    return;

                await Task.Delay(20, ct).ConfigureAwait(false);
            }

            throw new InvalidOperationException($"轴「{axisKey}」15s 内没停下来");
        }
    }
}
