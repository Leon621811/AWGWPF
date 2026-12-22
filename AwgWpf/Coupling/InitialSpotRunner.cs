using System.Diagnostics;
using AwgWpf.Beam;
using AwgWpf.Motion;

namespace AwgWpf.Coupling;

/// <summary>
/// 寻找初始光斑：光斑仪停在初始光位置（中心对着棱镜中间，±4500 视场内），**不居中、不平移通道**，
/// 只切光开关，用输入端 X/Y 轴分别给首通道、尾通道找一个有效光斑（高斯强度 + 高斯直径判定），
/// 记录光斑数据和 XY 坐标，供以后调 θZ 平衡首尾通道。
/// <para>
/// 效率优先：先点位扫描找第一个有效点（有总点数上限），找到后就在附近三点精扫收敛，找不到再换点。
/// </para>
/// </summary>
public static class InitialSpotRunner
{
    /// <summary>一个采样点（含判定所需的全部信息）。</summary>
    public readonly record struct SpotProbe(
        double CentroidX,
        double CentroidY,
        double WidthX,
        double WidthY,
        double Peak,
        double GaussDiameter,
        double GaussFitPercent)
    {
        /// 该读数是否有有效数据。
        public bool HasData => double.IsFinite(CentroidX) && double.IsFinite(WidthX) && double.IsFinite(CentroidY);

        /// <summary>拟合度换算成百分比（驱动可能返回 0~1 小数）。</summary>
        public double FitPercent(InitialSpotProfile p)
        {
            if (!double.IsFinite(GaussFitPercent) || GaussFitPercent <= 0)
                return 0;

            return p.FitScale switch
            {
                1 => GaussFitPercent * 100,
                2 => GaussFitPercent,
                _ => GaussFitPercent <= 1.0 ? GaussFitPercent * 100 : GaussFitPercent
            };
        }


        /// <summary>光斑是不是贴在量程边缘（被裁掉一部分，直径/拟合度不可信）。</summary>
        public bool NearEdge(InitialSpotProfile p)
        {
            if (!HasData || p.SensorHalfWidthUm <= 0)
                return false;

            var limit = p.SensorHalfWidthUm - Math.Max(0, p.EdgeMarginUm);
            return Math.Abs(CentroidX) >= limit || Math.Abs(CentroidY) >= limit;
        }

        /// <summary>
        /// 「像光斑」的宽松判定：只看有没有明显亮峰 + 有质心。
        /// 边缘被裁时直径/拟合度都失真，所以这时不看它们；对中之后再严格判定。
        /// </summary>
        public bool IsSpotLike(InitialSpotProfile p, out string reason)
        {
            reason = "";

            if (!HasData)
            {
                reason = "读不到光斑";
                return false;
            }

            if (Peak <= 0 || !double.IsFinite(Peak))
            {
                reason = "没有峰值（光太弱/没光）";
                return false;
            }

            var minPeak = p.MinPeak > 0 ? p.MinPeak * Math.Max(0.05, p.SpotLikePeakFactor) : 0;
            if (minPeak > 0 && Peak < minPeak)
            {
                reason = $"峰值 {Peak:0.###} < 像光斑下限 {minPeak:0.###}";
                return false;
            }

            return true;
        }
        /// <summary>是不是有效光斑（高斯强度 + 高斯直径 + 拟合度）。</summary>
        public bool IsValid(InitialSpotProfile p, out string reason)
        {
            reason = "";

            if (!HasData)
            {
                reason = "读不到光斑";
                return false;
            }

            if (p.MinPeak > 0 && Peak < p.MinPeak)
            {
                reason = $"峰值 {Peak:0.###} < 下限 {p.MinPeak:0.###}";
                return false;
            }

            // 光斑贴在量程边缘：直径被裁、拟合度失真，这时不能拿它们判无效（先自动对中再测）
            if (NearEdge(p))
            {
                reason = "（贴边，先自动对中）";
                return true;
            }

            var fit = FitPercent(p);
            if (p.RequireGaussFit && p.MinFitPercent > 0 && fit > 0 && fit < p.MinFitPercent)
            {
                reason = $"高斯拟合度 {fit:0.#}% < 下限 {p.MinFitPercent:0.#}%（原始 {GaussFitPercent:0.####}）";
                return false;
            }

            if (p.MinDiameterUm > 0 && GaussDiameter > 0 && GaussDiameter < p.MinDiameterUm)
            {
                reason = $"高斯直径 {GaussDiameter:0.#}μm < 下限 {p.MinDiameterUm:0.#}μm";
                return false;
            }

            if (p.MaxDiameterUm > 0 && GaussDiameter > 0 && GaussDiameter > p.MaxDiameterUm)
            {
                reason = $"高斯直径 {GaussDiameter:0.#}μm > 上限 {p.MaxDiameterUm:0.#}μm";
                return false;
            }

            return true;
        }

        /// <summary>是不是「像点」：峰值归一化 × 直径越小越好（用来在多个有效点里挑最好的）。</summary>
        public double Score => Peak / Math.Max(1.0, GaussDiameter);
    }

    /// <summary>一个通道的找光结果。</summary>
    public sealed record ChannelProbeResult(
        int Channel,
        bool Found,
        SpotProbe Best,
        double BestX,
        double BestY,
        int PointsTried,
        string Reason);

