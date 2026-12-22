using System.Diagnostics;
using AwgWpf.Beam;
using AwgWpf.Motor;
using AwgWpf.Motion;

namespace AwgWpf.Coupling;

/// <summary>光角度计算用到的「外部世界」——硬件实现见 <see cref="HardwareOpticalAngleIo"/>，测试用假的。</summary>
public interface IOpticalAngleIo
{
    /// <summary>切光开关（channel ≤ 0 表示不切）。</summary>
    Task SwitchChannelAsync(int channel, CancellationToken ct);

    /// <summary>把某根轴相对移动 deltaMicrons（μm）。</summary>
    Task MoveAxisAsync(string axisName, double deltaMicrons, CancellationToken ct);

    /// <summary>读一次光斑（质心 + 宽度，μm）。读不到返回 null。</summary>
    Task<OpticalAngleRunner.SpotReading?> ReadSpotAsync(CancellationToken ct);

    /// <summary>读某根轴当前位置（μm）；读不到返回 null。</summary>
    Task<double?> ReadAxisPositionAsync(string axisName, CancellationToken ct);

    /// <summary>把某根轴**绝对移动**到 target（μm），speedPps ≤ 0 时用轴默认速度。</summary>
    Task MoveAxisToAsync(string axisName, double targetMicrons, double speedPps, CancellationToken ct);

    /// <summary>移动到命名耦合位置（找不到/失败返回 false）。</summary>
    Task<bool> MoveToCouplingPositionAsync(string name, CancellationToken ct);

    /// <summary>把指定轴的当前位置保存进命名耦合位置（没有就新建）。</summary>
    Task<bool> SaveCouplingPositionAsync(string name, IReadOnlyList<string> axisKeys, CancellationToken ct);
}

/// <summary>
/// 光角度 / 发散角计算：切光开关 → **先居中原点** → 近场采样 → 挪到远场采样 → 算 → 挪回。
/// <para>
/// 公式和原工程一致（frmMain.cs 的 TestGBYJC / CalcDivergenceDeg）：
/// <code>
/// 光角度 θx = (远场质心X − 近场质心X) / 远近场距离   （小角度，弧度 → 度）
/// 发散角(全角) Dx = (远场宽度X − 近场宽度X) / 远近场距离
/// </code>
/// 长度都用 μm，两个量相除单位抵消，乘 180/π 得度。
/// </para>
/// </summary>
public static class OpticalAngleRunner
{
    /// <summary>
    /// 兜底纠正轴映射（现场：远场=输出X、光斑X方向=输出Y、光斑Y方向=输出Z）。
    /// 只要发现「居中轴」和「远场轴」是同一根，就改 —— 否则居中会把远场轴带跑/撞限位。
    /// </summary>
    public static string FixAxes(OpticalAngleProfile profile)
    {
        AwgWpf.Motor.AxisConfig? Find(string name)
            => BeamSpotRunner.FindAxis(name)
               ?? MotionHub.Axes.FirstOrDefault(a => string.Equals(a.DisplayName, name, StringComparison.OrdinalIgnoreCase));

        var far = Find("输出X") ?? Find("Output X");
        var spotX = Find("输出Y") ?? Find("输出y") ?? Find("Output Y");
        var spotY = Find("输出Z") ?? Find("Output Z");
        if (far is null || spotX is null || spotY is null)
            return "";

        var changes = new List<string>();

        void Apply(string role, string? current, AwgWpf.Motor.AxisConfig target, Action<string> set)
        {
            var axis = BeamSpotRunner.FindAxis(current ?? "")
                       ?? MotionHub.Axes.FirstOrDefault(a =>
                           string.Equals(a.DisplayName, current, StringComparison.OrdinalIgnoreCase));
            if (axis is not null && string.Equals(axis.DisplayName, target.DisplayName, StringComparison.OrdinalIgnoreCase))
                return;

            changes.Add($"{role}「{(axis?.DisplayName ?? current ?? "?")}」→「{target.DisplayName}」");
            set(target.DisplayName);
        }

        Apply("光斑X方向轴", profile.AnalyzerXAxis, spotX, v => profile.AnalyzerXAxis = v);
        Apply("光斑Y方向轴", profile.AnalyzerYAxis, spotY, v => profile.AnalyzerYAxis = v);

        // 轴名一律换成系统配置名（显示名），不再保留 Motor.ini 的旧段名
        profile.FarAxisName = far.DisplayName;
        if (!string.IsNullOrWhiteSpace(profile.ChannelAxisName))
            profile.ChannelAxisName = AxisDisplay(profile.ChannelAxisName);

        return changes.Count == 0 ? "" : string.Join("；", changes);
    }
    /// <summary>把轴名（段名或显示名）换成给人看的显示名，日志里不再出现 Output θY 这种旧段名。</summary>
    public static string AxisDisplay(string? stored)
    {
        if (string.IsNullOrWhiteSpace(stored))
            return "?";

        var axis = BeamSpotRunner.FindAxis(stored)
                   ?? MotionHub.Axes.FirstOrDefault(a => string.Equals(a.DisplayName, stored, StringComparison.OrdinalIgnoreCase));
        return axis?.DisplayName ?? stored;
    }
    /// <summary>小角度换算：位移 / 距离（同单位）→ 度。</summary>
    public static double SmallAngleDeg(double delta, double distance)
        => Math.Abs(distance) < 1e-9 ? double.NaN : delta / distance * 180.0 / Math.PI;

    /// <summary>发散角（全角）：宽度差 / 距离 → 度。和原工程 <c>CalcDivergenceDeg</c> 等价。</summary>
    public static double DivergenceDeg(double nearWidth, double farWidth, double distance)
        => SmallAngleDeg(farWidth - nearWidth, distance);

    /// <summary>通道间角度梯度：角度差(度) / 间距(μm) → mrad/mm。</summary>
    public static double GradientMradPerMm(double deltaAngleDeg, double spacingMicrons)
        => spacingMicrons <= 1e-9
            ? double.NaN
            : deltaAngleDeg * Math.PI / 180.0 * 1000.0 / (spacingMicrons / 1000.0);

    /// <summary>一次光斑采样（质心 + 宽度，μm）。</summary>
    public readonly record struct SpotReading(double CentroidX, double CentroidY, double WidthX, double WidthY)
    {
        /// 是否有效。
        public bool IsValid => double.IsFinite(CentroidX) && double.IsFinite(CentroidY)
                               && double.IsFinite(WidthX) && double.IsFinite(WidthY);
    }

    /// <summary>把一个点采 N 次，算中值与跳动（标准差）。</summary>
    public static SpotSampleStats Aggregate(IReadOnlyList<SpotReading> samples, int attempts)
    {
        if (samples.Count == 0)
            return new SpotSampleStats(double.NaN, double.NaN, double.NaN, double.NaN,
                double.NaN, double.NaN, double.NaN, double.NaN, 0, attempts);

        var cx = samples.Select(s => s.CentroidX).ToList();
        var cy = samples.Select(s => s.CentroidY).ToList();
        var wx = samples.Select(s => s.WidthX).ToList();
        var wy = samples.Select(s => s.WidthY).ToList();

        return new SpotSampleStats(Median(cx), Median(cy), Median(wx), Median(wy),
            StdDev(cx), StdDev(cy), StdDev(wx), StdDev(wy), samples.Count, attempts);
    }

    /// <summary>
    /// 采一个点：采 <c>Samples</c> 次，跳动超标就重试，最多 <c>JitterRetries</c> 次。
    /// </summary>
    public static async Task<SpotSampleStats> SampleAsync(
        OpticalAngleProfile profile,
        Func<CancellationToken, Task<SpotReading?>> read,
        CancellationToken ct)
    {
        var count = Math.Clamp(profile.Samples, 1, 20);
        var interval = Math.Clamp(profile.SampleIntervalMs, 0, 5000);
        var retries = Math.Clamp(profile.JitterRetries, 0, 5);
        var maxC = profile.MaxCentroidJitterUm;
        var maxW = profile.MaxWidthJitterUm;

        SpotSampleStats? last = null;

        for (var attempt = 1; attempt <= retries + 1; attempt++)
        {
            var samples = new List<SpotReading>(count);
            for (var i = 0; i < count; i++)
            {
                ct.ThrowIfCancellationRequested();
                if (i > 0 && interval > 0)
                    await Task.Delay(interval, ct).ConfigureAwait(false);

                var spot = await read(ct).ConfigureAwait(false);
                if (spot is not null && spot.Value.IsValid)
                    samples.Add(spot.Value);
            }

            if (samples.Count == 0)
            {
                last = new SpotSampleStats(double.NaN, double.NaN, double.NaN, double.NaN,
                    double.NaN, double.NaN, double.NaN, double.NaN, 0, attempt);
                continue;
            }

            var stats = Aggregate(samples, attempt);
            last = stats;

            var jitterBad = (maxC > 0 && stats.MaxCentroidJitter > maxC)
                            || (maxW > 0 && stats.MaxWidthJitter > maxW);

            if (!jitterBad)
                return stats;

            OpticalAngleLog.Write($"   采样跳动超标（第 {attempt} 次）：{stats.JitterText}，" +
                                  $"上限 质心 {maxC:0.###}/宽度 {maxW:0.###}μm" +
                                  (attempt <= retries ? "，重试" : ""));
        }

        return last ?? new SpotSampleStats(double.NaN, double.NaN, double.NaN, double.NaN,
            double.NaN, double.NaN, double.NaN, double.NaN, 0, retries + 1);
    }

    /// <summary>
    /// 把光斑挪到分析仪中心。
    /// <para>
    /// 先用**探测法标定两根轴的方向**：各挪一小步，看光斑往哪个方向走（解 2×2 雅可比），
    /// 再按雅可比反算需要走多少 —— 这样「轴方向反了」「两根轴交叉了（挪Y 光斑却往上下跑）」
    /// 都能自动处理，不用手工勾反向。现场日志里 84→119 越挪越偏就是这个原因。
    /// </para>
    /// </summary>
    public static async Task<bool> CenterBeamAsync(
        OpticalAngleProfile profile,
        IOpticalAngleIo io,
        IProgress<string>? progress,
        CancellationToken ct,
        bool force = false)
    {
        if (!force && !profile.CenterBeforeMeasure)
            return true;

        var maxIterations = Math.Clamp(profile.CenterMaxIterations, 1, 30);
        var tolerance = Math.Max(1, profile.CenterToleranceUm);
        var maxStep = Math.Max(20, profile.CenterMaxStepUm);
        var probeStep = Math.Clamp(profile.CenterProbeStepUm, 20, 2000);

        var axis1 = profile.AnalyzerXAxis;
        var axis2 = profile.AnalyzerYAxis;

        // 先查两根居中轴在不在软限位内：撞限位时挪不动，后面的标定会直接失败
        foreach (var axisName in new[] { profile.AnalyzerXAxis, profile.AnalyzerYAxis })
        {
            var axis = BeamSpotRunner.FindAxis(axisName);
            if (axis is null || !axis.Limit.Enabled)
                continue;

            var (okPos, pos) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
            if (!okPos)
                continue;

            var lo = Math.Min(axis.Limit.Min, axis.Limit.Max);
            var hi = Math.Max(axis.Limit.Min, axis.Limit.Max);
            if (pos < lo || pos > hi)
            {
                OpticalAngleLog.Write($"   !!! 居中轴「{axis.DisplayName}」当前 {pos:0.###} 在软限位 [{lo:0.###}, {hi:0.###}] 之外，" +
                                      "挪不动：先把它移回行程内，或点页面上的「套用现场推荐轴」换成 输出y / 输出Z");
                return false;
            }
        }

        async Task<SpotReading?> ReadAsync(CancellationToken c) => await io.ReadSpotAsync(c).ConfigureAwait(false);

        // ---- 1) 探测：标定两根轴对光斑位置的影响（μm/μm）----
        var p0 = await ReadAsync(ct).ConfigureAwait(false);
        if (p0 is null || !p0.Value.IsValid)
            return false;

        await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);