    /// <summary>
    /// 找一次初始光斑。<paramref name="io"/> 传 null 用真实硬件；测试用假 IO。
    /// </summary>
    public static async Task<InitialSpotResult> RunAsync(
        InitialSpotProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        IBeamSpotFindIo? io = null)
    {
        var watch = Stopwatch.StartNew();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "（未命名）" : profile.Name;

        InitialSpotResult Fail(string message, string detail = "")
        {
            InitialSpotLog.Write($"!!! {message} {detail}");
            return new InitialSpotResult(false, message, null, null, detail);
        }

        if (!MachineOperationCoordinator.TryAcquire("寻找初始光斑", MachineOperationKind.Automation,
                out var operation, out var busyReason))
            return Fail(busyReason);
        using var operationScope = operation!;
        var usingHardware = io is null;

        if (!profile.Enabled)
            return Fail($"方案「{name}」已停用");

        if (profile.XStep <= 0 || profile.YStep <= 0)
            return Fail("X/Y 扫描步距必须大于 0");

        io ??= new HardwareInitialSpotIo(profile);

        InitialSpotLog.Write($"=== 寻找初始光斑「{name}」开始：{profile.Describe()} ===");

        try
        {
            if (profile.StageCenterMode == 0)
            {
                // 移到行程中点：按软限位算中点 + 位置回读验证 —— 这是「保证光斑仪在中间」唯一可靠的做法
                var centered = await CenterStageAsync(profile, io, progress, ct).ConfigureAwait(false);
                if (!centered.Ok)
                    return Fail($"光斑仪没能移到中间：{centered.Message}", centered.Detail);

                InitialSpotLog.Write($"   光斑仪已归中：{centered.Detail}");
            }
            else if (profile.StageCenterMode == 1)
            {
                progress?.Report($"回初始光位置「{profile.StartPositionName}」");
                var ok = await io.MoveToCouplingPositionAsync(profile.StartPositionName, ct).ConfigureAwait(false);
                if (!ok)
                    return Fail($"回不到初始光位置「{profile.StartPositionName}」");

                InitialSpotLog.Write($"   已回到初始光位置「{profile.StartPositionName}」（不居中、不平移通道）");
            }

            // 记录「起点」：每通道都从这里向正负方向扫，不接着上一通道精扫后的位置
            var startX = await io.ReadAxisPositionAsync(profile.InputXAxis, ct).ConfigureAwait(false) ?? 0;
            var startY = await io.ReadAxisPositionAsync(profile.InputYAxis, ct).ConfigureAwait(false) ?? 0;
            InitialSpotLog.Write($"   起点坐标：输入X={startX:0.###}，输入Y={startY:0.###}");

            var channels = new List<int>();

            if (profile.FirstChannel > 0)
                channels.Add(Math.Clamp(profile.FirstChannel, 1, 4));
            if (profile.LastChannel > 0 && !channels.Contains(Math.Clamp(profile.LastChannel, 1, 4)))
                channels.Add(Math.Clamp(profile.LastChannel, 1, 4));

            if (channels.Count == 0)
                return Fail("首通道和尾通道都没配");

            var results = new List<ChannelProbeResult>();

            foreach (var channel in channels)
            {
                ct.ThrowIfCancellationRequested();

                progress?.Report($"切光开关 CH{channel}，找初始光斑");

                if (profile.UseOpticalSwitch)
                {
                    await io.SwitchChannelAsync(channel, ct).ConfigureAwait(false);
                    if (profile.SwitchSettleMs > 0)
                        await Task.Delay(profile.SwitchSettleMs, ct).ConfigureAwait(false);
                }

                var one = await FindOnChannelAsync(profile, io, channel, startX, startY, progress, ct).ConfigureAwait(false);
                results.Add(one);

                InitialSpotLog.Write(one.Found
                    ? $"  CH{channel} 找到有效光斑：输入X={one.BestX:0.###} Y={one.BestY:0.###}，" +
                      $"质心 ({one.Best.CentroidX:0.#}, {one.Best.CentroidY:0.#})μm，" +
                      $"高斯直径 {one.Best.GaussDiameter:0.#}μm，峰值 {one.Best.Peak:0.###}，" +
                      $"拟合度 {one.Best.FitPercent(profile):0.#}%（试了 {one.PointsTried} 点）"
                    : $"  CH{channel} 没找到有效光斑：{one.Reason}（试了 {one.PointsTried} 点）");
            }

            var firstChannel = profile.FirstChannel > 0
                ? results.FirstOrDefault(r => r.Channel == Math.Clamp(profile.FirstChannel, 1, 4))
                : null;
            var lastChannel = profile.LastChannel > 0
                ? results.FirstOrDefault(r => r.Channel == Math.Clamp(profile.LastChannel, 1, 4))
                : null;

            InitialSpotData? ToData(ChannelProbeResult? r, int channel)
                => r is null || !r.Found
                    ? null
                    : new InitialSpotData(channel, r.BestX, r.BestY, r.Best.CentroidX, r.Best.CentroidY,
                        r.Best.Peak, r.Best.GaussDiameter, r.Best.FitPercent(profile), r.Best.WidthX, r.Best.WidthY);

            var first = ToData(firstChannel, Math.Clamp(profile.FirstChannel, 1, 4));
            var last = ToData(lastChannel, Math.Clamp(profile.LastChannel, 1, 4));

            var foundCount = results.Count(r => r.Found);
            var allFound = foundCount == results.Count;

            var detail = string.Join("\n", results.Select(r => r.Found
                ? $"CH{r.Channel}：找到（质心 {r.Best.CentroidX:0.#}, {r.Best.CentroidY:0.#}μm，直径 {r.Best.GaussDiameter:0.#}μm，" +
                  $"峰值 {r.Best.Peak:0.###}，拟合度 {r.Best.FitPercent(profile):0.#}%，输入X={r.BestX:0.###} Y={r.BestY:0.###}）"
                : $"CH{r.Channel}：没找到（{r.Reason}）"));

            var delta = first is not null && last is not null
                ? $"首尾 ΔX={last.InputX - first.InputX:+0.###;-0.###}μm，ΔY={last.InputY - first.InputY:+0.###;-0.###}μm"
                : "";

            var message = allFound
                ? $"找到初始光斑：{foundCount} 个通道都找到了（用时 {watch.ElapsedMilliseconds} ms）" +
                  (delta.Length > 0 ? $"，{delta}" : "")
                : $"只找到 {foundCount}/{results.Count} 个通道的初始光斑（用时 {watch.ElapsedMilliseconds} ms）";

            var final = new InitialSpotResult(allFound, message, first, last, detail);
            InitialSpotHub.SaveResult(final);

            InitialSpotLog.Write($"=== {message} ===");
            foreach (var line in detail.Split('\n'))
                InitialSpotLog.Write($"   {line}");
            if (delta.Length > 0)
                InitialSpotLog.Write($"   {delta}");

            return final;
        }
        catch (OperationCanceledException)
        {
            InitialSpotLog.Write($"=== 寻找初始光斑已取消（{watch.ElapsedMilliseconds} ms） ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(false);
            return new InitialSpotResult(false, "已取消", null, null, "");
        }
        catch (Exception ex)
        {
            InitialSpotLog.Write($"=== 寻找初始光斑异常：{ex.GetType().Name} - {ex.Message} ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(false);
            return new InitialSpotResult(false, $"异常：{ex.GetType().Name} - {ex.Message}", null, null, "");
        }
    }

    /// <summary>
    /// 把光斑自动挪到光斑仪中心（用归中轴1/2 = 分析仪 Y/Z）。
    /// 边缘光斑被裁时直径/拟合度都不准，必须先对中再测，否则「最大高斯直径」永远测不到。
    /// 用试探标定解出两根轴对光斑 X/Y 的方向与交叉，再迭代收敛。
    /// </summary>
    private static async Task<(bool Ok, SpotProbe Probe, string Message)> CenterSpotAsync(
        InitialSpotProfile profile, IBeamSpotFindIo io, IProgress<string>? progress, CancellationToken ct)
    {
        var axis1 = profile.StageAxis1;
        var axis2 = profile.StageAxis2;
        var tol = Math.Max(1, profile.CenterSpotToleranceUm);
        var maxIterations = Math.Max(1, Math.Clamp(profile.CenterSpotMaxIterations, 1, 30));
        var maxStep = Math.Max(20, profile.CenterSpotMaxStepUm);
        var probeStep = Math.Clamp(profile.CenterSpotProbeUm, 20, 2000);

        var p0 = await ReadProbeAsync(profile, io, ct).ConfigureAwait(false);
        if (p0 is null || !p0.Value.HasData)
            return (false, default, "读不到光斑，无法对中");

        // ---- 标定：两根轴各挪一小步，看光斑往哪走 ----
        double j11 = 0, j21 = 0, j12 = 0, j22 = 0;
        var haveJ = false;
        try
        {
            var a1 = await io.ReadAxisPositionAsync(axis1, ct).ConfigureAwait(false) ?? 0;
            await io.MoveAxisToAsync(axis1, a1 + probeStep, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);
            var p1 = await ReadProbeAsync(profile, io, ct).ConfigureAwait(false);
            await io.MoveAxisToAsync(axis1, a1, profile.SpeedPps, ct).ConfigureAwait(false);

            var b1 = await io.ReadAxisPositionAsync(axis2, ct).ConfigureAwait(false) ?? 0;
            await io.MoveAxisToAsync(axis2, b1 + probeStep, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);
            var p2 = await ReadProbeAsync(profile, io, ct).ConfigureAwait(false);
            await io.MoveAxisToAsync(axis2, b1, profile.SpeedPps, ct).ConfigureAwait(false);

            if (p1 is not null && p1.Value.HasData && p2 is not null && p2.Value.HasData)
            {
                j11 = (p1.Value.CentroidX - p0.Value.CentroidX) / probeStep;
                j21 = (p1.Value.CentroidY - p0.Value.CentroidY) / probeStep;
                j12 = (p2.Value.CentroidX - p0.Value.CentroidX) / probeStep;
                j22 = (p2.Value.CentroidY - p0.Value.CentroidY) / probeStep;
                haveJ = Math.Abs(j11 * j22 - j12 * j21) > 1e-6;

                InitialSpotLog.Write($"   对中标定：{axis1} → ({j11 * probeStep:+0.#;-0.#}, {j21 * probeStep:+0.#;-0.#})μm；" +
                                      $"{axis2} → ({j12 * probeStep:+0.#;-0.#}, {j22 * probeStep:+0.#;-0.#})μm");
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            InitialSpotLog.Write($"   对中标定失败（{ex.Message}），退回逐轴试步");
        }

        var last = p0.Value;
        for (var iter = 1; iter <= maxIterations; iter++)
        {
            ct.ThrowIfCancellationRequested();

            var spot = await ReadProbeAsync(profile, io, ct).ConfigureAwait(false);
            if (spot is null || !spot.Value.HasData)
                return (false, last, "对中过程中读不到光斑");

            last = spot.Value;
            var dx = profile.CenterTargetX - spot.Value.CentroidX;
            var dy = profile.CenterTargetY - spot.Value.CentroidY;

            if (iter <= 2)
                InitialSpotLog.Write($"   自动对中第 {iter} 次：质心 ({spot.Value.CentroidX:0.-#}, {spot.Value.CentroidY:0.-#})μm，" +
                                      $"偏差 ({dx:0.-#}, {dy:0.-#})μm");

            if (Math.Abs(dx) <= tol && Math.Abs(dy) <= tol)
            {
                InitialSpotLog.Write($"   自动对中完成（第 {iter} 次）：质心 ({spot.Value.CentroidX:0.-#}, {spot.Value.CentroidY:0.-#})，" +
                                      $"直径 {spot.Value.GaussDiameter:0.-#}μm");
                progress?.Report("光斑已自动对中");
                return (true, spot.Value, "已对中");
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

            var pos1 = await io.ReadAxisPositionAsync(axis1, ct).ConfigureAwait(false);
            if (pos1 is not null && Math.Abs(step1) > 0.5)
                await io.MoveAxisToAsync(axis1, pos1.Value + step1, profile.SpeedPps, ct).ConfigureAwait(false);

            var pos2 = await io.ReadAxisPositionAsync(axis2, ct).ConfigureAwait(false);
            if (pos2 is not null && Math.Abs(step2) > 0.5)
                await io.MoveAxisToAsync(axis2, pos2.Value + step2, profile.SpeedPps, ct).ConfigureAwait(false);

            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);
        }

        InitialSpotLog.Write($"   自动对中没收敛（{maxIterations} 次仍在公差 {tol:0.#}μm 外）");
        return (false, last, $"对中没收敛（偏差 {profile.CenterTargetX - last.CentroidX:0.-#}, {profile.CenterTargetY - last.CentroidY:0.-#}）");
    }
    /// <summary>
    /// 把光斑仪移到**行程中点**并验证：
    /// 中点 = (软限位Min + Max) / 2，绝对定位后回读位置，偏差超公差就判失败（不会“以为在中间”）。
    /// </summary>
    private static async Task<(bool Ok, string Message, string Detail)> CenterStageAsync(
        InitialSpotProfile profile, IBeamSpotFindIo io, IProgress<string>? progress, CancellationToken ct)
    {
        var axes = new List<string> { profile.StageAxis1, profile.StageAxis2 };
        if (profile.CenterStageZ && !string.IsNullOrWhiteSpace(profile.StageAxis3))
            axes.Add(profile.StageAxis3);

        var lines = new List<string>();
        var tolerance = Math.Max(1, profile.StageCenterToleranceUm);

        foreach (var axisName in axes)
        {
            if (string.IsNullOrWhiteSpace(axisName))
                continue;

            var axis = BeamSpotRunner.FindAxis(axisName)
                       ?? MotionHub.Axes.FirstOrDefault(a =>
                           string.Equals(a.DisplayName, axisName, StringComparison.OrdinalIgnoreCase));

            if (axis is null)
                return (false, $"轴「{axisName}」不在 Motor.ini 里", string.Join("；", lines));

            if (!axis.Limit.Enabled || Math.Abs(axis.Limit.Max - axis.Limit.Min) < 1e-6)
            {
                var hint = $"轴「{axis.DisplayName}」没配软限位/行程为 0，算不出中点";
                InitialSpotLog.Write($"   !!! {hint}");
                return (false, hint + "（到「马达参数」里填软限位，或把定位方式改成「回初始光位置」）",
                    string.Join("；", lines));
            }

            var lo = Math.Min(axis.Limit.Min, axis.Limit.Max);
            var hi = Math.Max(axis.Limit.Min, axis.Limit.Max);
            var middle = (lo + hi) / 2.0;

            progress?.Report($"光斑仪归中：{axis.DisplayName} → {middle:0.###}（行程 {lo:0.###}~{hi:0.###}）");
            await io.MoveAxisToAsync(axisName, middle, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);

            var actual = await io.ReadAxisPositionAsync(axisName, ct).ConfigureAwait(false);
            if (actual is null)
                return (false, $"轴「{axis.DisplayName}」归中后读不到位置", string.Join("；", lines));

            var deviation = Math.Abs(actual.Value - middle);
            lines.Add($"{axis.DisplayName} 中点 {middle:0.###}（行程 {lo:0.###}~{hi:0.###}），" +
                      $"实际 {actual.Value:0.###}，偏差 {deviation:0.###}{axis.UnitText}");

            InitialSpotLog.Write($"   {axis.DisplayName} 归中：目标 {middle:0.###}，实际 {actual.Value:0.###}，" +
                                  $"偏差 {deviation:0.###}（公差 {tolerance:0.###}）");

            if (deviation > tolerance)
            {
                // 再补一次（有时第一下被限位/丢步拦）——还不行就报错
                await io.MoveAxisToAsync(axisName, middle, profile.SpeedPps, ct).ConfigureAwait(false);
                await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);
                var retry = await io.ReadAxisPositionAsync(axisName, ct).ConfigureAwait(false);
                if (retry is not null)
                {
                    deviation = Math.Abs(retry.Value - middle);
                    lines[^1] = $"{axis.DisplayName} 中点 {middle:0.###}，实际 {retry.Value:0.###}，" +
                                $"偏差 {deviation:0.###}{axis.UnitText}（补一次后）";
                }

                if (deviation > tolerance)
                    return (false, $"轴「{axis.DisplayName}」归中偏差 {deviation:0.###} 超过公差 {tolerance:0.###}",
                        string.Join("；", lines));
            }
        }

        // 3) 再确认光斑确实落在视场中间区域（只提示，不中止）
        if (profile.VerifySpotInView)
        {
            var spot = await io.ReadSpotAsync(ct).ConfigureAwait(false);
            if (spot is null)
            {
                lines.Add("读不到光斑（光斑仪没连/光太弱）");
            }
            else
            {
                var window = Math.Max(100, profile.SpotViewWindowUm);
                var inside = Math.Abs(spot.Value.CentroidX) <= window && Math.Abs(spot.Value.CentroidY) <= window;
                lines.Add($"光斑质心 ({spot.Value.CentroidX:0.#}, {spot.Value.CentroidY:0.#})μm" +
                          (inside ? $"（在视场中间 ±{window:0.#} 内）" : $"（超出 ±{window:0.#} 窗口：光斑偏边，找光可能找不到）"));
                InitialSpotLog.Write($"   {lines[^1]}");
            }
        }

        progress?.Report("光斑仪已归中");
        return (true, "光斑仪已归中", string.Join("；", lines));
    }
    /// <summary>在一个通道上找有效光斑：点位扫描 + 命中后三点精扫收敛。</summary>
    private static async Task<ChannelProbeResult> FindOnChannelAsync(
        InitialSpotProfile profile,
        IBeamSpotFindIo io,
        int channel,
        double startX,
        double startY,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var xAxis = profile.InputXAxis;
        var yAxis = profile.InputYAxis;

        var budget = Math.Max(4, Math.Clamp(profile.MaxSearchPoints, 4, 400));
        var rounds = Math.Max(0, Math.Clamp(profile.MaxExpandRounds, 0, 5));
        var factor = Math.Max(1.2, profile.ExpandFactor);

        var tried = 0;
        var lastReason = "没扫到有效光斑";
        var bestSeen = "";
        var bestSeenScore = -1.0;
        SpotProbe? bestSeenProbe = null;
        var bestSeenX = 0.0;
        var bestSeenY = 0.0;

        for (var round = 0; round <= rounds; round++)
        {
            ct.ThrowIfCancellationRequested();

            // 每轮都从**起点**开始，向正负两个方向扫（不是接着上一个通道的位置）
            var rangeX = profile.XRange * Math.Pow(factor, round);
            var rangeY = profile.YRange * Math.Pow(factor, round);

            if (round > 0)
                InitialSpotLog.Write($"   CH{channel} 第 {round} 轮扩展：X ±{rangeX:0.#}，Y ±{rangeY:0.#}");

            await io.MoveAxisToAsync(xAxis, startX, profile.SpeedPps, ct).ConfigureAwait(false);
            await io.MoveAxisToAsync(yAxis, startY, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);

            var candidates = new List<(SpotProbe Probe, double X, double Y)>();
            var bestScore = 0.0;
            var noImprove = 0;
            var enough = Math.Max(1, Math.Clamp(profile.MaxCandidates, 1, 10));
            var roundTried = 0;
            var centeredThisRound = false;

            // 网格按预算分配：**X 和 Y 都要覆盖**（至少 3 行 3 列），不能把预算全给 X 只剩 1 行 Y
            var neededX = Math.Max(3, (int)Math.Floor(2 * rangeX / profile.XStep) + 1);
            var neededY = Math.Max(3, (int)Math.Floor(2 * rangeY / profile.YStep) + 1);
            var xCount = neededX;
            var yCount = neededY;
            var stepX = profile.XStep;
            var stepY = profile.YStep;

            if ((long)neededX * neededY > budget)
            {
                // 按面积等比缩放，保证两个方向都被扫到
                var scale = Math.Sqrt((double)budget / (neededX * neededY));
                xCount = Math.Max(3, Math.Min(neededX, (int)Math.Floor(neededX * scale)));
                yCount = Math.Max(3, Math.Min(neededY, (int)Math.Floor(neededY * scale)));

                while ((long)xCount * yCount > budget && (xCount > 3 || yCount > 3))
                {
                    if (xCount >= yCount && xCount > 3)
                        xCount--;
                    else if (yCount > 3)
                        yCount--;
                    else
                        xCount--;
                }

                stepX = xCount > 1 ? 2 * rangeX / (xCount - 1) : profile.XStep;
                stepY = yCount > 1 ? 2 * rangeY / (yCount - 1) : profile.YStep;

                InitialSpotLog.Write($"   CH{channel} 网格压缩到 {xCount}×{yCount} 点" +
                                     $"（步距 X {stepX:0.#}，Y {stepY:0.#}，预算 {budget}）");
            }

            for (var yi = 0; yi < yCount && roundTried < budget; yi++)
            {
                var y = startY - rangeY + yi * stepY;
                await io.MoveAxisToAsync(yAxis, y, profile.SpeedPps, ct).ConfigureAwait(false);
                await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);

                for (var xi = 0; xi < xCount && roundTried < budget; xi++)
                {
                    ct.ThrowIfCancellationRequested();
                    if (MotionHub.IsEmergencyStop)
                        throw new InvalidOperationException("软件急停已生效");

                    var x = startX - rangeX + xi * stepX;
                    await io.MoveAxisToAsync(xAxis, x, profile.SpeedPps, ct).ConfigureAwait(false);
                    await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);

                    var probe = await ReadProbeAsync(profile, io, ct).ConfigureAwait(false);
                    roundTried++;
                    tried++;

                    progress?.Report($"CH{channel} 找光：X={x:0.#} Y={y:0.#}" +
                                    $"（第 {round + 1} 轮，{roundTried}/{budget}）");

                    if (probe is null)
                    {
                        lastReason = "读不到光斑（光斑仪没连/光太弱）";
                        continue;
                    }

                    // 像光斑但还不合格（常见：贴在量程边缘、直径被裁）→ 先自动对中，再严格判定
                    if (profile.AutoCenterSpot && !centeredThisRound &&
                        !probe.Value.IsValid(profile, out _) && probe.Value.IsSpotLike(profile, out _))
                    {
                        centeredThisRound = true;
                        progress?.Report($"CH{channel} 识别到光斑（质心 {probe.Value.CentroidX:0.#}, {probe.Value.CentroidY:0.#}μm），自动对中");

                        var centered = await CenterSpotAsync(profile, io, progress, ct).ConfigureAwait(false);
                        InitialSpotLog.Write($"   CH{channel} 自动对中：{(centered.Ok ? "成功" : "失败")}，{centered.Message}");

                        if (centered.Ok)
                        {
                            // 对中后在当前输入 X/Y 位置重新读：这时直径/拟合度才是真实的
                            var after = await ReadProbeAsync(profile, io, ct).ConfigureAwait(false);
                            if (after is not null)
                            {
                                probe = after;
                                InitialSpotLog.Write($"   CH{channel} 对中后：质心 ({after.Value.CentroidX:0.#}, {after.Value.CentroidY:0.#})μm，" +
                                                      $"直径 {after.Value.GaussDiameter:0.#}μm，峰值 {after.Value.Peak:0.###}，" +
                                                      $"拟合度 {after.Value.FitPercent(profile):0.#}%");
                            }
                        }
                    }

                    if (!probe.Value.IsValid(profile, out var reason))
                    {
                        lastReason = reason;

                        // 记一下「最接近合格」的点，失败时能说明现场是什么情况
                        var score = probe.Value.HasData ? probe.Value.Peak : 0;
                        if (score > bestSeenScore)
                        {
                            bestSeenScore = score;
                            bestSeenProbe = probe.Value;
                            bestSeenX = x;
                            bestSeenY = y;
                            bestSeen = $"峰值 {probe.Value.Peak:0.##}、直径 {probe.Value.GaussDiameter:0.#}μm、" +
                                       $"拟合度 {probe.Value.FitPercent(profile):0.#}%";
                        }

                        continue;
                    }

                    // 有效点：收候选；够数后要「连续没有改善」才停，避免第一行勉强合格的点带偏
                    candidates.Add((probe.Value, x, y));

                    if (probe.Value.Score > bestScore * 1.05)
                    {
                        bestScore = probe.Value.Score;
                        noImprove = 0;
                    }
                    else
                    {
                        noImprove++;
                    }

                    if (candidates.Count >= enough && noImprove >= enough * 2)
                        break;
                }

                if (candidates.Count >= enough && noImprove >= enough * 2)
                    break;
            }

            if (candidates.Count == 0)
            {
                InitialSpotLog.Write($"   CH{channel} 第 {round + 1} 轮（X ±{rangeX:0.#}，Y ±{rangeY:0.#}）没找到有效光斑：" +
                                      $"{lastReason}" + (bestSeen.Length > 0 ? $"；最像光斑的点：{bestSeen}" : ""));

                // 网格稀疏时光斑可能“擦边而过”：围绕最像光斑的点做一次爬山（只看峰值），再验证
                if (bestSeenProbe is not null && bestSeenScore > 0)
                {
                    progress?.Report($"CH{channel} 沿最亮点爬坡（峰值 {bestSeenScore:0.##}）");

                    var climbed = await ClimbAsync(profile, io, bestSeenProbe.Value, bestSeenX, bestSeenY,
                        stepX, stepY, xAxis, yAxis, ct).ConfigureAwait(false);
                    tried += climbed.Points;

                    if (climbed.Probe.IsValid(profile, out var climbedReason))
                    {
                        InitialSpotLog.Write($"   CH{channel} 爬山命中：X={climbed.X:0.###} Y={climbed.Y:0.###}，" +
                                              $"峰值 {climbed.Probe.Peak:0.##}，直径 {climbed.Probe.GaussDiameter:0.#}μm");
                        return new ChannelProbeResult(channel, true, climbed.Probe, climbed.X, climbed.Y, tried, "");
                    }

                    if (climbed.Probe.HasData)
                    {
                        bestSeenProbe = climbed.Probe;
                        bestSeenX = climbed.X;
                        bestSeenY = climbed.Y;
                    }

                    if (climbedReason.Length > 0)
                        lastReason = climbedReason;
                }

                continue;
            }

            // 挑分数最高的候选，精扫收敛
            var seed = candidates.OrderByDescending(c => c.Probe.Score).First();
            progress?.Report($"CH{channel} 命中有效光斑（{candidates.Count} 个候选），开始精扫");

            var refined = await RefineAsync(profile, io, seed.Probe, seed.X, seed.Y, xAxis, yAxis, ct).ConfigureAwait(false);
            tried += refined.Points;

            InitialSpotLog.Write($"   CH{channel} 第 {round + 1} 轮找到（候选 {candidates.Count} 个，共试 {roundTried} 点），" +
                                  $"精扫到 X={refined.X:0.###} Y={refined.Y:0.###}");

            return new ChannelProbeResult(channel, true, refined.Probe, refined.X, refined.Y, tried, "");
        }

        var detail = lastReason + (bestSeen.Length > 0 ? $"；最像光斑的点：{bestSeen}" : "");
        return new ChannelProbeResult(channel, false, default, 0, 0, tried, detail);
    }

    /// <summary>
    /// 爬山：只按**原始峰值**找最亮点（不要求合格），步长每轮减半。
    /// 网格稀疏、尾通道离得远时，靠它把点带到峰附近，再验证是否有效。
    /// </summary>
    private static async Task<(SpotProbe Probe, double X, double Y, int Points)> ClimbAsync(
        InitialSpotProfile profile,
        IBeamSpotFindIo io,
        SpotProbe seed,
        double seedX,
        double seedY,
        double stepX,
        double stepY,
        string xAxis,
        string yAxis,
        CancellationToken ct)
    {
        var best = seed;
        var x = seedX;
        var y = seedY;
        var points = 0;
        var maxIterations = 12;

        for (var iter = 0; iter < maxIterations; iter++)
        {
            var improved = false;

            // ---------- X 方向：三点里谁亮就往谁走 ----------
            var xm = await MoveAndProbeAsync(profile, io, xAxis, x - stepX, ct).ConfigureAwait(false);
            var x0 = await MoveAndProbeAsync(profile, io, xAxis, x, ct).ConfigureAwait(false);
            var xp = await MoveAndProbeAsync(profile, io, xAxis, x + stepX, ct).ConfigureAwait(false);
            points += 3;

            var xCenter = x0?.Peak ?? double.MinValue;
            var xBest = x;
            var xPeak = xCenter;
            if (xm is not null && xm.Value.Peak > xPeak) { xBest = x - stepX; xPeak = xm.Value.Peak; }
            if (xp is not null && xp.Value.Peak > xPeak) { xBest = x + stepX; xPeak = xp.Value.Peak; }

            if (xm is not null && xm.Value.Peak > best.Peak) best = xm.Value;
            if (x0 is not null && x0.Value.Peak > best.Peak) best = x0.Value;
            if (xp is not null && xp.Value.Peak > best.Peak) best = xp.Value;

            if (xPeak > xCenter * 1.02)
            {
                x = xBest;
                improved = true;
            }
            else
            {
                stepX = Math.Max(1, stepX / 2);
            }

            await io.MoveAxisToAsync(xAxis, x, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);

            // ---------- Y 方向 ----------
            var ym = await MoveAndProbeAsync(profile, io, yAxis, y - stepY, ct).ConfigureAwait(false);
            var y0 = await MoveAndProbeAsync(profile, io, yAxis, y, ct).ConfigureAwait(false);
            var yp = await MoveAndProbeAsync(profile, io, yAxis, y + stepY, ct).ConfigureAwait(false);
            points += 3;

            var yCenter = y0?.Peak ?? double.MinValue;
            var yBest = y;
            var yPeak = yCenter;
            if (ym is not null && ym.Value.Peak > yPeak) { yBest = y - stepY; yPeak = ym.Value.Peak; }
            if (yp is not null && yp.Value.Peak > yPeak) { yBest = y + stepY; yPeak = yp.Value.Peak; }

            if (ym is not null && ym.Value.Peak > best.Peak) best = ym.Value;
            if (y0 is not null && y0.Value.Peak > best.Peak) best = y0.Value;
            if (yp is not null && yp.Value.Peak > best.Peak) best = yp.Value;

            if (yPeak > yCenter * 1.02)
            {
                y = yBest;
                improved = true;
            }
            else
            {
                stepY = Math.Max(1, stepY / 2);
            }

            await io.MoveAxisToAsync(yAxis, y, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);

            if (!improved && stepX <= 1.5 && stepY <= 1.5)
                break;
        }

        var finalProbe = await ReadProbeAsync(profile, io, ct).ConfigureAwait(false);
        points++;
        if (finalProbe is not null && finalProbe.Value.Peak > best.Peak)
            best = finalProbe.Value;

        return (best, x, y, points);
    }
    private static async Task<(SpotProbe Probe, double X, double Y, int Points)> RefineAsync(
        InitialSpotProfile profile,
        IBeamSpotFindIo io,
        SpotProbe seed,
        double seedX,
        double seedY,
        string xAxis,
        string yAxis,
        CancellationToken ct)
    {
        var iterations = Math.Clamp(profile.RefineIterations, 0, 5);
        var points = 0;

        var bestProbe = seed;
        var bestX = seedX;
        var bestY = seedY;

        if (iterations == 0)
            return (bestProbe, bestX, bestY, 0);

        var x = seedX;
        var y = seedY;

        // 初始步长就用粗扫步长，种子点离峰还远时这一轮也够得着
        var stepX = Math.Max(1, profile.XStep);
        var stepY = Math.Max(1, profile.YStep);

        for (var iter = 0; iter < iterations; iter++)
        {
            // ---------- X 方向三点 ----------
            var xm = await MoveAndProbeAsync(profile, io, xAxis, x - stepX, ct).ConfigureAwait(false);
            var x0 = await MoveAndProbeAsync(profile, io, xAxis, x, ct).ConfigureAwait(false);
            var xp = await MoveAndProbeAsync(profile, io, xAxis, x + stepX, ct).ConfigureAwait(false);
            points += 3;

            if (xm is not null && xm.Value.IsValid(profile, out _) && xm.Value.Score > bestProbe.Score)
            {
                bestProbe = xm.Value;
                bestX = x - stepX;
                bestY = y;
            }

            if (x0 is not null && x0.Value.IsValid(profile, out _) && x0.Value.Score > bestProbe.Score)
            {
                bestProbe = x0.Value;
                bestX = x;
                bestY = y;
            }

            if (xp is not null && xp.Value.IsValid(profile, out _) && xp.Value.Score > bestProbe.Score)
            {
                bestProbe = xp.Value;
                bestX = x + stepX;
                bestY = y;
            }

            if (xm?.IsValid(profile, out _) == true && x0?.IsValid(profile, out _) == true &&
                xp?.IsValid(profile, out _) == true)
            {
                var vertex = CouplingMath.PeakVertex3(
                    x - stepX, xm.Value.Score, x, x0.Value.Score, x + stepX, xp.Value.Score);
                if (!double.IsNaN(vertex))
                {
                    x = Math.Clamp(vertex, x - stepX, x + stepX);
                }
                else
                {
                    // 三点不成抛物线（常见于光斑边缘）：往分数高的方向走一步
                    if (xm.Value.Score >= x0.Value.Score && xm.Value.Score >= xp.Value.Score)
                        x -= stepX;
                    else if (xp.Value.Score > x0.Value.Score)
                        x += stepX;
                }
            }
            else if (xm?.IsValid(profile, out _) == true)
            {
                x -= stepX;
            }
            else if (xp?.IsValid(profile, out _) == true)
            {
                x += stepX;
            }

            // X 挪回新位置，Y 三点才是在正确 X 上采
            await io.MoveAxisToAsync(xAxis, x, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);

            // ---------- Y 方向三点 ----------
            var ym = await MoveAndProbeAsync(profile, io, yAxis, y - stepY, ct).ConfigureAwait(false);
            var y0 = await MoveAndProbeAsync(profile, io, yAxis, y, ct).ConfigureAwait(false);
            var yp = await MoveAndProbeAsync(profile, io, yAxis, y + stepY, ct).ConfigureAwait(false);
            points += 3;

            if (ym is not null && ym.Value.IsValid(profile, out _) && ym.Value.Score > bestProbe.Score)
            {
                bestProbe = ym.Value;
                bestX = x;
                bestY = y - stepY;
            }

            if (y0 is not null && y0.Value.IsValid(profile, out _) && y0.Value.Score > bestProbe.Score)
            {
                bestProbe = y0.Value;
                bestX = x;
                bestY = y;
            }

            if (yp is not null && yp.Value.IsValid(profile, out _) && yp.Value.Score > bestProbe.Score)
            {
                bestProbe = yp.Value;
                bestX = x;
                bestY = y + stepY;
            }

            if (ym?.IsValid(profile, out _) == true && y0?.IsValid(profile, out _) == true &&
                yp?.IsValid(profile, out _) == true)
            {
                var vertex = CouplingMath.PeakVertex3(
                    y - stepY, ym.Value.Score, y, y0.Value.Score, y + stepY, yp.Value.Score);
                if (!double.IsNaN(vertex))
                {
                    y = Math.Clamp(vertex, y - stepY, y + stepY);
                }
                else
                {
                    if (ym.Value.Score >= y0.Value.Score && ym.Value.Score >= yp.Value.Score)
                        y -= stepY;
                    else if (yp.Value.Score > y0.Value.Score)
                        y += stepY;
                }
            }
            else if (ym?.IsValid(profile, out _) == true)
            {
                y -= stepY;
            }
            else if (yp?.IsValid(profile, out _) == true)
            {
                y += stepY;
            }

            await io.MoveAxisToAsync(yAxis, y, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);

            stepX = Math.Max(0.5, stepX / 2.5);
            stepY = Math.Max(0.5, stepY / 2.5);
        }

        // 收尾：回到目前最好的坐标确认一次
        await io.MoveAxisToAsync(xAxis, bestX, profile.SpeedPps, ct).ConfigureAwait(false);
        await io.MoveAxisToAsync(yAxis, bestY, profile.SpeedPps, ct).ConfigureAwait(false);
        await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);