        var j11 = 0.0; var j21 = 0.0; var j12 = 0.0; var j22 = 0.0;
        var haveJ = false;

        try
        {
            await io.MoveAxisAsync(axis1, probeStep, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);
            var p1 = await ReadAsync(ct).ConfigureAwait(false);
            await io.MoveAxisAsync(axis1, -probeStep, ct).ConfigureAwait(false);

            await io.MoveAxisAsync(axis2, probeStep, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);
            var p2 = await ReadAsync(ct).ConfigureAwait(false);
            await io.MoveAxisAsync(axis2, -probeStep, ct).ConfigureAwait(false);

            if (p1 is { IsValid: true } && p2 is { IsValid: true })
            {
                j11 = (p1.Value.CentroidX - p0.Value.CentroidX) / probeStep;
                j21 = (p1.Value.CentroidY - p0.Value.CentroidY) / probeStep;
                j12 = (p2.Value.CentroidX - p0.Value.CentroidX) / probeStep;
                j22 = (p2.Value.CentroidY - p0.Value.CentroidY) / probeStep;
                haveJ = Math.Abs(j11 * j22 - j12 * j21) > 1e-6;

                OpticalAngleLog.Write($"   居中标定（各挪 {probeStep:0.#}μm）：{AxisDisplay(axis1)} → 光斑 Δ({j11 * probeStep:+0.#;-0.#}, {j21 * probeStep:+0.#;-0.#})μm；" +
                                      $"{AxisDisplay(axis2)} → 光斑 Δ({j12 * probeStep:+0.#;-0.#}, {j22 * probeStep:+0.#;-0.#})μm");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            OpticalAngleLog.Write($"   居中标定失败（{ex.Message}），退回逐轴试步");
            haveJ = false;
        }

        // ---- 2) 迭代：用雅可比反算每一步该走多少 ----
        var sign1 = 1.0;
        var sign2 = 1.0;
        var lastAbsX = double.MaxValue;
        var lastAbsY = double.MaxValue;

        for (var iter = 1; iter <= maxIterations; iter++)
        {
            ct.ThrowIfCancellationRequested();

            var spot = await ReadAsync(ct).ConfigureAwait(false);
            if (spot is null || !spot.Value.IsValid)
                return false;

            var dx = profile.CenterTargetX - spot.Value.CentroidX;
            var dy = profile.CenterTargetY - spot.Value.CentroidY;

            if (iter <= 2)
                OpticalAngleLog.Write($"   居中第 {iter} 次：位置 ({spot.Value.CentroidX:0.###}, {spot.Value.CentroidY:0.###})，" +
                                      $"偏差 ({dx:0.###}, {dy:0.###})μm");

            // 方向自纠正（雅可比标定失败时的兜底）
            if (!haveJ && iter > 1)
            {
                if (Math.Abs(dx) > lastAbsX + 2) sign1 = -sign1;
                if (Math.Abs(dy) > lastAbsY + 2) sign2 = -sign2;
            }

            lastAbsX = Math.Abs(dx);
            lastAbsY = Math.Abs(dy);

            if (Math.Abs(dx) <= tolerance && Math.Abs(dy) <= tolerance)
            {
                OpticalAngleLog.Write($"   居中完成（第 {iter} 次）：位置 ({spot.Value.CentroidX:0.###}, " +
                                      $"{spot.Value.CentroidY:0.###})，偏差 ({dx:0.###}, {dy:0.###})μm ≤ 公差 {tolerance:0.###}");
                progress?.Report("光斑已居中");
                return true;
            }

            double step1;
            double step2;
            if (haveJ)
            {
                var det = j11 * j22 - j12 * j21;
                step1 = (dx * j22 - dy * j12) / det;
                step2 = (dy * j11 - dx * j21) / det;
                // 第一轮不限幅：刚切完通道，偏差可能有几千 μm（通道轴一挪光斑就跟着挪），
                // 300μm 一步步挪 8 次也回不来；雅可比是实测的，第一轮可以放心走到底
                var limit = iter == 1 ? double.MaxValue : maxStep;
                step1 = Math.Clamp(step1, -limit, limit);
                step2 = Math.Clamp(step2, -limit, limit);
            }
            else
            {
                step1 = Math.Clamp(dx * sign1, -maxStep, maxStep);
                step2 = Math.Clamp(dy * sign2, -maxStep, maxStep);
            }

            progress?.Report($"居中：{AxisDisplay(axis1)} {step1:0.#}μm，{AxisDisplay(axis2)} {step2:0.#}μm（第 {iter} 次）");

            if (Math.Abs(step1) > 0.5 && !string.IsNullOrWhiteSpace(axis1))
            {
                try
                {
                    await io.MoveAxisAsync(axis1, step1, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    OpticalAngleLog.Write($"   居中：挪「{AxisDisplay(axis1)}」失败：{ex.Message}");
                    return false;
                }
            }

            if (Math.Abs(step2) > 0.5 && !string.IsNullOrWhiteSpace(axis2))
            {
                try
                {
                    await io.MoveAxisAsync(axis2, step2, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    OpticalAngleLog.Write($"   居中：挪「{AxisDisplay(axis2)}」失败：{ex.Message}");
                    return false;
                }
            }

            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);
        }

        OpticalAngleLog.Write($"   居中没收敛（{maxIterations} 次仍在公差外）：检查「{AxisDisplay(axis1)}」「{AxisDisplay(axis2)}」是不是配错、" +
                              "或者行程不够/光斑跑出量程");
        return false;
    }

    private static void LightLog(int iter, SpotReading spot, double dx, double dy)
    {
        // 每轮都写日志会太吵，只在第 1 轮和最后一轮附近写
        if (iter <= 2)
            OpticalAngleLog.Write($"   居中第 {iter} 次：质心 ({spot.CentroidX:0.###}, {spot.CentroidY:0.###})，" +
                                  $"偏差 ({dx:0.###}, {dy:0.###})μm");
    }

    /// <summary>
    /// 执行一次计算。<paramref name="io"/> 为 null 时走真实硬件（测试可注入假的）。
    /// </summary>
    public static async Task<OpticalAngleResult> RunAsync(
        OpticalAngleProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        IOpticalAngleIo? io = null,
        IReadOnlyList<int>? channelOverride = null)
    {
        var watch = Stopwatch.StartNew();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "（未命名）" : profile.Name;
        var spacing = profile.EffectiveSpacingMicrons;

        OpticalAngleResult Fail(string message)
        {
            OpticalAngleLog.Write($"!!! {message}");
            return new OpticalAngleResult(false, message, Array.Empty<ChannelAngleResult>(), 0, spacing);
        }

        if (!MachineOperationCoordinator.TryAcquire("光角度计算", MachineOperationKind.Automation,
                out var operation, out var busyReason))
            return Fail(busyReason);
        using var operationScope = operation!;
        var usingHardware = io is null;

        if (!profile.Enabled)
            return Fail($"方案「{name}」已停用");
        if (profile.FarDistanceMm <= 0)
            return Fail($"方案「{name}」的「远近场距离」必须大于 0（原工程填在 参数信息/远近场距离）");

        var distanceMicrons = profile.FarDistanceMm * 1000.0;
        var settle = Math.Clamp(profile.SettleMs, 0, 5000);
        var offline = io is not null;

        if (!offline)
        {
            if (profile.CenterBeforeMeasure)
            {
                if (BeamSpotRunner.FindAxis(profile.AnalyzerXAxis) is null)
                    return Fail($"方案「{name}」的分析仪 X 轴「{profile.AnalyzerXAxis}」不在 Motor.ini 中");
                if (BeamSpotRunner.FindAxis(profile.AnalyzerYAxis) is null)
                    return Fail($"方案「{name}」的分析仪 Y 轴「{profile.AnalyzerYAxis}」不在 Motor.ini 中");
            }

            if (!BeamProfilerHub.Service.IsConnected)
                return Fail("光斑仪没连上：先在「光束分析」页连接 BP209");

            if (profile.UseOpticalSwitch && !AwgWpf.OpticalSwitch.OpticalSwitchHub.Service.IsConnected)
                return Fail("光开关没连上：要么先连光开关，要么把「用光开关切换首尾通道」取消勾选");
        }

        io ??= new HardwareOpticalAngleIo(profile);

        var channels = new List<int>();
        if (channelOverride is { Count: > 0 })
        {
            // 单独测某几个通道（页面上的「测首通道 / 测尾通道」按钮）
            channels.AddRange(channelOverride.Where(c => c is >= 1 and <= 4).Distinct());
            if (channels.Count == 0)
                return Fail("指定的通道号不合法（1~4）");
        }
        else if (profile.UseOpticalSwitch || profile.MoveChannelAxis)
        {
            var first = Math.Clamp(profile.FirstChannel, 1, 4);
            var last = Math.Clamp(profile.LastChannel, 1, 4);
            var from = Math.Min(first, last);
            var to = Math.Max(first, last);
            for (var c = from; c <= to; c++)
                channels.Add(c);   // 首尾之间的一起测（方便看趋势）
        }
        else
        {
            channels.Add(0);   // 既不用光开关也不平移：只测当前通道
        }

        // 兜底：方案里如果还是「居中轴=远场轴」的旧映射，直接改掉（否则居中会把远场轴带跑/撞限位）
        var axisFix = FixAxes(profile);
        if (axisFix.Length > 0)
            OpticalAngleLog.Write($"   已自动修正轴映射：{axisFix}");

        OpticalAngleLog.Write($"=== 光角度计算「{name}」开始：{profile.ChannelText}，远近场距离 {profile.FarDistanceMm:0.###}mm，" +
                              $"首尾间距 {profile.SpacingText}，判据 {BeamSpotMetrics.ToText(profile.Metric)}，" +
                              $"{profile.JitterText}，抓数据前居中到 ({profile.CenterTargetX:0.#}, {profile.CenterTargetY:0.#}) ±{profile.CenterToleranceUm:0.#}μm" +
                              $"（光斑X方向={AxisDisplay(profile.AnalyzerXAxis)}，光斑Y方向={AxisDisplay(profile.AnalyzerYAxis)}，远场={AxisDisplay(profile.FarAxisName)}） ===");

        var results = new List<ChannelAngleResult>();

        // 通道平移是相对的：一开始假设就停在「参考通道」上，之后按 (目标−当前)×间距 平移
        var currentChannel = Math.Clamp(profile.ReferenceChannel, 1, 4);

        // 远场单趟位移（带方向），循环里外都用它
        var farDelta = distanceMicrons * (profile.FarDirection >= 0 ? 1.0 : -1.0);

        // 远场用哪根轴
        var farAxisKey = profile.UseAnalyzerZForFarField && !string.IsNullOrWhiteSpace(profile.AnalyzerZAxis)
            ? profile.AnalyzerZAxis
            : profile.FarAxisName;

        if (profile.MoveFarAxis && !offline)
        {
            var axis = BeamSpotRunner.FindAxis(farAxisKey);
            if (axis is null)
                return Fail($"方案「{name}」的远场轴「{farAxisKey}」不在 Motor.ini 中");

            // 软限位预检：现在就在限位上 / 这一趟会顶到限位，提前说清楚往哪个方向
            var (okPos, pos) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
            var delta = distanceMicrons * (profile.FarDirection >= 0 ? 1.0 : -1.0);
            if (okPos && axis.Limit.Enabled)
            {
                var target = pos + delta;
                var lo = Math.Min(axis.Limit.Min, axis.Limit.Max);
                var hi = Math.Max(axis.Limit.Min, axis.Limit.Max);
                if (target > hi || target < lo)
                {
                    var room = delta > 0 ? hi - pos : pos - lo;
                    return Fail($"远场轴「{axis.DisplayName}」这一趟（{(delta > 0 ? "+" : "")}{delta / 1000.0:0.###}mm）会超出软限位 " +
                                $"[{lo:0.###}, {hi:0.###}]（当前 {pos:0.###}，只剩 {room:0.###}{axis.UnitText}）。" +
                                $"把「远场方向」改成 {(delta > 0 ? "负" : "正")}方向，或减小「远近场距离」");
                }
            }
        }

        try
        {
            foreach (var channel in channels)
            {
                ct.ThrowIfCancellationRequested();

                var label = channel == 0 ? "当前通道" : $"CH{channel}";
                progress?.Report($"光角度：切到 {label}");

                // ---- 切通道（现场要求的固定顺序）----
                // ① 切光开关 → ② 回到「光斑分析仪耦合位置」 → ③ 按通道间距平移分析仪轴 → ④ 居中 → ⑤ 采数据
                if (channel > 0)
                {
                    if (profile.UseOpticalSwitch)
                    {
                        try
                        {
                            await io.SwitchChannelAsync(channel, ct).ConfigureAwait(false);
                            OpticalAngleLog.Write($"   ① 已切到光开关 CH{channel}");
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            return Fail($"切到光开关 CH{channel} 失败：{ex.Message}");
                        }

                        if (profile.SwitchSettleMs > 0 && !offline)
                            await Task.Delay(profile.SwitchSettleMs, ct).ConfigureAwait(false);
                    }

                    // ② 每次都先回到耦合位置：起点固定，不会因为上一次测量把轴挪偏而漂移
                    if (profile.UseCouplingPosition)
                    {
                        progress?.Report($"光角度：{label} 回到耦合位置「{profile.CouplingPositionName}」");
                        bool arrived;
                        try
                        {
                            arrived = await io.MoveToCouplingPositionAsync(profile.CouplingPositionName, ct).ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            OpticalAngleLog.Write($"   !!! 回到耦合位置失败：{ex.Message}");
                            arrived = false;
                        }

                        if (!arrived)
                            return Fail($"回不到耦合位置「{profile.CouplingPositionName}」：" +
                                        "检查 CouplingPositions.ini 里有没有这个位置、轴配置对不对");

                        OpticalAngleLog.Write($"   ② 已回到耦合位置「{profile.CouplingPositionName}」");

                        // 耦合位置 = 参考通道的姿态，所以当前通道重置为参考通道
                        currentChannel = Math.Clamp(profile.ReferenceChannel, 1, 4);
                    }

                    // ③ 从耦合位置按通道间距平移到目标通道
                    if (profile.MoveChannelAxis)
                    {
                        var delta = (channel - currentChannel) * profile.ChannelStepMicrons;
                        if (Math.Abs(delta) > 0.5)
                        {
                            progress?.Report($"光角度：{label} 平移通道轴 {delta:0.#}μm");
                            try
                            {
                                await io.MoveAxisAsync(profile.ChannelAxisName, delta, ct).ConfigureAwait(false);
                                OpticalAngleLog.Write($"   ③「{AxisDisplay(profile.ChannelAxisName)}」平移 {delta:+0.###;-0.###}μm → CH{channel}");
                            }
                            catch (OperationCanceledException)
                            {
                                throw;
                            }
                            catch (Exception ex)
                            {
                                return Fail($"切到 CH{channel} 时平移「{profile.ChannelAxisName}」{delta:0.###}μm 失败：{ex.Message}");
                            }
                        }
                    }

                    currentChannel = channel;
                }

                // ---- ① 抓数据前先居中 ----
                var centered = false;
                if (profile.CenterBeforeMeasure)
                {
                    progress?.Report($"光角度：{label} 先把光斑移到分析仪中间");
                    centered = await CenterBeamAsync(profile, io, progress, ct).ConfigureAwait(false);
                    if (!centered)
                    {
                        OpticalAngleLog.Write($"   注意：{label} 没居中到位，按当前位置继续测（角度/发散角不受影响，" +
                                              "但光斑偏到边缘时质心会被裁）");
                    }
                }

                // ---- 参考通道居中后，把「最优位置」保存回耦合位置 ----
                if (centered && channel == profile.ReferenceChannel && profile.SaveCouplingPosition && profile.UseCouplingPosition)
                {
                    var keys = new[] { profile.AnalyzerXAxis, profile.AnalyzerYAxis, profile.FarAxisName };
                    try
                    {
                        var saved = await io.SaveCouplingPositionAsync(profile.CouplingPositionName, keys, ct).ConfigureAwait(false);
                        if (saved)
                            OpticalAngleLog.Write($"   已把 CH{channel} 居中后的最优位置保存到耦合位置「{profile.CouplingPositionName}」");
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        OpticalAngleLog.Write($"   注意：保存耦合位置失败：{ex.Message}");
                    }
                }

                // ---- ② 近场 / ③ 远场 / ④ 往返多趟取平均（重复性关键）----
                progress?.Report($"光角度：{label} 采远近场（{Math.Max(1, Math.Clamp(profile.FarPairs, 1, 5))} 趟）");

                SpotSampleStats near;
                SpotSampleStats far;
                string repeatText;
                try
                {
                    var pairs = await MeasurePairsAsync(profile, io, farAxisKey, settle, label, progress, ct)
                        .ConfigureAwait(false);

                    near = pairs.Near;
                    far = pairs.Far;
                    repeatText = pairs.Describe;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    return Fail($"{label} 采远近场失败：{ex.Message}");
                }

                if (!near.IsValid)
                    return Fail($"{label} 近场读不到光斑：检查光是否够强/光斑仪是否在量程内");
                if (!far.IsValid)
                    return Fail($"{label} 远场读不到光斑：检查是否被挡、光斑是否跑出量程");

                if ((JitterTooBig(profile, near) || JitterTooBig(profile, far)) && profile.FailOnJitter)
                    return Fail($"{label} 光斑跳动太大（{near.JitterText} / {far.JitterText}）：加大采样次数/等稳定，或先查光源稳定度");

                OpticalAngleLog.Write($"   {label} 近场(平均)：质心 ({near.CentroidX:0.###}, {near.CentroidY:0.###})，" +
                                      $"宽度 ({near.WidthX:0.###}, {near.WidthY:0.###})μm，{near.JitterText}");
                OpticalAngleLog.Write($"   {label} 远场(平均)：质心 ({far.CentroidX:0.###}, {far.CentroidY:0.###})，" +
                                      $"宽度 ({far.WidthX:0.###}, {far.WidthY:0.###})μm，{far.JitterText}");
                OpticalAngleLog.Write($"   {label} 重复性：{repeatText}");

                // ---- ⑤ 算 ----
                var angleX = SmallAngleDeg(far.CentroidX - near.CentroidX, distanceMicrons) + profile.AngleOffsetX;
                var angleY = SmallAngleDeg(far.CentroidY - near.CentroidY, distanceMicrons) + profile.AngleOffsetY;
                var divX = DivergenceDeg(near.WidthX, far.WidthX, distanceMicrons);
                var divY = DivergenceDeg(near.WidthY, far.WidthY, distanceMicrons);

                var result = new ChannelAngleResult(channel, near.CentroidX, near.CentroidY,
                    near.WidthX, near.WidthY, far.CentroidX, far.CentroidY,
                    far.WidthX, far.WidthY, angleX, angleY, divX, divY, distanceMicrons,
                    $"{near.JitterText} / 远 {far.JitterText}；{repeatText}", centered);

                results.Add(result);
                OpticalAngleLog.Write($"   {label} 结果：{result.Summary}（{result.CenteredText}）");

            }

            // 测完让分析仪回到耦合位置（最稳妥的收尾），不行再按名义间距退回
            if (profile.UseCouplingPosition)
            {
                try
                {
                    var backPos = await io.MoveToCouplingPositionAsync(profile.CouplingPositionName, ct).ConfigureAwait(false);
                    if (backPos)
                    {
                        OpticalAngleLog.Write($"   已回到耦合位置「{profile.CouplingPositionName}」收尾");
                        currentChannel = Math.Clamp(profile.ReferenceChannel, 1, 4);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    OpticalAngleLog.Write($"   注意：收尾回耦合位置失败：{ex.Message}");
                }
            }

            // 测完把通道轴退回参考通道，别把分析仪留在最后一个通道上
            if (currentChannel != profile.ReferenceChannel)
            {
                if (profile.UseOpticalSwitch)
                {
                    try
                    {
                        await io.SwitchChannelAsync(profile.ReferenceChannel, ct).ConfigureAwait(false);
                        OpticalAngleLog.Write($"   光开关切回参考通道 CH{profile.ReferenceChannel}");
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        OpticalAngleLog.Write($"   注意：光开关没切回参考通道：{ex.Message}");
                    }
                }

                var back = (profile.ReferenceChannel - currentChannel) * profile.ChannelStepMicrons;
                // 通道轴如果同时是居中的一根轴，就不能再按名义间距“退回”：
                // 居中时已经把这根轴挪回来了，再退一次就是双倍（轴会越跑越远）。
                var sharedWithCenter =
                    string.Equals(profile.ChannelAxisName, profile.AnalyzerXAxis, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(profile.ChannelAxisName, profile.AnalyzerYAxis, StringComparison.OrdinalIgnoreCase);

                if (sharedWithCenter)
                    OpticalAngleLog.Write($"   注意：「{AxisDisplay(profile.ChannelAxisName)}」同时用于居中，跳过退回参考通道" +
                                          "（下次开始前会先居中，位置自然对回去）");

                if (!sharedWithCenter && Math.Abs(back) > 0.5)
                {
                    try
                    {
                        await io.MoveAxisAsync(profile.ChannelAxisName, back, ct).ConfigureAwait(false);
                        OpticalAngleLog.Write($"   「{AxisDisplay(profile.ChannelAxisName)}」退回参考通道 CH{profile.ReferenceChannel}（{back:+0.###;-0.###}μm）");
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        OpticalAngleLog.Write($"   注意：通道轴没退回参考通道：{ex.Message}");
                    }
                }
            }

            var final = new OpticalAngleResult(true,
                $"光角度计算完成：{results.Count} 个通道，用时 {watch.ElapsedMilliseconds} ms",
                results, distanceMicrons, spacing);

            OpticalAngleLog.Write($"=== {final.Summary} ===");
            if (results.Count >= 2)
            {
                OpticalAngleLog.Write($"   首尾角度差：X {final.DeltaAngleX:+0.####;-0.####}° / Y {final.DeltaAngleY:+0.####;-0.####}°" +
                                      $"（允许 {profile.AngleToleranceDeg:0.####}°）");
                if (spacing > 0)
                    OpticalAngleLog.Write($"   通道间角度梯度：X {final.GradientXmradPerMm:+0.###;-0.###} mrad/mm / " +
                                          $"Y {final.GradientYmradPerMm:+0.###;-0.###} mrad/mm（首尾间距 {spacing:0.###}μm）");
            }

            return final;
        }
        catch (OperationCanceledException)
        {
            OpticalAngleLog.Write($"=== 光角度计算已取消（{watch.ElapsedMilliseconds} ms） ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(false);
            return new OpticalAngleResult(false, "已取消", results, distanceMicrons, spacing);
        }
        catch (Exception ex)
        {
            OpticalAngleLog.Write($"=== 光角度计算异常：{ex.GetType().Name} - {ex.Message} ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(false);
            return new OpticalAngleResult(false, $"异常：{ex.GetType().Name} - {ex.Message}", results,
                distanceMicrons, spacing);
        }
    }


    /// <summary>多趟往返的测量结果（近/远场取各趟平均 + 重复性描述）。</summary>
    /// <summary>
    /// 多趟往返的测量结果（近/远场取各趟平均 + 重复性描述）。
    /// <para>
    /// NearStageX/FarStageX 是「采近场/远场时，光斑仪居中轴（输出y/输出Z）的位置」：
    /// 远场把光斑挪到中间后，质心读数会被舞台移动抵消，
    /// 真正光束位移 = 质心差 + 舞台差（见 SpotPairAngles）。
    /// </para>
    /// </summary>
    public sealed record PairMeasureResult(SpotSampleStats Near, SpotSampleStats Far, string Describe)
    {
        /// 近端平台 X 位置（μm）。
        public double NearStageX { get; init; }
        /// 近端平台 Y 位置（μm）。
        public double NearStageY { get; init; }
        /// 远端平台 X 位置（μm）。
        public double FarStageX { get; init; }
        /// 远端平台 Y 位置（μm）。
        public double FarStageY { get; init; }
    }

    /// <summary>
    /// 近场/远场多趟往返测量（重复性的关键）：
    /// <list type="number">
    /// <item>先等光斑稳定，采近场；</item>
    /// <item>远场轴走到 近场+距离（默认**绝对定位**，不累积回差），等稳定，采远场；</item>
    /// <item>绝对走回近场位置；重复 N 趟（<c>FarPairs</c>）；</item>
    /// <item>各趟取中值再平均，并给出趟间极差（重复性）描述。</item>
    /// </list>
    /// 结束时轴停在近场位置。
    /// </summary>
    public static async Task<PairMeasureResult> MeasurePairsAsync(
        OpticalAngleProfile profile,
        IOpticalAngleIo io,
        string farAxisKey,
        int settleMs,
        string label,
        IProgress<string>? progress,
        CancellationToken ct,
        bool centerAtEachField = false)
    {
        var pairs = Math.Max(1, Math.Clamp(profile.FarPairs, 1, 5));
        var delta = profile.FarDistanceMm * 1000.0 * (profile.FarDirection >= 0 ? 1.0 : -1.0);
        var nearList = new List<SpotSampleStats>();
        var farList = new List<SpotSampleStats>();
        var nearStageList = new List<(double X, double Y)>();
        var farStageList = new List<(double X, double Y)>();

        // 远场轴近场绝对位置（绝对定位用）
        double? nearAbs = null;
        if (profile.MoveFarAxis && profile.UseAbsoluteFarMove)
        {
            var pos = await io.ReadAxisPositionAsync(farAxisKey, ct).ConfigureAwait(false);
            if (pos is not null)
            {
                nearAbs = pos.Value;
                OpticalAngleLog.Write($"   近场位置（绝对）：{pos.Value:0.###}（{AxisDisplay(farAxisKey)}）");
            }
            else
            {
                OpticalAngleLog.Write("   读不到远场轴当前位置，改用相对移动");
            }
        }

        // 光斑仪居中轴（输出y/输出Z）当前位置：远场居中后要把舞台移动量加回去，否则角度会算成 0
        async Task<(double X, double Y)> ReadStageAsync()
        {
            var x = await io.ReadAxisPositionAsync(profile.AnalyzerXAxis, ct).ConfigureAwait(false) ?? 0;
            var y = await io.ReadAxisPositionAsync(profile.AnalyzerYAxis, ct).ConfigureAwait(false) ?? 0;
            return (x, y);
        }

        async Task CenterAtThisFieldAsync(string where)
        {
            if (!centerAtEachField)
                return;

            progress?.Report($"光角度：{label} {where}居中");
            var ok = await CenterBeamAsync(profile, io, progress, ct, force: true).ConfigureAwait(false);
            if (!ok)
                OpticalAngleLog.Write($"   注意：{label} {where}居中没成功，继续测（光斑可能偏边）");
        }

        var farMoved = false;

        for (var i = 0; i < pairs; i++)
        {
            ct.ThrowIfCancellationRequested();

            progress?.Report($"光角度：{label} 第 {i + 1}/{pairs} 趟 采近场");
            await WaitStableAsync(profile, io, ct).ConfigureAwait(false);
            await CenterAtThisFieldAsync("近场").ConfigureAwait(false);
            nearStageList.Add(await ReadStageAsync().ConfigureAwait(false));
            nearList.Add(await SampleAsync(profile, c => io.ReadSpotAsync(c), ct).ConfigureAwait(false));

            if (!profile.MoveFarAxis)
                continue;

            progress?.Report($"光角度：{label} 第 {i + 1}/{pairs} 趟 到远场");
            await MoveFarAsync(profile, io, farAxisKey, delta, nearAbs, ct).ConfigureAwait(false);
            farMoved = true;

            if (settleMs > 0)
                await Task.Delay(settleMs, ct).ConfigureAwait(false);

            await WaitStableAsync(profile, io, ct).ConfigureAwait(false);
            await CenterAtThisFieldAsync("远场").ConfigureAwait(false);
            farStageList.Add(await ReadStageAsync().ConfigureAwait(false));
            farList.Add(await SampleAsync(profile, c => io.ReadSpotAsync(c), ct).ConfigureAwait(false));

            // 回到近场：绝对定位直接回近场原位置（不会累积回差）
            if (nearAbs is not null)
                await MoveFarAbsoluteAsync(profile, io, farAxisKey, nearAbs.Value, ct).ConfigureAwait(false);
            else
                await io.MoveAxisAsync(farAxisKey, -delta, ct).ConfigureAwait(false);
            if (settleMs > 0)
                await Task.Delay(settleMs, ct).ConfigureAwait(false);
        }

        // 最后停在近场
        if (farMoved && nearAbs is not null)
            await MoveFarAbsoluteAsync(profile, io, farAxisKey, nearAbs.Value, ct).ConfigureAwait(false);

        var nearAvg = Average(nearList);
        var farAvg = farList.Count > 0 ? Average(farList) : new SpotSampleStats(
            double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, 0, 0);

        var nearStage = nearStageList.Count > 0
            ? (X: nearStageList.Average(s => s.X), Y: nearStageList.Average(s => s.Y))
            : (X: 0.0, Y: 0.0);
        var farStage = farStageList.Count > 0
            ? (X: farStageList.Average(s => s.X), Y: farStageList.Average(s => s.Y))
            : nearStage;

        var describe = DescribeRepeatability(profile, nearList, farList, delta);
        return new PairMeasureResult(nearAvg, farAvg, describe)
        {
            NearStageX = nearStage.X,
            NearStageY = nearStage.Y,
            FarStageX = farStage.X,
            FarStageY = farStage.Y
        };
    }

    /// <summary>
    /// 由远近场一对测量算光角度（度）：真位移 = 质心差 + 光斑仪舞台差（远场居中会把质心抵消掉）。
    /// </summary>
    public static (double AngleX, double AngleY) SpotPairAngles(PairMeasureResult pair, double distanceMicrons)
    {
        var dx = (pair.Far.CentroidX + pair.FarStageX) - (pair.Near.CentroidX + pair.NearStageX);
        var dy = (pair.Far.CentroidY + pair.FarStageY) - (pair.Near.CentroidY + pair.NearStageY);
        return (SmallAngleDeg(dx, distanceMicrons), SmallAngleDeg(dy, distanceMicrons));
    }

    /// <summary>
    /// 首尾差（控制用）：按 AngleDiffDirection 选 X 方向差、Y 方向差，或自动取差得大的那个。
    /// 标定和闭环必须用同一个方向，否则 θZ 灵敏度会算到另一个方向上，来回摆。
    /// </summary>
    private static double ControlDiff(
        OpticalAngleProfile profile,
        ChannelAngles first,
        ChannelAngles last,
        int? directionOverride = null)
    {
        var dx = last.AngleXDeg - first.AngleXDeg;
        var dy = last.AngleYDeg - first.AngleYDeg;
        return (directionOverride ?? profile.AngleDiffDirection) switch
        {
            1 => dx,
            2 => dy,
            _ => Math.Abs(dx) >= Math.Abs(dy) ? dx : dy
        };
    }

    private static async Task MoveFarAsync(
        OpticalAngleProfile profile, IOpticalAngleIo io, string axisKey, double delta, double? nearAbs, CancellationToken ct)
    {
        if (nearAbs is not null)
        {
            var target = nearAbs.Value + delta;
            await MoveFarAbsoluteAsync(profile, io, axisKey, target, ct).ConfigureAwait(false);
            return;
        }

        await io.MoveAxisAsync(axisKey, delta, ct).ConfigureAwait(false);
    }

    private static async Task MoveFarAbsoluteAsync(
        OpticalAngleProfile profile, IOpticalAngleIo io, string axisKey, double target, CancellationToken ct)
    {
        // 速度必须 > 0：之前传 0 会报「设置速度失败 0x00000019 — 加载配置出错」
        await io.MoveAxisToAsync(axisKey, target, profile.FarSpeedPps, ct).ConfigureAwait(false);
    }

    /// <summary>等光斑稳定：连续两次读数（质心+宽度）差都在容差内。</summary>
    private static async Task WaitStableAsync(OpticalAngleProfile profile, IOpticalAngleIo io, CancellationToken ct)
    {
        var wait = Math.Clamp(profile.StableWaitMs, 0, 3000);
        var tol = Math.Max(0.1, profile.StableToleranceUm);
        var tries = Math.Clamp(profile.StableTries, 1, 20);

        if (wait <= 0 || tol <= 0)
            return;

        var previous = await io.ReadSpotAsync(ct).ConfigureAwait(false);
        for (var i = 0; i < tries; i++)
        {
            await Task.Delay(wait, ct).ConfigureAwait(false);
            var current = await io.ReadSpotAsync(ct).ConfigureAwait(false);
            if (previous is null || current is null)
            {
                previous = current;
                continue;
            }

            var dx = Math.Abs(current.Value.CentroidX - previous.Value.CentroidX);
            var dy = Math.Abs(current.Value.CentroidY - previous.Value.CentroidY);
            var dw = Math.Max(Math.Abs(current.Value.WidthX - previous.Value.WidthX),
                Math.Abs(current.Value.WidthY - previous.Value.WidthY));

            if (dx <= tol && dy <= tol && dw <= tol * 3)
                return;

            previous = current;
        }

        OpticalAngleLog.Write($"   注意：等稳定超时（{tries}×{wait}ms 内没稳定到 ±{tol:0.#}μm），继续采");
    }

    private static SpotSampleStats Average(IReadOnlyList<SpotSampleStats> list)
    {
        var valid = list.Where(s => s.IsValid).ToList();
        if (valid.Count == 0)
            return new SpotSampleStats(double.NaN, double.NaN, double.NaN, double.NaN,
                double.NaN, double.NaN, double.NaN, double.NaN, 0, 0);

        double Mean(Func<SpotSampleStats, double> f) => valid.Average(f);

        return new SpotSampleStats(
            Mean(s => s.CentroidX), Mean(s => s.CentroidY), Mean(s => s.WidthX), Mean(s => s.WidthY),
            Mean(s => s.CentroidJitterX), Mean(s => s.CentroidJitterY),
            Mean(s => s.WidthJitterX), Mean(s => s.WidthJitterY),
            valid.Sum(s => s.Count), valid.Max(s => s.Attempts));
    }

    /// <summary>趟间极差：X/Y 角度、发散角各差多少（越小重复性越好）。</summary>
    private static string DescribeRepeatability(
        OpticalAngleProfile profile,
        IReadOnlyList<SpotSampleStats> nearList,
        IReadOnlyList<SpotSampleStats> farList,
        double delta)
    {
        if (nearList.Count < 2 || farList.Count < 2 || Math.Abs(delta) < 1e-6)
            return $"{nearList.Count} 趟（单趟，无重复性评估）";

        var anglesX = new List<double>();
        var anglesY = new List<double>();
        var divsX = new List<double>();
        var divsY = new List<double>();

        for (var i = 0; i < Math.Min(nearList.Count, farList.Count); i++)
        {
            if (!nearList[i].IsValid || !farList[i].IsValid)
                continue;

            anglesX.Add(SmallAngleDeg(farList[i].CentroidX - nearList[i].CentroidX, delta));
            anglesY.Add(SmallAngleDeg(farList[i].CentroidY - nearList[i].CentroidY, delta));
            divsX.Add(DivergenceDeg(nearList[i].WidthX, farList[i].WidthX, delta));
            divsY.Add(DivergenceDeg(nearList[i].WidthY, farList[i].WidthY, delta));
        }

        if (anglesX.Count < 2)
            return $"{nearList.Count} 趟（有效趟数不足，无重复性评估）";

        static double Range(List<double> v) => v.Max() - v.Min();

        return $"{anglesX.Count} 趟极差：光角度 X {Range(anglesX):0.####}° / Y {Range(anglesY):0.####}°，" +
               $"发散角 X {Range(divsX):0.####}° / Y {Range(divsY):0.####}°";
    }
    private static bool JitterTooBig(OpticalAngleProfile p, SpotSampleStats stats)
        => (p.MaxCentroidJitterUm > 0 && stats.MaxCentroidJitter > p.MaxCentroidJitterUm)
           || (p.MaxWidthJitterUm > 0 && stats.MaxWidthJitter > p.MaxWidthJitterUm);

    private static double Median(IEnumerable<double> values) => CouplingMath.Median(values);

    // ================= 自动角度耦合（闭环） =================

    /// <summary>自动角度耦合结果。</summary>
    public sealed record AutoAngleResult(
        bool Ok,
        string Message,
        double AngleXBefore,
        double AngleYBefore,
        double DiffBefore,
        double AngleXAfter,
        double AngleYAfter,
        double DiffAfter,
        int Iterations,
        double MovedX,
        double MovedY,
        double MovedDiff)
    {
        /// 结果摘要文本。
        public string Summary => Ok
            ? $"角度耦合完成：X {AngleXBefore:0.####}→{AngleXAfter:0.####}°，Y {AngleYBefore:0.####}→{AngleYAfter:0.####}°，" +
              $"首尾差 {DiffBefore:0.####}→{DiffAfter:0.####}°（{Iterations} 次迭代）"
            : Message;
    }

    public sealed record UniformAngleResult(
        bool Ok,
        string Message,
        double MeasuredBeforeDeg,
        double TargetDifferenceDeg,
        double MeasuredAfterDeg,
        double AxisMove,
        double AppliedCorrectionDeg)
    {
        public string Summary => Message;
    }

    /// <summary>一个通道的远近场角度测量（度）。</summary>
    private sealed record ChannelAngles(int Channel, double AngleXDeg, double AngleYDeg, double NearCentroidX, double NearCentroidY);

    public static async Task<UniformAngleResult> RunUniformAngleCorrectionAsync(
        OpticalAngleProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        IOpticalAngleIo? io = null)
    {
        var watch = Stopwatch.StartNew();

        UniformAngleResult Fail(string message, double before = 0, double target = 0, double after = 0,
            double axisMove = 0, double appliedCorrection = 0)
        {
            OpticalAngleLog.Write($"!!! 均匀角度校正：{message}");
            return new UniformAngleResult(false, message, before, target, after, axisMove, appliedCorrection);
        }

        if (!double.IsFinite(profile.UniformAngleSpanMm) || profile.UniformAngleSpanMm <= 0)
            return Fail("几何跨度必须大于 0 mm");
        if (!double.IsFinite(profile.UniformAngleOutputSpacingMicrons) || profile.UniformAngleOutputSpacingMicrons <= 0)
            return Fail("输出间距必须大于 0 μm");
        if (!double.IsFinite(profile.UniformAngleCorrectionLimitDeg) || profile.UniformAngleCorrectionLimitDeg <= 0)
            return Fail("修正上限必须大于 0°");
        if (profile.UniformAngleTimeoutSeconds is < 1 or > 3600)
            return Fail("超时需在 1~3600 秒之间");
        if (profile.FirstChannel is < 1 or > 4 || profile.LastChannel is < 1 or > 4 ||
            profile.FirstChannel == profile.LastChannel)
            return Fail("首尾通道必须是 1~4 中两个不同通道");
        if (!profile.UseOpticalSwitch)
            return Fail("均匀角度校正需要启用光开关，以分别测量首尾通道");

        var axisName = profile.AngleDiffCorrectionAxis?.Trim() ?? "";
        if (axisName.Length == 0 || MotionHub.Service.FindAxis(axisName) is null)
            return Fail($"首尾差校正轴「{axisName}」不在 Motor.ini 中");
        if (profile.MoveFarAxis && string.IsNullOrWhiteSpace(profile.FarAxisName))
            return Fail("未配置远场轴");
        if (!double.IsFinite(profile.AngleCoupleToleranceDeg) || profile.AngleCoupleToleranceDeg < 0)
            return Fail("角度验证公差不能为负数");

        double targetDifference;
        try
        {
            targetDifference = UniformAngleGeometry.CalculateTargetDifferenceDeg(
                profile.UniformAngleSpanMm,
                profile.UniformAngleOutputSpacingMicrons,
                profile.FirstChannel,
                profile.LastChannel);
        }
        catch (ArgumentException ex)
        {
            return Fail(ex.Message);
        }

        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(profile.UniformAngleTimeoutSeconds));
        var operationToken = timeoutCts.Token;
        io ??= new HardwareOpticalAngleIo(profile);
        var correctionAttempted = false;
        int? controlDirection = profile.AngleDiffDirection == 0 ? null : profile.AngleDiffDirection;

        async Task<double?> ReadDifferenceAsync(string label)
        {
            progress?.Report($"均匀角度：测量{label}通道");
            var measured = await MeasureChannelsAsync(profile, io, profile.FirstChannel, profile.LastChannel,
                progress, operationToken).ConfigureAwait(false);
            if (measured is null)
                return null;

            if (controlDirection is null)
            {
                var (first, last) = measured.Value;
                controlDirection = Math.Abs(last.AngleXDeg - first.AngleXDeg) >=
                                   Math.Abs(last.AngleYDeg - first.AngleYDeg) ? 1 : 2;
            }

            return ControlDiff(profile, measured.Value.First, measured.Value.Last, controlDirection);
        }

        try
        {
            OpticalAngleLog.Write($"=== 均匀角度校正开始：跨度 {profile.UniformAngleSpanMm:0.###}mm，" +
                                  $"输出间距 {profile.UniformAngleOutputSpacingMicrons:0.###}μm，" +
                                  $"目标首尾角差 {targetDifference:+0.####;-0.####}°，轴 {axisName} ===");

            var before = await ReadDifferenceAsync("首尾").ConfigureAwait(false);
            if (before is null || !double.IsFinite(before.Value))
                return Fail("读取首尾通道角度失败", target: targetDifference);

            var remaining = targetDifference - before.Value;
            if (Math.Abs(remaining) <= Math.Max(1e-6, profile.AngleCoupleToleranceDeg))
            {
                var message = $"已在验证公差内，无需运动：首尾角差 {before.Value:0.####}°，目标 {targetDifference:0.####}°";
                OpticalAngleLog.Write(message);
                return new UniformAngleResult(true, message, before.Value, targetDifference, before.Value, 0, 0);
            }

            var correctionToApply = Math.Clamp(remaining,
                -profile.UniformAngleCorrectionLimitDeg, profile.UniformAngleCorrectionLimitDeg);
            var probe = ProbeOf(profile, axisName);
            if (!double.IsFinite(probe) || Math.Abs(probe) < 1e-6)
                return Fail("校正轴试探量无效", before.Value, targetDifference);

            var probeMoved = false;
            double probeDifference;
            try
            {
                await io.MoveAxisAsync(axisName, probe, operationToken).ConfigureAwait(false);
                probeMoved = true;
                await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), operationToken).ConfigureAwait(false);

                var afterProbe = await ReadDifferenceAsync("试探后").ConfigureAwait(false);
                if (afterProbe is null || !double.IsFinite(afterProbe.Value))
                    return Fail("校正轴试探后无法读取首尾角度", before.Value, targetDifference);

                probeDifference = afterProbe.Value;
            }
            finally
            {
                if (probeMoved)
                {
                    await io.MoveAxisAsync(axisName, -probe, CancellationToken.None).ConfigureAwait(false);
                    await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), CancellationToken.None)
                        .ConfigureAwait(false);
                }
            }

            var sensitivity = (probeDifference - before.Value) / probe;
            if (!double.IsFinite(sensitivity) || Math.Abs(sensitivity) < 1e-6)
                return Fail("校正轴试探灵敏度为零或无效，未执行修正", before.Value, targetDifference);

            var requestedAxisMove = correctionToApply / sensitivity;
            var axisMoveLimit = MaxStepOf(profile, axisName);
            var axisMove = Math.Clamp(requestedAxisMove, -axisMoveLimit, axisMoveLimit);
            if (!double.IsFinite(axisMove) || Math.Abs(axisMove) < 1e-6)
                return Fail("计算出的轴移动量为零或无效，未执行修正", before.Value, targetDifference);

            progress?.Report($"均匀角度：移动「{axisName}」{axisMove:+0.###;-0.###}{UnitOf(axisName)}");
            OpticalAngleLog.Write($"   目标差 {targetDifference:0.####}°，实测 {before.Value:0.####}°，" +
                                  $"限幅后角度修正 {correctionToApply:+0.####;-0.####}°，" +
                                  $"灵敏度 {sensitivity:0.####}°/{UnitOf(axisName)}，" +
                                  $"轴移动 {axisMove:+0.###;-0.###}{UnitOf(axisName)}");
            correctionAttempted = true;
            await MoveAxisRelativeAsync(io, axisName, axisMove, operationToken).ConfigureAwait(false);

            var after = await ReadDifferenceAsync("移动后验证").ConfigureAwait(false);
            if (after is null || !double.IsFinite(after.Value))
                return Fail("已移动，但无法读取移动后的首尾角度验证结果", before.Value, targetDifference,
                    axisMove: axisMove, appliedCorrection: correctionToApply);

            var verified = Math.Abs(after.Value - targetDifference) <= Math.Max(1e-6, profile.AngleCoupleToleranceDeg);
            var limited = Math.Abs(correctionToApply - remaining) > 1e-9 ||
                          Math.Abs(axisMove - requestedAxisMove) > 1e-9;
            var summary = verified
                ? $"均匀角度校正通过：首尾角差 {before.Value:0.####}° → {after.Value:0.####}°，目标 {targetDifference:0.####}°"
                : $"均匀角度校正未达验证公差：首尾角差 {before.Value:0.####}° → {after.Value:0.####}°，" +
                  $"目标 {targetDifference:0.####}°，公差 ±{profile.AngleCoupleToleranceDeg:0.####}°";
            if (limited)
                summary += "（已触及修正/单步上限）";
            summary += $"；轴移动 {axisMove:+0.###;-0.###}{UnitOf(axisName)}，耗时 {watch.ElapsedMilliseconds} ms";

            OpticalAngleLog.Write($"=== {summary} ===");
            return new UniformAngleResult(verified, summary, before.Value, targetDifference, after.Value,
                axisMove, correctionToApply);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            var detail = correctionAttempted ? "；修正命令已尝试下发，当前角度未能复核" : "";
            return Fail($"超过 {profile.UniformAngleTimeoutSeconds} 秒，操作超时{detail}", target: targetDifference);
        }
        catch (OperationCanceledException)
        {
            var detail = correctionAttempted ? "；修正命令已尝试下发，当前角度未能复核" : "";
            return Fail($"操作已取消{detail}", target: targetDifference);
        }
        catch (Exception ex)
        {
            var detail = correctionAttempted ? "；修正命令已尝试下发，请复核当前位置与角度" : "";
            return Fail($"异常：{ex.GetType().Name} - {ex.Message}{detail}", target: targetDifference);
        }
    }