        var finalProbe = await ReadProbeAsync(profile, io, ct).ConfigureAwait(false);
        points++;

        if (finalProbe is not null && finalProbe.Value.IsValid(profile, out _))
            bestProbe = finalProbe.Value;

        return (bestProbe, bestX, bestY, points);
    }

    /// <summary>把轴移到 target 并读一个点。</summary>
    private static async Task<SpotProbe?> MoveAndProbeAsync(
        InitialSpotProfile profile, IBeamSpotFindIo io, string axis, double target, CancellationToken ct)
    {
        await io.MoveAxisToAsync(axis, target, profile.SpeedPps, ct).ConfigureAwait(false);
        await Task.Delay(Math.Clamp(profile.SettleMs, 0, 2000), ct).ConfigureAwait(false);
        return await ReadProbeAsync(profile, io, ct).ConfigureAwait(false);
    }

    /// <summary>读一次光斑（多次采样取中值）。</summary>
    private static async Task<SpotProbe?> ReadProbeAsync(
        InitialSpotProfile profile, IBeamSpotFindIo io, CancellationToken ct)
    {
        var samples = Math.Max(1, Math.Clamp(profile.Samples, 1, 10));
        var list = new List<SpotProbe>(samples);

        for (var i = 0; i < samples; i++)
        {
            ct.ThrowIfCancellationRequested();
            var spot = await io.ReadSpotAsync(ct).ConfigureAwait(false);
            if (spot is not null)
            {
                list.Add(new SpotProbe(spot.Value.CentroidX, spot.Value.CentroidY, spot.Value.WidthX, spot.Value.WidthY,
                    spot.Value.Peak, spot.Value.GaussDiameter, spot.Value.GaussFitPercent));
            }

            if (i < samples - 1)
                await Task.Delay(30, ct).ConfigureAwait(false);
        }

        if (list.Count == 0)
            return null;

        return new SpotProbe(
            CouplingMath.Median(list.Select(p => p.CentroidX)),
            CouplingMath.Median(list.Select(p => p.CentroidY)),
            CouplingMath.Median(list.Select(p => p.WidthX)),
            CouplingMath.Median(list.Select(p => p.WidthY)),
            CouplingMath.Median(list.Select(p => p.Peak)),
            CouplingMath.Median(list.Select(p => p.GaussDiameter)),
            CouplingMath.Median(list.Select(p => p.GaussFitPercent)));
    }

    /// <summary>真实硬件实现（复用找光斑那套 IO 约定）。</summary>
    private sealed class HardwareInitialSpotIo : IBeamSpotFindIo
    {
        private readonly InitialSpotProfile _profile;

        public HardwareInitialSpotIo(InitialSpotProfile profile) => _profile = profile;

        public async Task MoveAxisToAsync(string axisName, double target, double speedPps, CancellationToken ct)
        {
            var axis = BeamSpotRunner.FindAxis(axisName)
                       ?? MotionHub.Axes.FirstOrDefault(a =>
                           string.Equals(a.DisplayName, axisName, StringComparison.OrdinalIgnoreCase));

            if (axis is null)
                throw new InvalidOperationException($"轴「{axisName}」不在 Motor.ini 中");

            await WaitIdleAsync(axis.Key, ct).ConfigureAwait(false);
            await Task.Delay(30, ct).ConfigureAwait(false);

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
            var axis = BeamSpotRunner.FindAxis(axisName)
                       ?? MotionHub.Axes.FirstOrDefault(a =>
                           string.Equals(a.DisplayName, axisName, StringComparison.OrdinalIgnoreCase));
            if (axis is null)
                return null;

            var (ok, value) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
            return ok ? value : null;
        }

        public async Task<BeamSpotFindRunner.SpotSample?> ReadSpotAsync(CancellationToken ct)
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
            var gaussDia = Math.Max(px.Calculation.GaussianFitDiameter, py.Calculation.GaussianFitDiameter);
            var fit = Math.Min(px.Calculation.GaussianFitPercentage, py.Calculation.GaussianFitPercentage);

            return new BeamSpotFindRunner.SpotSample(px.Calculation.PeakPosition, py.Calculation.PeakPosition,
                widthX, widthY, peak, gaussDia, fit);
        }

        public Task<double?> ReadPowerAsync(string sensorName, CancellationToken ct)
            => Task.FromResult<double?>(null);

        public async Task SwitchChannelAsync(int channel, CancellationToken ct)
        {
            if (!_profile.UseOpticalSwitch || channel <= 0)
                return;

            await OpticalSwitch.OpticalSwitchHub.Service.SwitchChannelAsync(channel, ct).ConfigureAwait(false);
        }

        public async Task<bool> MoveToCouplingPositionAsync(string name, CancellationToken ct)
        {
            var position = CouplingHub.Find(name);
            if (position is null)
            {
                InitialSpotLog.Write($"   !!! 找不到初始光位置「{name}」（CouplingPositions.ini）");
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
                InitialSpotLog.Write($"   !!! 回初始光位置「{name}」失败：{result.Message}");

            return result.Success;
        }

        public Task<bool> SaveCouplingPositionAsync(string name, IReadOnlyList<string> axisKeys, CancellationToken ct)
            => Task.FromResult(false);   // 这个页面不改耦合位置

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