    /// <summary>
    /// 自动角度耦合：用**远近场**测首/尾通道的出光角度，闭环调整
    /// 「校正轴X（默认 输入θY）」「校正轴Y（默认 输入θX）」「首尾差轴（默认 输入θZ）」，
    /// 让 出光角度X / 出光角度Y / 首尾角度差 都进入合格范围。
    /// <para>
    /// 算法：先测当前角度 → 各自试探一个 AngleProbeDeg 标定灵敏度（°/°）→
    /// 解 3×3 线性方程 θ = -J⁻¹·e（带阻尼、限幅）→ 调整 → 重测 → 迭代到合格。
    /// 只用 3 个试探 + 每轮 2 个通道的远近场测量，比逐轴试错快。
    /// </para>
    /// </summary>
    public static async Task<AutoAngleResult> RunAutoAngleCouplingAsync(
        OpticalAngleProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        IOpticalAngleIo? io = null)
    {
        var watch = System.Diagnostics.Stopwatch.StartNew();
        var firstChannel = Math.Clamp(profile.FirstChannel, 1, 4);
        var lastChannel = Math.Clamp(profile.LastChannel, 1, 4);
        var tolerance = Math.Max(0.0001, profile.AngleCoupleToleranceDeg);
        var damping = Math.Clamp(profile.AngleDamping, 0.2, 1.0);
        var maxIterations = Math.Max(1, Math.Clamp(profile.AngleMaxIterations, 1, 12));

        AutoAngleResult Fail(string message)
        {
            OpticalAngleLog.Write($"!!! 自动角度耦合：{message}");
            return new AutoAngleResult(false, message, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        }

        if (!profile.AutoAngleCoupling)
            return Fail("方案里没勾「自动角度耦合」");

        var axisX = profile.AngleCorrectionAxisX?.Trim() ?? "";
        var axisY = profile.AngleCorrectionAxisY?.Trim() ?? "";
        var axisDiff = profile.AngleDiffCorrectionAxis?.Trim() ?? "";
        if (axisX.Length == 0 || axisY.Length == 0 || axisDiff.Length == 0)
            return Fail("三根校正轴都要填（校正轴X / 校正轴Y / 首尾差轴）");

        // 轴可能是旋转轴（度）或线性轴（μm）：试探量/限幅按各自轴单位
        var correctionAxes = new[] { axisX, axisY, axisDiff };
        var probes = correctionAxes.Select(n => ProbeOf(profile, n)).ToArray();
        var maxSteps = correctionAxes.Select(n => MaxStepOf(profile, n)).ToArray();

        var farAxis = profile.FarAxisName?.Trim() ?? "";
        if (farAxis.Length == 0)
            return Fail("没配远场轴（远近场测角要用）");

        io ??= new HardwareOpticalAngleIo(profile);

        OpticalAngleLog.Write($"=== 自动角度耦合开始：校正 {axisX}/{axisY}/{axisDiff}，" +
                              $"目标 X={profile.TargetAngleXDeg:0.####}° Y={profile.TargetAngleYDeg:0.####}° " +
                              $"差={profile.TargetAngleDiffDeg:0.####}°，合格 ±{tolerance:0.####}° ===");

        try
        {
            var before = await MeasureChannelsAsync(profile, io, firstChannel, lastChannel, progress, ct).ConfigureAwait(false);
            if (before is null)
                return Fail("测量近远场角度失败（检查光斑仪/远场轴/光开关）");

            var (first, last) = before.Value;
            var angleX = first.AngleXDeg;
            var angleY = first.AngleYDeg;
            var diffX = last.AngleXDeg - first.AngleXDeg;
            var diffY = last.AngleYDeg - first.AngleYDeg;


            var diff = ControlDiff(profile, first, last);

            var angleXBefore = angleX;
            var angleYBefore = angleY;
            var diffBefore = diff;
            var movedX = 0.0;
            var movedY = 0.0;
            var movedDiff = 0.0;
            var iterations = 0;

            // 灵敏度标定（3×3：三根校正轴各试探一下，看三个误差各变多少）
            var jacobian = await CalibrateAsync(profile, io, firstChannel, lastChannel,
                axisX, axisY, axisDiff, probes, progress, ct).ConfigureAwait(false);
            if (jacobian is null)
                return Fail("灵敏度标定失败（读不到角度）");

            // 只用输入 X/Y 调出光角度（原工程 ScanXAngle / ScanYAngle 就是这么做的），
            // θZ 只用来平衡首尾（对应原工程「均匀角度」），不参与角度 X/Y 的解。
            var jXx = jacobian[0, 0];
            var jYy = jacobian[1, 1];
            var jDd = jacobian[2, 2];

            for (var iter = 1; iter <= maxIterations; iter++)
            {
                iterations = iter;
                ct.ThrowIfCancellationRequested();

                var eX = angleX - profile.TargetAngleXDeg;
                var eY = angleY - profile.TargetAngleYDeg;
                var eD = diff - profile.TargetAngleDiffDeg;

                OpticalAngleLog.Write($"   第 {iter} 次：角度误差 X {eX:+0.####;-0.####}° Y {eY:+0.####;-0.####}°，" +
                                      $"首尾差 X {diffX:+0.####;-0.####}° Y {diffY:+0.####;-0.####}°（控制用 {eD:+0.####;-0.####}°）");

                if (Math.Abs(eX) <= tolerance && Math.Abs(eY) <= tolerance && Math.Abs(eD) <= tolerance)
                {
                    break;
                }

                // 角度 X/Y：用输入 X/Y 自己的灵敏度解（2 元，不含 θZ）
                // 三根轴之间有交叉影响（转θZ 也会带一点角度、动X/Y 也会带一点首尾差），
                // 所以用标定好的 3×3 一起解；θZ 的主要作用仍是平衡首尾（它的列主要在差那一行）
                var solved = Solve3(jacobian, -eX, -eY, -eD);
                var (dX, dY) = solved is null ? (-eX / SafeGain(jXx), -eY / SafeGain(jYy)) : (solved.Value.X, solved.Value.Y);
                var dD = solved is null ? -eD / SafeGain(jDd) : solved.Value.D;
                dD = Math.Clamp(dD * damping, -maxSteps[2], maxSteps[2]);

                var unitX = UnitOf(axisX);
                var unitY = UnitOf(axisY);
                var unitD = UnitOf(axisDiff);
                OpticalAngleLog.Write($"   调整：{axisX} {dX:+0.###;-0.###}{unitX}、{axisY} {dY:+0.###;-0.###}{unitY}、" +
                                      $"{axisDiff} {dD:+0.###;-0.###}{unitD}");

                await MoveAxisRelativeAsync(io, axisX, dX, ct).ConfigureAwait(false);
                await MoveAxisRelativeAsync(io, axisY, dY, ct).ConfigureAwait(false);
                await MoveAxisRelativeAsync(io, axisDiff, dD, ct).ConfigureAwait(false);
                movedX += dX;
                movedY += dY;
                movedDiff += dD;

                var after = await MeasureChannelsAsync(profile, io, firstChannel, lastChannel, progress, ct).ConfigureAwait(false);
                if (after is null)
                    return Fail("调整后测量角度失败");

                var (first2, last2) = after.Value;
                angleX = first2.AngleXDeg;
                angleY = first2.AngleYDeg;
                diffX = last2.AngleXDeg - first2.AngleXDeg;
                diffY = last2.AngleYDeg - first2.AngleYDeg;
                diff = ControlDiff(profile, first2, last2);

                OpticalAngleLog.Write($"   → 实测：X {angleX:0.####}° Y {angleY:0.####}°，首尾差 X {diffX:0.####}° Y {diffY:0.####}°");
            }

            // 回到参考通道，便于后续操作
            if (profile.UseOpticalSwitch)
            {
                try
                {
                    await io.SwitchChannelAsync(Math.Clamp(profile.ReferenceChannel, 1, 4), ct).ConfigureAwait(false);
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

            var finalOk = Math.Abs(angleX - profile.TargetAngleXDeg) <= tolerance &&
                          Math.Abs(angleY - profile.TargetAngleYDeg) <= tolerance &&
                          Math.Abs(diff - profile.TargetAngleDiffDeg) <= tolerance;

            var message = finalOk
                ? $"角度耦合格：X {angleXBefore:0.####}→{angleX:0.####}°，Y {angleYBefore:0.####}→{angleY:0.####}°，" +
                  $"首尾差 {diffBefore:0.####}→{diff:0.####}°（{iterations} 次，{watch.ElapsedMilliseconds} ms）"
                : $"角度耦合未到合格范围：X {angleX:0.####}°（误差 {angleX - profile.TargetAngleXDeg:+0.####;-0.####}），" +
                  $"Y {angleY:0.####}°，差 {diff:0.####}°（合格 ±{tolerance:0.####}°）";

            OpticalAngleLog.Write($"=== {message} ===");

            return new AutoAngleResult(finalOk, message, angleXBefore, angleYBefore, diffBefore,
                angleX, angleY, diff, iterations, movedX, movedY, movedDiff);
        }
        catch (OperationCanceledException)
        {
            return Fail("已取消");
        }
        catch (Exception ex)
        {
            return Fail($"异常：{ex.GetType().Name} - {ex.Message}");
        }
    }

    /// <summary>校正轴是不是旋转轴（旋转=度，线性=μm）。</summary>
    private static bool IsRotaryAxis(string axisName)
        => MotionHub.Service.FindAxis(axisName)?.Kind == AwgWpf.Motor.AxisKind.Rotary;

    /// <summary>轴单位文字（日志用）。</summary>
    private static string UnitOf(string axisName) => IsRotaryAxis(axisName) ? "°" : "μm";

    /// <summary>标定试探量：旋转轴用角度，线性轴用 μm。</summary>
    private static double ProbeOf(OpticalAngleProfile profile, string axisName)
        => IsRotaryAxis(axisName)
            ? Math.Max(0.002, profile.AngleProbeDeg)
            : Math.Max(0.5, profile.AngleProbeLinearMicrons);

    /// <summary>单次限幅：旋转轴用角度，线性轴用 μm。</summary>
    private static double MaxStepOf(OpticalAngleProfile profile, string axisName)
        => IsRotaryAxis(axisName)
            ? Math.Max(0.001, profile.AngleMaxStepDeg)
            : Math.Max(1, profile.AngleMaxStepLinearMicrons);

    private static double SafeGain(double gain)
        => Math.Abs(gain) < 1e-6 ? 1e-6 * Math.Sign(gain == 0 ? 1 : gain) : gain;

    /// <summary>测首/尾通道的远近场出光角度。</summary>
    private static async Task<(ChannelAngles First, ChannelAngles Last)?> MeasureChannelsAsync(
        OpticalAngleProfile profile, IOpticalAngleIo io, int firstChannel, int lastChannel,
        IProgress<string>? progress, CancellationToken ct)
    {
        var result = new List<ChannelAngles>();
        foreach (var channel in new[] { firstChannel, lastChannel })
        {
            ct.ThrowIfCancellationRequested();

            if (profile.UseOpticalSwitch)
            {
                await io.SwitchChannelAsync(channel, ct).ConfigureAwait(false);
                if (profile.SwitchSettleMs > 0)
                    await Task.Delay(profile.SwitchSettleMs, ct).ConfigureAwait(false);
            }

            // 耦合角度时也要把光斑挪到中间：近场、远场各居中一次（远场居中会把质心抵消掉，
            // 所以角度用 SpotPairAngles 把光斑仪舞台移动量加回去）
            var pairs = await MeasurePairsAsync(profile, io, profile.FarAxisName,
                profile.SettleMs, $"CH{channel} 自动角度", progress, ct, centerAtEachField: profile.AutoAngleCenterSpot).ConfigureAwait(false);

            var distance = profile.FarDistanceMm * 1000.0;
            var (rawAngleX, rawAngleY) = SpotPairAngles(pairs, distance);
            var angleX = rawAngleX + profile.AngleOffsetX;
            var angleY = rawAngleY + profile.AngleOffsetY;

            // 居中后如果光斑还偏得很远（>光斑仪半宽 4.5mm 的 90%），说明视场里没抓到光斑，这组数据不可信
            var far = pairs.Far;
            var near = pairs.Near;
            var maxCentroid = new[] { Math.Abs(near.CentroidX), Math.Abs(near.CentroidY), Math.Abs(far.CentroidX), Math.Abs(far.CentroidY) }.Max();
            if (maxCentroid > 4000)
            {
                OpticalAngleLog.Write($"   !!! CH{channel} 光斑太偏（质心最大 {maxCentroid:0.#}μm），这组角度不可信；" +
                                      $"先确认光斑在光斑仪视场内、居中轴是否可用");
                return null;
            }

            OpticalAngleLog.Write($"   CH{channel} 角度：X {angleX:0.####}° Y {angleY:0.####}°" +
                                  $"（舞台纠正 近({pairs.NearStageX:0.#},{pairs.NearStageY:0.#}) 远({pairs.FarStageX:0.#},{pairs.FarStageY:0.#})；{pairs.Describe}）");
            result.Add(new ChannelAngles(channel, angleX, angleY, pairs.Near.CentroidX + pairs.NearStageX, pairs.Near.CentroidY + pairs.NearStageY));
        }

        return result.Count == 2 ? (result[0], result[1]) : null;
    }

    /// <summary>3×3 灵敏度标定：每根校正轴动 +probe，看三个误差各变化多少（°/°）。</summary>
    private static async Task<double[,]?> CalibrateAsync(
        OpticalAngleProfile profile, IOpticalAngleIo io, int firstChannel, int lastChannel,
        string axisX, string axisY, string axisDiff, double[] probes,
        IProgress<string>? progress, CancellationToken ct)
    {
        var jacobian = new double[3, 3];

        async Task<(double EX, double EY, double ED)?> ReadErrorsAsync()
        {
            var measured = await MeasureChannelsAsync(profile, io, firstChannel, lastChannel, progress, ct).ConfigureAwait(false);
            if (measured is null)
                return null;

            var (first, last) = measured.Value;
            return (first.AngleXDeg, first.AngleYDeg, ControlDiff(profile, first, last));
        }

        var baseline = await ReadErrorsAsync().ConfigureAwait(false);
        if (baseline is null)
            return null;

        var axes = new[] { axisX, axisY, axisDiff };
        for (var i = 0; i < axes.Length; i++)
        {
            ct.ThrowIfCancellationRequested();

            var probe = Math.Abs(probes[i]) < 1e-6 ? 1 : probes[i];
            await MoveAxisRelativeAsync(io, axes[i], probe, ct).ConfigureAwait(false);
            var moved = await ReadErrorsAsync().ConfigureAwait(false);
            await MoveAxisRelativeAsync(io, axes[i], -probe, ct).ConfigureAwait(false);

            if (moved is null)
                return null;

            jacobian[0, i] = (moved.Value.EX - baseline.Value.EX) / probe;
            jacobian[1, i] = (moved.Value.EY - baseline.Value.EY) / probe;
            jacobian[2, i] = (moved.Value.ED - baseline.Value.ED) / probe;

            OpticalAngleLog.Write($"   标定 {axes[i]}（试探 {probe:0.###}{UnitOf(axes[i])}，方向={profile.AngleDiffDirection}）：" +
                                  $"误差前 ({baseline.Value.EX:0.####},{baseline.Value.EY:0.####},{baseline.Value.ED:0.####}) " +
                                  $"后 ({moved.Value.EX:0.####},{moved.Value.EY:0.####},{moved.Value.ED:0.####})");
            OpticalAngleLog.Write($"      → 灵敏度 Δ角度X {jacobian[0, i]:0.####}、Δ角度Y {jacobian[1, i]:0.####}、" +
                                  $"Δ首尾差 {jacobian[2, i]:0.####}（°/轴单位）");
        }

        return jacobian;
    }

    /// <summary>2×2 线性方程：[[a,b],[c,d]]·(x,y) = (bx,by)；奇异退回对角。</summary>
    private static (double X, double Y) Solve2(double a, double b, double c, double d, double bx, double by)
    {
        var det = a * d - b * c;
        if (Math.Abs(det) < 1e-9)
            return (bx / SafeGain(a), by / SafeGain(d));

        return ((bx * d - b * by) / det, (a * by - bx * c) / det);
    }

    /// <summary>3×3 高斯消元；奇异返回 null。</summary>
    private static (double X, double Y, double D)? Solve3(double[,] j, double bX, double bY, double bD)
    {
        var m = new double[3, 4]
        {
            { j[0, 0], j[0, 1], j[0, 2], bX },
            { j[1, 0], j[1, 1], j[1, 2], bY },
            { j[2, 0], j[2, 1], j[2, 2], bD }
        };

        for (var col = 0; col < 3; col++)
        {
            var pivot = col;
            for (var row = col + 1; row < 3; row++)
            {
                if (Math.Abs(m[row, col]) > Math.Abs(m[pivot, col]))
                    pivot = row;
            }

            if (Math.Abs(m[pivot, col]) < 1e-9)
                return null;

            if (pivot != col)
            {
                for (var k = 0; k < 4; k++)
                    (m[col, k], m[pivot, k]) = (m[pivot, k], m[col, k]);
            }

            var divisor = m[col, col];
            for (var k = col; k < 4; k++)
                m[col, k] /= divisor;

            for (var row = 0; row < 3; row++)
            {
                if (row == col)
                    continue;

                var factor = m[row, col];
                if (Math.Abs(factor) < 1e-12)
                    continue;

                for (var k = col; k < 4; k++)
                    m[row, k] -= factor * m[col, k];
            }
        }

        return (m[0, 3], m[1, 3], m[2, 3]);
    }

    /// <summary>相对移动一根校正轴（度），并等它停稳。</summary>
    private static async Task MoveAxisRelativeAsync(
        IOpticalAngleIo io, string axisName, double deltaDeg, CancellationToken ct)
    {
        if (Math.Abs(deltaDeg) < 1e-6)
            return;

        await io.MoveAxisAsync(axisName, deltaDeg, ct).ConfigureAwait(false);
        await Task.Delay(120, ct).ConfigureAwait(false);
    }

    private static double StdDev(IReadOnlyList<double> values)
    {
        if (values.Count <= 1)
            return 0;

        var mean = values.Average();
        var sum = values.Sum(v => (v - mean) * (v - mean));
        return Math.Sqrt(sum / (values.Count - 1));
    }

    /// <summary>真实硬件实现。</summary>
    private sealed class HardwareOpticalAngleIo : IOpticalAngleIo
    {
        private readonly OpticalAngleProfile _profile;

        public HardwareOpticalAngleIo(OpticalAngleProfile profile) => _profile = profile;

        public async Task SwitchChannelAsync(int channel, CancellationToken ct)
        {
            if (channel <= 0)
                return;

            await AwgWpf.OpticalSwitch.OpticalSwitchHub.Service
                .SwitchChannelAsync(channel, ct).ConfigureAwait(false);
        }

        public async Task MoveAxisAsync(string axisName, double deltaMicrons, CancellationToken ct)
        {
            var axis = BeamSpotRunner.FindAxis(axisName);
            if (axis is null)
                throw new InvalidOperationException($"轴「{axisName}」不在 Motor.ini 中");

            var speed = string.Equals(axisName, _profile.AnalyzerXAxis, StringComparison.Ordinal)
                        || string.Equals(axisName, _profile.AnalyzerYAxis, StringComparison.Ordinal)
                ? Math.Max(_profile.CenterSpeedPps, 10)
                : Math.Max(_profile.FarSpeedPps, 10);

            var result = await MotionHub.Service.MoveRelativeAsync(axis.Key, deltaMicrons, speed, ct,
                blockOnLimit: true, invertDirection: false).ConfigureAwait(false);
            if (!result.Success)
                throw new InvalidOperationException(result.Message);

            await WaitStoppedAsync(axis.Key, ct).ConfigureAwait(false);
        }

        public async Task<double?> ReadAxisPositionAsync(string axisName, CancellationToken ct)
        {
            var axis = BeamSpotRunner.FindAxis(axisName);
            if (axis is null)
                return null;

            var (ok, value) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
            return ok ? value : null;
        }

        public async Task MoveAxisToAsync(string axisName, double targetMicrons, double speedPps, CancellationToken ct)
        {
            var axis = BeamSpotRunner.FindAxis(axisName);
            if (axis is null)
                throw new InvalidOperationException($"轴「{axisName}」不在 Motor.ini 中");

            await WaitAxisIdleAsync(axis.Key, ct).ConfigureAwait(false);
            await Task.Delay(80, ct).ConfigureAwait(false);   // 等位置读数刷新

            // 已经在目标位置就别下发（否则报「步距过小（0 μm），未下发」）
            var (okPos, current) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
            if (okPos && Math.Abs(targetMicrons - current) < 1)
            {
                OpticalAngleLog.Write($"   「{AxisDisplay(axis.Key)}」已在 {current:0.###}，跳过绝对移动");
                return;
            }

            // 速度必须 > 0：传 0 会报「设置速度失败 0x00000019 — 加载配置出错」
            var speed = speedPps > 0 ? speedPps : Math.Max(10, axis.DefaultSpeed > 0 ? axis.DefaultSpeed : 2000);
            var result = await MotionHub.Service.MoveToAsync(axis.Key, targetMicrons, speed, ct).ConfigureAwait(false);

            if (!result.Success)
            {
                if (result.Message.Contains("步距过小"))
                {
                    OpticalAngleLog.Write($"   「{AxisDisplay(axis.Key)}」步距过小（基本已在目标位置），跳过");
                    return;
                }

                throw new InvalidOperationException(result.Message);
            }

            await WaitAxisIdleAsync(axis.Key, ct).ConfigureAwait(false);
        }

        /// <summary>等某根轴停下来（最多 15s）。</summary>
        private static async Task WaitAxisIdleAsync(string axisKey, CancellationToken ct, int timeoutMs = 15000)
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

                await Task.Delay(50, ct).ConfigureAwait(false);
            }

            throw new InvalidOperationException($"轴「{AxisDisplay(axisKey)}」15s 内没停下来");
        }

        public async Task<bool> MoveToCouplingPositionAsync(string name, CancellationToken ct)
        {
            var position = CouplingHub.Find(name);
            if (position is null)
            {
                OpticalAngleLog.Write($"   !!! 找不到耦合位置「{name}」：先到「参数设置 → 耦合位置」里建一个");
                return false;
            }

            // 先等位置上的轴都停稳：上一次测量失败/还没停就移动会报「正在运动中」
            foreach (var axisKey in position.AxisTargets.Keys.ToList())
            {
                try
                {
                    await WaitAxisIdleAsync(axisKey, ct).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    OpticalAngleLog.Write($"   等待轴「{AxisDisplay(axisKey)}」停稳失败：{ex.Message}（继续尝试移动）");
                }
            }

            var result = await CouplingPositionRunner.MoveToAsync(position, null, ct).ConfigureAwait(false);
            if (!result.Success)
            {
                OpticalAngleLog.Write($"   !!! 回到耦合位置「{name}」失败：{result.Message}");
                return false;
            }

            return true;
        }

        public async Task<bool> SaveCouplingPositionAsync(string name, IReadOnlyList<string> axisKeys, CancellationToken ct)
        {
            var targets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            foreach (var key in axisKeys.Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                var axis = BeamSpotRunner.FindAxis(key);
                if (axis is null)
                    continue;

                var (ok, value) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
                if (ok)
                    targets[axis.Key] = value;
            }

            if (targets.Count == 0)
            {
                OpticalAngleLog.Write($"   !!! 保存耦合位置「{name}」失败：一个轴的当前位置都没读到");
                return false;
            }

            var existing = CouplingHub.Find(name)?.Clone();
            var position = existing ?? new CouplingPosition { Name = name };
            if (existing is null)
                OpticalAngleLog.Write($"   耦合位置「{name}」不存在，按当前位置新建");

            foreach (var pair in targets)
                position.Set(pair.Key, pair.Value);

            var list = CouplingHub.Positions.Select(p => p.Clone()).ToList();
            var index = list.FindIndex(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
                list[index] = position;
            else
                list.Add(position);

            CouplingHub.Update(list);
            OpticalAngleLog.Write($"   已把当前分析仪位置保存到耦合位置「{name}」：" +
                                  string.Join("，", targets.Select(t => $"{AxisDisplay(t.Key)}={t.Value:0.###}")));
            return true;
        }

        public async Task<SpotReading?> ReadSpotAsync(CancellationToken ct)
        {
            var service = BeamProfilerHub.Service;
            if (!service.IsConnected)
                return null;

            var slit = Math.Max(1, BeamProfilerHub.Settings.SlitWidthMicrons);
            var frames = Math.Clamp(_profile.Frames, 1, 9);

            var cx = new List<double>();
            var cy = new List<double>();
            var wx = new List<double>();
            var wy = new List<double>();

            for (var i = 0; i < frames; i++)
            {
                var frame = await service.AcquireAsync(ct).ConfigureAwait(false);
                if (frame is null || !frame.Valid)
                    continue;

                var px = frame.FindProfile(slit, 0);
                var py = frame.FindProfile(slit, 1);
                if (px is null || !px.HasData || py is null || !py.HasData)
                    continue;

                var widthX = WidthOf(px.Calculation, _profile.Metric);
                var widthY = WidthOf(py.Calculation, _profile.Metric);
                if (widthX is null || widthY is null)
                    continue;

                // 光角度用峰值位置更稳（质心受边缘噪声/裁切影响，现场 σ 能到上千 μm）
                var usePeak = _profile.PositionSource == SpotPositionSource.Peak;
                var posX = usePeak ? px.Calculation.PeakPosition : px.Calculation.CentroidPosition;
                var posY = usePeak ? py.Calculation.PeakPosition : py.Calculation.CentroidPosition;

                // 驱动偶尔给 0（没算出来），这时退回质心，别把 0 当位置用
                if (usePeak && Math.Abs(posX) < 1e-9) posX = px.Calculation.CentroidPosition;
                if (usePeak && Math.Abs(posY) < 1e-9) posY = py.Calculation.CentroidPosition;

                cx.Add(posX);
                cy.Add(posY);
                wx.Add(widthX.Value);
                wy.Add(widthY.Value);
            }

            return cx.Count == 0
                ? null
                : new SpotReading(Median(cx), Median(cy), Median(wx), Median(wy));
        }

        private static double? WidthOf(BeamCalculation c, BeamSpotMetric metric)
        {
            var fourSigma = c.Sigma > 0 ? c.Sigma * 4 : double.NaN;
            var value = metric switch
            {
                BeamSpotMetric.FourSigma => fourSigma,
                BeamSpotMetric.Gaussian => c.GaussianFitDiameter > 0 ? c.GaussianFitDiameter : fourSigma,
                _ => c.BeamWidthClip > 0 ? c.BeamWidthClip : fourSigma
            };

            return double.IsFinite(value) && value > 0 ? value : null;
        }

        private static async Task WaitStoppedAsync(string axisKey, CancellationToken ct, int timeoutMs = 15000)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < timeoutMs)
            {
                ct.ThrowIfCancellationRequested();
                bool? moving;
                try
                {
                    moving = await Task.Run(() => MotionHub.Service.IsMovingAsync(axisKey), ct).ConfigureAwait(false);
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

                await Task.Delay(50, ct).ConfigureAwait(false);
            }
        }
    }
}
