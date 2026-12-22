using System.Diagnostics;
using AwgWpf.Motion;
using AwgWpf.Motor;
using AwgWpf.Sensor;

namespace AwgWpf.Coupling;

/// <summary>
/// 调平行的“几何类”做法：不扫 θ、不拟合，直接测出两面之间的高差，一次算出要转多少度。
/// <para>
/// 为什么给固定 FA / 移动 Lens 单独做这条路：两个面都是**抛光硬面**，接触是“边先碰”，没有胶层那种粘弹迟滞；
/// 只要在同一个恒力下量几个位置的 Z（或直接量间隙），高差就是倾斜本身，
/// 一次测量同时得到两个方向，比“扫角度 + 拟合极值”快一个数量级，也不依赖压力量程。
/// </para>
/// </summary>
public static partial class ParallelAlignRunner
{
    private const double RadToDeg = 57.29577951308232;

    private static bool IsThetaZAxis(AxisConfig axis)
    {
        var normalized = (axis.DisplayName + " " + axis.Key)
            .Replace(" ", "", StringComparison.Ordinal)
            .Replace("\t", "", StringComparison.Ordinal);
        return normalized.Contains("θZ", StringComparison.OrdinalIgnoreCase)
               || normalized.Contains("ThetaZ", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 由接触平面 z(x,y)=base+slopeX*x+slopeY*y 预测四个取点中最早接触的 Z。
    /// 本机 Z 向接触方向增大的坐标走，因此“面上最高点”对应数值最小的接触 Z。
    /// </summary>
    internal static double PredictHighestContactZ(double baseZ, double slopeX, double slopeY, double span)
        => baseZ - span * (Math.Abs(slopeX) + Math.Abs(slopeY));

    /// <summary>预测非接触悬停位：在最早接触点外侧再留出 gap（数值继续减小）。</summary>
    internal static double PredictHoverZ(double baseZ, double slopeX, double slopeY, double span, double gap)
        => PredictHighestContactZ(baseZ, slopeX, slopeY, span) - Math.Max(0, gap);

    /// <summary>四点法取点动作：在 (dx,dy) 处压到取点力，返回 Z；角度用于离线自测。</summary>
    public delegate Task<(bool Ok, double Z, string Error)> PlaneProbe(
        double dx, double dy, double angleX, double angleY, CancellationToken ct);

    /// <summary>间隙三点法取点动作：在 (dx,dy) 处读间隙。</summary>
    public delegate Task<(bool Ok, double Gap, string Error)> GapProbe(
        double dx, double dy, double angleX, double angleY, CancellationToken ct);

    // ==================================================================
    //  四点几何法
    // ==================================================================

    /// <summary>
    /// 四点几何法：Z 退开 → 移到 (X±d,0)、(0,Y±d) 四个点 → 各压到同一个很小的力 → 记 Z。
    /// 恒力下 Z(P) 就是接触面型：θX 方向高差 = Z(−d)−Z(+d)，θY 方向同理。
    /// 由此直接算出两根 θ 轴要转的角度，**一次测量同时修两个方向**，第 2 轮就是复核。
    /// </summary>
    public static async Task<ParallelAlignPlanResult> RunFourPointPlanAsync(
        ParallelAlignProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        PlaneProbe? pressAt = null)
    {
        var watch = Stopwatch.StartNew();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "（未命名调平方案）" : profile.Name;
        var outcomes = new List<ParallelAlignAxisOutcome>();
        var deadline = TimeSpan.FromSeconds(Math.Max(profile.TimeoutSeconds, 30));

        ParallelAlignPlanResult Fail4(string message)
        {
            ParallelAlignLog.Write($"!!! {message}");
            return new ParallelAlignPlanResult(false, message, outcomes.ToList(), 0, watch.ElapsedMilliseconds);
        }

        // ---------------- 参数 ----------------
        var d = profile.ProbeSpanUm;
        if (d < 20)
            return Fail4($"调平方案「{name}」的「取点间距」太小（{d:0}μm）：至少要 20μm，建议 ±(FA 长度的 30~40%)");
        if (profile.ProbeForce <= 0)
            return Fail4($"调平方案「{name}」的「取点力」必须大于 0（建议 1~5）");
        if (profile.ForceLimit > 0 && profile.ForceLimit <= profile.ProbeForce)
            return Fail4($"调平方案「{name}」力上限必须大于取点力，否则一碰就报超压");
        if (string.Equals(profile.TiltXAxisName?.Trim(), profile.TiltYAxisName?.Trim(),
                StringComparison.OrdinalIgnoreCase))
            return Fail4($"调平方案「{name}」的「X 方向修正轴」和「Y 方向修正轴」是同一根，无法分别修两个方向");

        var rounds = Math.Clamp(profile.Rounds, 2, 4);      // 最后一轮当复核，所以至少 2
        var tol = Math.Max(profile.TiltToleranceDeg, 0.001);
        var maxCorr = Math.Max(profile.MaxCorrectionDeg, 0.02);
        var signX = profile.TiltXReversed ? -1.0 : 1.0;
        var signY = profile.TiltYReversed ? -1.0 : 1.0;
        var calibrationKey = ParallelAlignCalibrationHub.KeyFor(profile);
        TiltMatrix matrix;
        string matrixSource;
        if (profile.HasCustomMatrix)
        {
            matrix = TiltMatrix.FromProfile(profile);
            matrixSource = "方案手填";
        }
        else if (profile.AutoCalibrateMatrix
                 && ParallelAlignCalibrationHub.TryGet(calibrationKey, out var savedMatrix)
                 && savedMatrix.Samples > 0)
        {
            matrix = savedMatrix;
            matrixSource = "自动标定";
        }
        else
        {
            matrix = TiltMatrix.Identity;
            matrixSource = "单位阵";
        }

        var zSpeed = Math.Max(profile.ApproachSpeed, 100);
        var pressSpeed = Math.Max(profile.PressSpeed, 20);
        var clearance = Math.Max(profile.Clearance, 100);
        var dwell = Math.Clamp(profile.DwellMs, 20, 2000);
        var maxTravel = Math.Max(clearance * 10, 2000);

        // ---------------- 轴 ----------------
        var zAxis = pressAt is null ? FindAxis(profile.ZAxisName) : null;
        var xAxis = pressAt is null ? FindAxis(profile.XAxisName) : null;
        var yAxis = pressAt is null ? FindAxis(profile.YAxisName) : null;
        var thetaForX = pressAt is null ? FindAxis(profile.TiltXAxisName) : null;
        var thetaForY = pressAt is null ? FindAxis(profile.TiltYAxisName) : null;
        var sensor = pressAt is null ? SensorHub.Find(profile.SensorName) : null;

        if (pressAt is null)
        {
            if (zAxis is null) return Fail4($"调平方案「{name}」的 Lens Z 轴「{profile.ZAxisName}」不在 Motor.ini 中");
            if (xAxis is null) return Fail4($"调平方案「{name}」的 Lens X 轴「{profile.XAxisName}」不在 Motor.ini 中");
            if (yAxis is null) return Fail4($"调平方案「{name}」的 Lens Y 轴「{profile.YAxisName}」不在 Motor.ini 中");
            if (zAxis.Kind != AxisKind.Linear || xAxis.Kind != AxisKind.Linear || yAxis.Kind != AxisKind.Linear)
                return Fail4($"调平方案「{name}」的平移轴类型不对：FA 固定、Lens 移动，X/Y/Z 必须选输入 XYZ 三根直线轴");
            if (thetaForX is null)
                return Fail4($"调平方案「{name}」的「沿 X 倾斜修正轴」「{profile.TiltXAxisName}」不在 Motor.ini 中");
            if (thetaForY is null)
                return Fail4($"调平方案「{name}」的「沿 Y 倾斜修正轴」「{profile.TiltYAxisName}」不在 Motor.ini 中");
            if (thetaForX.Kind != AxisKind.Rotary || IsThetaZAxis(thetaForX)
                || thetaForY.Kind != AxisKind.Rotary || IsThetaZAxis(thetaForY))
                return Fail4($"调平方案「{name}」的修正轴类型不对：必须选 Lens 的输入 θX/θY；输入 θZ 只做面内旋转，调平时保持不动");
            if (sensor is null) return Fail4($"调平方案「{name}」的压力传感器「{profile.SensorName}」不存在");
        }

        LogTiltAxisPreflight(thetaForX, tol, profile.ThetaSpeedPps);
        LogTiltAxisPreflight(thetaForY, tol, profile.ThetaSpeedPps);
        if (pressAt is null)
        {
            LogSpeedHint(xAxis, 2 * d, Math.Max(zSpeed, 500), "X 平移");
            LogSpeedHint(yAxis, 2 * d, Math.Max(zSpeed, 500), "Y 平移");
            LogSpeedHint(zAxis, clearance * 2, zSpeed, "Z 抬起");
        }

        ParallelAlignLog.Write($"=== 四点几何法开始：方案「{name}」，沿 X→「{profile.TiltXAxisName}」、沿 Y→「{profile.TiltYAxisName}」，" +
                               $"取点 ±{d:0}μm（跨度 {2 * d:0}μm），取点力 {profile.ProbeForce:0.###}，力上限 {profile.ForceLimit:0.###}，" +
                               $"{rounds} 轮，公差 {tol:0.####}°，2×2矩阵 {matrix.Describe()}（{matrixSource}） ===");

        // 起点角度（读出并记住，结束时报告）
        var angleX = 0.0;
        var angleY = 0.0;
        if (thetaForX is not null)
        {
            var (ok, v) = await MotionHub.Service.ReadPositionAsync(thetaForX.Key).ConfigureAwait(false);
            if (ok) angleX = v;
        }
        if (thetaForY is not null)
        {
            var (ok, v) = await MotionHub.Service.ReadPositionAsync(thetaForY.Key).ConfigureAwait(false);
            if (ok) angleY = v;
        }

        var angleBeforeX = angleX;
        var angleBeforeY = angleY;

        // 取点基准位置（整轮共用，避免逐点累加漂移）。
        // FA 固定、Lens 由输入 X/Y/Z 移动时，强烈建议在方案里把「取点中心」固定成绝对坐标：
        // 这样每次都在 Lens 同一块区域取点，换工件/重跑都可比，也不会被上一次耦合挪走。
        double planeBaseX = 0, planeBaseY = 0;
        if (xAxis is not null && yAxis is not null)
        {
            if (profile.HasProbeCenter)
            {
                planeBaseX = profile.ProbeCenterX;
                planeBaseY = profile.ProbeCenterY;
                ParallelAlignLog.Write($"   取点中心（固定）：{xAxis.DisplayName}={planeBaseX:0.###}，" +
                                       $"{yAxis.DisplayName}={planeBaseY:0.###}，四点 = 中心 ±{d:0}μm");
            }
            else
            {
                var (okX, bx) = await MotionHub.Service.ReadPositionAsync(xAxis.Key).ConfigureAwait(false);
                var (okY, by) = await MotionHub.Service.ReadPositionAsync(yAxis.Key).ConfigureAwait(false);
                if (!okX || !okY) return Fail4("读取 X/Y 起始坐标失败");
                planeBaseX = bx;
                planeBaseY = by;
                ParallelAlignLog.Write($"   取点中心（当前位置）：{xAxis.DisplayName}={planeBaseX:0.###}，" +
                                       $"{yAxis.DisplayName}={planeBaseY:0.###}，四点 = 中心 ±{d:0}μm" +
                                       "（想让每次都在 Lens 同一块区域取点，就在方案里填「取点中心X/Y」）");
            }
        }

        double? standbyZ = null;
        double? emptyLoad = null;
        double? predictedBaseZ = null;          // 首点/上一轮的平均接触 Z
        var predictedFromPlane = false;         // true=完整平面/修正后预测；false=仅首点高度
        var predictedSlopeZx = 0.0;             // 预测接触面 dZ/dX（斜面用）
        var predictedSlopeZy = 0.0;             // 预测接触面 dZ/dY
        var presses = 0;
        var lastStiffness = 0.0;      // 最近一次取点估到的系统刚度 kPa/μm（用于诊断分辨率）
        var probeForceTol = Math.Clamp(profile.ProbeForceTolerance, profile.ProbeForce * 0.02,
            Math.Max(profile.ProbeForce * 0.5, 0.05));

        async Task<(bool Ok, string Error)> UnloadLensAsync(double? targetZ, string reason)
        {
            if (zAxis is null)
                return (true, "");

            var target = targetZ;
            if (target is null)
            {
                var (okNow, zNow) = await MotionHub.Service.ReadPositionAsync(zAxis.Key).ConfigureAwait(false);
                if (!okNow)
                    return (false, "卸力前读取 Z 坐标失败");
                target = zNow - clearance;
            }

            // 数值减小是离开 FA 的方向。多轮转 θ 前宁可多退 clearance，
            // 也不允许带着接触力转 Lens，否则硬面会被拖擦或卡死。
            standbyZ = standbyZ is null ? target.Value : Math.Min(standbyZ.Value, target.Value);
            var mv = await MoveAxisPriorityAsync(zAxis.Key, target.Value, zSpeed, ct, reason).ConfigureAwait(false);
            if (!mv.Ok)
                return (false, mv.Error);
            await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(dwell / 4, 15, 80), ct).ConfigureAwait(false);

            // 已建立空载基线后，再读压力确认确实卸掉；还有残余力就继续沿离开方向退。
            if (emptyLoad is null)
                return (true, "");

            var residualLimit = Math.Max(profile.ProbeForce * 0.3, 0.5);
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var free = await ReadSensorMedianAsync(sensor!, 3, ct).ConfigureAwait(false);
                if (free is null)
                    return (false, "卸力校验读压力失败");
                if (free.Value - emptyLoad.Value < residualLimit)
                    return (true, "");

                var (okPos, pos) = await MotionHub.Service.ReadPositionAsync(zAxis.Key).ConfigureAwait(false);
                if (!okPos)
                    return (false, "残余接触力卸力前读取 Z 坐标失败");
                target = pos - clearance;
                var again = await MoveAxisPriorityAsync(zAxis.Key, target.Value, zSpeed, ct,
                        $"{reason}（仍有 {free.Value - emptyLoad.Value:0.###} 残余力，继续退开）")
                    .ConfigureAwait(false);
                if (!again.Ok)
                    return (false, again.Error);
                await WaitZStoppedAsync(zAxis.Key, ct).ConfigureAwait(false);
                standbyZ = Math.Min(standbyZ.Value, target.Value);
            }

            return (false, $"退开 5 次后仍有接触力（>{residualLimit:0.###}），已禁止转 θ；请检查 Z 轴方向和防吸附");
        }

        async Task<(bool Ok, double Z, string Error)> PressAtPointAsync(double dx, double dy)
        {
            if (pressAt is not null)
                return await pressAt(dx, dy, angleX, angleY, ct).ConfigureAwait(false);

            // ① 先把 Z 抬到固定预备位（同一高度起压，重复性好）
            if (standbyZ is null)
            {
                var (ok, z0) = await MotionHub.Service.ReadPositionAsync(zAxis!.Key).ConfigureAwait(false);
                if (!ok) return (false, 0, "读取 Z 坐标失败");
                standbyZ = z0 - clearance;
            }

            // ① 预测接触平面：首点之后/第二轮开始，直接快速到“预测最高接触点 + 悬停间隙”，
            //    避免每次从远端固定预备位一路大步搜索。若模型偏保守，仍会落在安全高度之上。
            var usePrediction = predictedBaseZ is not null;
            var firstPointTiltSpan = 2 * d * Math.Tan(Math.Max(profile.MaxCorrectionDeg, 0.02) / RadToDeg);
            var predictiveGap = predictedFromPlane
                ? Math.Max(profile.ProbeApproachGapUm, 50)
                : Math.Max(Math.Max(Math.Max(profile.ProbeApproachGapUm * 2, clearance), 180), firstPointTiltSpan + 100);
            // 接触坐标沿“数值增大”方向走：最高点 = 接触 Z 数值最小处；
            // 安全悬停必须在它的外侧，再减去间隙。不能用加号，否则预测会让 Z
            // 越过最高点向压紧方向移动，既失去非接触悬停也增加挤坏工件的风险。
            var predictedHoverZ = PredictHoverZ(
                predictedBaseZ ?? standbyZ.Value, predictedSlopeZx, predictedSlopeZy, d, predictiveGap);
            var fastZ = usePrediction ? predictedHoverZ : standbyZ.Value;
            var ret = await MoveAxisPriorityAsync(zAxis!.Key, fastZ, zSpeed, ct,
                    usePrediction ? "Z 快速到预测悬停位" : "Z 退回预备位")
                .ConfigureAwait(false);
            if (!ret.Ok) return (false, 0, ret.Error);
            await WaitZStoppedAsync(zAxis!.Key, ct).ConfigureAwait(false);

            // ② 移到取点位置（绝对坐标 = 基准 + 偏移）
            var xr = await MoveAxisPriorityAsync(xAxis!.Key, planeBaseX + dx, Math.Max(zSpeed, 500), ct, "X 移到取点")
                .ConfigureAwait(false);
            if (!xr.Ok) return (false, 0, xr.Error);
            var yr = await MoveAxisPriorityAsync(yAxis!.Key, planeBaseY + dy, Math.Max(zSpeed, 500), ct, "Y 移到取点")
                .ConfigureAwait(false);
            if (!yr.Ok) return (false, 0, yr.Error);

            // ③ 空载
            var free = await ReadSensorMedianAsync(sensor!, 3, ct).ConfigureAwait(false);
            if (free is null) return (false, 0, "读压力失败（取点前）");
            emptyLoad ??= free.Value;
            var baseline = emptyLoad.Value;

            // 防误触兜底：如果预测偏高导致快速段已经碰到工件，立即退回固定预备位，
            // 放弃本轮预测，回到传统的大步搜索。
            if (usePrediction && free.Value - baseline >= Math.Max(profile.ProbeForce * 0.3, 0.5))
            {
                ParallelAlignLog.Write($"      预测悬停位偏高（空载已升到 {free.Value - baseline:0.###}）→ 退回固定预备位，改用安全搜索");
                var back = await MoveAxisPriorityAsync(zAxis!.Key, standbyZ.Value, zSpeed, ct, "Z 退回固定预备位")
                    .ConfigureAwait(false);
                if (!back.Ok) return (false, 0, back.Error);
                await WaitZStoppedAsync(zAxis!.Key, ct).ConfigureAwait(false);
                usePrediction = false;
                free = await ReadSensorMedianAsync(sensor!, 3, ct).ConfigureAwait(false);
                if (free is null) return (false, 0, "读压力失败（预测退避后）");
            }

            ParallelAlignLog.Write($"      取点前空载读数 {free.Value:0.###}（本方案基线 {baseline:0.###}）—— " +
                                   $"确认 Lens 此刻确实离开了 FA（读数应回到 ~基线上）");

            // ④ 压到取点力 —— 两段式：大步接近 → 牛顿/二分收敛到力带内
            //    为什么不能“一碰到就停”：硬面 + 软测力链，第一步（退开距离/4）就能把力顶到
            //    好几倍，Z 就被这个步长量化了（现场 18:40 的日志：四个点全是 75μm 的整数倍，
            //    转 2° 后高差一点没变 → 完全测不出来）。必须再用小步收敛到力带中间。
            var force = profile.ProbeForce;
            var limit = profile.ForceLimit > 0 ? profile.ForceLimit : double.PositiveInfinity;
            var approachLimit = limit > 1e5 ? double.PositiveInfinity : limit;
            var approachStep = usePrediction
                ? Math.Clamp(profile.ProbeApproachStepUm, 1, 20)
                : Math.Clamp(Math.Min(profile.Clearance / 4, approachLimit * 0.5), 5, 100);
            // 预测把 Z 送到非接触悬停位后，剩余段一定用“细压速度”接近；
            // 不能因为快进速度高就把它放大，硬面一次冲过只差几微米。
            var searchSpeed = usePrediction ? Math.Min(pressSpeed, zSpeed) : zSpeed;
            var searchSettle = usePrediction
                ? Math.Clamp(dwell / 4, 15, 60)
                : Math.Clamp(dwell / 2, 15, 300);

            var conv = await ConvergeProbeAsync(
                    async (size, speed, c) =>
                    {
                        for (var attempt = 0; attempt < 5; attempt++)
                        {
                            var mv = await MotionHub.Service.MoveRelativeAsync(zAxis!.Key, size, speed, c,
                                blockOnLimit: true, invertDirection: false).ConfigureAwait(false);
                            if (mv.Success)
                                return (true, "");
                            if (!mv.Message.Contains("运动中", StringComparison.Ordinal))
                                return (false, $"Z 压入失败：{mv.Message}");
                            await WaitZStoppedAsync(zAxis!.Key, c).ConfigureAwait(false);
                        }

                        return (false, "Z 压入失败：轴一直处于运动状态");
                    },
                    RelativeForceReader(c => ReadSensorMedianAsync(sensor!, 3, c), baseline),
                    free.Value - baseline, force, limit, probeForceTol, approachStep,
                    searchSpeed, pressSpeed, searchSettle, maxTravel, ct)
                .ConfigureAwait(false);

            lastStiffness = conv.Stiffness;

            if (!conv.Ok)
            {
                DumpProbeTrace(conv.Trace);
                return (false, 0, conv.Error);
            }

            if (!conv.Converged)
            {
                if (Math.Abs(conv.Delta - force) > Math.Max(probeForceTol * 2, force * 0.15))
                {
                    DumpProbeTrace(conv.Trace);
                    return (false, 0, $"取点力没收敛：读数增量 {conv.Delta:0.###}，目标 {force:0.###}±{probeForceTol:0.###}" +
                                      $"（步数 {conv.Moves}）。把「细压速度」降到 200~300，或把「取点力」往上一点再试");
                }
                ParallelAlignLog.Write($"   注意：取点力落在 {conv.Delta:0.###}（目标 {force:0.###}±{probeForceTol:0.###}）边缘，" +
                                       $"按现状取 Z（步数 {conv.Moves}）");
            }

            await WaitZStoppedAsync(zAxis!.Key, ct).ConfigureAwait(false);
            await Task.Delay(dwell, ct).ConfigureAwait(false);

            var (okZ, z) = await MotionHub.Service.ReadPositionAsync(zAxis!.Key).ConfigureAwait(false);
            if (!okZ) return (false, 0, "读取 Z 坐标失败");

            presses++;
            ParallelAlignLog.Write($"      取点力达成：绝对读数 {baseline + conv.Delta:0.###}（增量 {conv.Delta:0.###}，" +
                                   $"目标 {force:0.###}±{probeForceTol:0.###}），" +
                                   $"步数 {conv.Moves}（末步 {conv.LastStep:0.###}μm），" +
                                   $"系统刚度 k≈{conv.Stiffness:0.####}kPa/{zAxis.UnitText}");
            return (true, z, "");
        }

        try
        {
            var firstAbsX = double.NaN;
            var firstAbsY = double.NaN;
            var finalAbsX = double.NaN;
            var finalAbsY = double.NaN;
            var finalDiffX = 0.0;
            var finalDiffY = 0.0;
            var firstDiffX = 0.0;
            var firstDiffY = 0.0;
            var prevAbsX = double.NaN;
            var prevAbsY = double.NaN;
            double? prevTiltX = null;
            double? prevTiltY = null;
            var lastCorrX = 0.0;
            var lastCorrY = 0.0;
            var lastCorrectionHadSignFlip = false;
            var flippedX = false;
            var flippedY = false;
            var tiltResolution = double.NaN;   // 这套机构测到的倾斜分辨率（度），用于判定“能到多少”

            for (var round = 1; round <= rounds; round++)
            {
                ct.ThrowIfCancellationRequested();
                if (MotionHub.IsEmergencyStop)
                    return Fail4("软件急停已生效，请先「急停复位」");
                if (watch.Elapsed > deadline)
                    return Fail4($"调平超过 {profile.TimeoutSeconds:0.#} 秒仍未完成");

                progress?.Report($"四点法 第{round}/{rounds} 轮：取 4 点");

                // ---- 取 4 个点 ----
                // 预测只使用“本轮、当前姿态下已经测到的接触点”，不把转 θ 前的平面外推到转后。
                // 这样旋转中心偏置或矩阵误差不会把快速段送进工件。
                predictedBaseZ = null;
                predictedSlopeZx = 0;
                predictedSlopeZy = 0;
                predictedFromPlane = false;
                var offsets = new (double Dx, double Dy, string Label, int Plus) []
                {
                    (d, 0, "X+", 1),
                    (-d, 0, "X−", 0),
                    (0, d, "Y+", 1),
                    (0, -d, "Y−", 0)
                };
                var zs = new double[4];
                var failed = "";
                for (var i = 0; i < offsets.Length; i++)
                {
                    var (okPress, z, err) = await PressAtPointAsync(offsets[i].Dx, offsets[i].Dy).ConfigureAwait(false);
                    if (!okPress)
                    {
                        failed = err;
                        break;
                    }

                    zs[i] = z;
                    if (i == 0)
                    {
                        // 同轮后续点已经有第一个接触高度参考，可提前进入“悬停+轻触”模式。
                        predictedBaseZ = z;
                        predictedSlopeZx = 0;
                        predictedSlopeZy = 0;
                        predictedFromPlane = false;
                    }
                    else if (i == 1)
                    {
                        // X+、X− 已能确定 X 斜率；Y 方向暂按 0，继续留较大安全间隙。
                        predictedBaseZ = (zs[0] + zs[1]) / 2;
                        predictedSlopeZx = (zs[0] - zs[1]) / (2 * d);
                        predictedSlopeZy = 0;
                        predictedFromPlane = false;
                    }
                    else if (i == 2)
                    {
                        // X± 给出中心高度，再加 Y+ 一点即可定出本轮当前姿态下的预测平面。
                        var center = (zs[0] + zs[1]) / 2;
                        predictedBaseZ = center;
                        predictedSlopeZx = (zs[0] - zs[1]) / (2 * d);
                        predictedSlopeZy = (zs[2] - center) / d;
                        predictedFromPlane = true;
                    }
                    ParallelAlignLog.Write($"   点 {i + 1}/4（{offsets[i].Label}，{offsets[i].Dx:+0;-0;0},{offsets[i].Dy:+0;-0;0}μm）：Z={z:0.###}");
                }

                if (failed.Length > 0)
                {
                    var unload = await UnloadLensAsync(null, "取点失败后 Z 卸力").ConfigureAwait(false);
                    return Fail4($"第 {round} 轮取点失败：{failed}" +
                                 (unload.Ok ? "" : $"；卸力也失败：{unload.Error}"));
                }

                // 恒力下 Z 越小 = 该处面越高（先碰到）→ 高差 = Z(−d) − Z(+d)
                var diffX = zs[1] - zs[0];
                var diffY = zs[3] - zs[2];
                var tiltX = Math.Atan(diffX / (2 * d)) * RadToDeg;
                var tiltY = Math.Atan(diffY / (2 * d)) * RadToDeg;
                var absX = Math.Abs(tiltX);
                var absY = Math.Abs(tiltY);

                var za = (zs[0] + zs[1] + zs[2] + zs[3]) / 4;

                // 这套机构在此参数下能做到多细：Z 的分辨率 ≈ 力公差 / 系统刚度。
                // 力的量化（现场 0.5kPa）+ 取的力带宽（±forceTol）直接决定 Z 的分辨率，
                // 再除以跨度就是“倾斜分辨率”。达不到公差时要**明说**，不要让操作员以为还能再准。
                var zResolution = lastStiffness > 1e-4 ? probeForceTol / lastStiffness : double.NaN;
                tiltResolution = double.IsNaN(zResolution)
                    ? double.NaN
                    : Math.Atan(zResolution / (2 * d)) * RadToDeg;
                if (!double.IsNaN(tiltResolution))
                {
                    ParallelAlignLog.Write($"      机构分辨率：k≈{lastStiffness:0.####}kPa/{zAxis?.UnitText ?? "μm"}，" +
                                           $"力带 ±{probeForceTol:0.###} ⇒ Z 分辨率 ≈{zResolution:0.##}μm ⇒ 倾斜 ≈{tiltResolution:0.####}°");
                    if (tiltResolution > tol)
                        ParallelAlignLog.Write($"   注意：这套机构在这个参数下只能分辨到 ≈{tiltResolution:0.####}°，比公差 {tol:0.####}° 粗。" +
                                               "想更准：① 加大「取点间距」 ② 提高「取点力」（软测力链下斜率更大）" +
                                               " ③ 收紧「取点力公差」 ④ 换「压力峰」判据（它不受 Z 分辨率限制）");
                }

                // 十字四点的“面型残差”：真正平的面对称四点应该共面，即 (X+ + X−)/2 = (Y+ + Y−)/2。
                // 差得多 ⇒ 两个面不是平的（或有异物），或者夹持/工件在 X、Y 两个方向上被压出不同的扭曲。
                // 这项不影响“倾斜角”的计算，但说明四点法的前提被破坏了。
                var twist = (zs[0] + zs[1]) / 2 - (zs[2] + zs[3]) / 2;

                ParallelAlignLog.Write($"   第 {round}/{rounds} 轮：沿 X 高差 {Signed(diffX)}μm/{2 * d:0}μm → 倾斜 {tiltX:0.####}°；" +
                                       $"沿 Y 高差 {Signed(diffY)}μm → 倾斜 {tiltY:0.####}°（Z 均值 {za:0.###}，面型残差 {Signed(twist)}μm）");

                if (Math.Abs(twist) > Math.Max(5.0, 2 * d * Math.Tan(tol / RadToDeg)))
                    ParallelAlignLog.Write($"   注意：四点不在同一平面上（残差 {Math.Abs(twist):0.###}μm，正常应 ≈0）—— " +
                                           "可能①端面有胶点/异物 ②夹持（夹爪/真空）把工件压变形 ③某点已跑出 Lens 或 FA 范围。" +
                                           "这一轮的倾斜角仍按两点差分算，但可信度下降，建议先清面/检查夹持");

                if (double.IsNaN(firstAbsX))
                {
                    firstAbsX = absX;
                    firstAbsY = absY;
                    firstDiffX = diffX;
                    firstDiffY = diffY;
                }

                finalAbsX = absX;
                finalAbsY = absY;
                finalDiffX = diffX;
                finalDiffY = diffY;

                // 上一轮修完反而变大 → 符号/映射反了，自动翻转（每根轴只翻一次）
                var willFlipX = !double.IsNaN(prevAbsX) && absX > prevAbsX * 1.15 + tol && !flippedX;
                var willFlipY = !double.IsNaN(prevAbsY) && absY > prevAbsY * 1.15 + tol && !flippedY;

                // 2×2 在线标定：用“上轮实际转过的 θ”与“本轮测得的倾斜变化”做逆 Broyden 更新。
                // 只有方向正常、没有触发符号翻转且响应足够大时才更新，避免把噪声/错误方向学进矩阵。
                if (profile.AutoCalibrateMatrix && !profile.HasCustomMatrix
                    && prevTiltX is not null && prevTiltY is not null
                    && !lastCorrectionHadSignFlip && !willFlipX && !willFlipY)
                {
                    var dX = prevTiltX.Value - tiltX;
                    var dY = prevTiltY.Value - tiltY;
                    var denom = dX * dX + dY * dY;
                    if (denom > Math.Max(tol * tol * 4, 4e-6)
                        && (Math.Abs(lastCorrX) + Math.Abs(lastCorrY)) > 0.002)
                    {
                        var jdX = matrix.XX * dX + matrix.XY * dY;
                        var jdY = matrix.YX * dX + matrix.YY * dY;
                        var ax = (lastCorrX - jdX) / denom;
                        var ay = (lastCorrY - jdY) / denom;
                        var next = new TiltMatrix(
                            Math.Clamp(matrix.XX + ax * dX, -3, 3),
                            Math.Clamp(matrix.XY + ax * dY, -3, 3),
                            Math.Clamp(matrix.YX + ay * dX, -3, 3),
                            Math.Clamp(matrix.YY + ay * dY, -3, 3),
                            matrix.Samples + 1);
                        if (Math.Abs(next.Determinant) > 0.05)
                        {
                            matrix = next;
                            ParallelAlignCalibrationHub.Save(calibrationKey, matrix);
                            ParallelAlignLog.Write($"   2×2在线标定更新：{matrix.Describe()}（样本 +1，已保存 {ParallelAlignCalibrationHub.ConfigPath}）");
                        }
                    }
                }

                if (willFlipX)
                {
                    signX = -signX;
                    flippedX = true;
                    ParallelAlignLog.Write($"   注意：沿 X 修完反而变大（{prevAbsX:0.####}° → {absX:0.####}°）→ 修正方向反了，" +
                                           $"已自动翻转；建议把方案里的「X方向反向」{(signX > 0 ? "取消勾选" : "勾上")}");
                }

                if (willFlipY)
                {
                    signY = -signY;
                    flippedY = true;
                    ParallelAlignLog.Write($"   注意：沿 Y 修完反而变大（{prevAbsY:0.####}° → {absY:0.####}°）→ 修正方向反了，" +
                                           $"已自动翻转；建议把方案里的「Y方向反向」{(signY > 0 ? "取消勾选" : "勾上")}");
                }

                prevAbsX = absX;
                prevAbsY = absY;

                if (absX <= tol && absY <= tol)
                {
                    ParallelAlignLog.Write($"   两个方向都在公差 {tol:0.####}° 内" +
                                           $"（≈{Math.Tan(tol / RadToDeg) * 2 * d:0.##}μm/{2 * d:0}μm），完成");
                    var unload = await UnloadLensAsync(zs.Min() - clearance, "调平完成前 Z 卸力").ConfigureAwait(false);
                    if (!unload.Ok) return Fail4($"调平完成但 Lens 卸力失败：{unload.Error}");
                    break;
                }

                if (round == rounds)
                {
                    ParallelAlignLog.Write($"   已是最后一轮，不再修正（本轮作为复核结果）");
                    var unload = await UnloadLensAsync(zs.Min() - clearance, "复核结束后 Z 卸力").ConfigureAwait(false);
                    if (!unload.Ok) return Fail4($"复核结束但 Lens 卸力失败：{unload.Error}");
                    break;
                }

                // ---- 修正：2×2 矩阵把两个倾斜耦合映射到两根 θ 轴 ----
                var mappedX = matrix.XX * tiltX + matrix.XY * tiltY;
                var mappedY = matrix.YX * tiltX + matrix.YY * tiltY;
                var corrX = Math.Clamp(signX * mappedX, -maxCorr, maxCorr);
                var corrY = Math.Clamp(signY * mappedY, -maxCorr, maxCorr);

                // 两根 θ 转完后，四个取点范围内的最高角可能再向 FA 移动。
                // 按“本轮实测最高接触点 + 本次转角可能造成的高差变化 + clearance”退到外侧，
                // 并读压力确认卸力后才允许转 θ。
                var rotationLift = d * (Math.Tan(Math.Abs(corrX) / RadToDeg)
                                        + Math.Tan(Math.Abs(corrY) / RadToDeg));
                var safeRotationZ = zs.Min() - clearance - rotationLift;
                var unloaded = await UnloadLensAsync(safeRotationZ, "转 θ 前 Z 安全卸力").ConfigureAwait(false);
                if (!unloaded.Ok) return Fail4($"转 θ 前无法安全卸力：{unloaded.Error}");

                var (okX, errX) = await ApplyThetaAsync(thetaForX, angleX, corrX, profile.ThetaSpeedPps, ct)
                    .ConfigureAwait(false);
                if (!okX) return Fail4($"沿 X 修正失败：{errX}");
                angleX += corrX;

                var (okY, errY) = await ApplyThetaAsync(thetaForY, angleY, corrY, profile.ThetaSpeedPps, ct)
                    .ConfigureAwait(false);
                if (!okY) return Fail4($"沿 Y 修正失败：{errY}");
                angleY += corrY;

                ParallelAlignLog.Write($"   修正：沿 X 转 {corrX:+0.####;-0.####}°（θ={angleX:0.####}），" +
                                       $"沿 Y 转 {corrY:+0.####;-0.####}°（θ={angleY:0.####}），矩阵 {matrix.Describe()}");
                progress?.Report($"四点法：已修正 X {corrX:+0.###;-0.###}° / Y {corrY:+0.###;-0.###}°");

                // 旋转中心偏置、θ 轴非线性与矩阵误差都会让“转后接触平面”偏离刚算出的
                // 线性外推。下一轮先在本轮已验证的安全预备位重新取得第 1 个接触点，
                // 再用本轮实测点逐点修正预测，绝不把旧平面的外推直接用于快速下压。
                predictedBaseZ = null;
                predictedSlopeZx = 0;
                predictedSlopeZy = 0;
                predictedFromPlane = false;
                prevTiltX = tiltX;
                prevTiltY = tiltY;
                lastCorrX = corrX;
                lastCorrY = corrY;
                lastCorrectionHadSignFlip = willFlipX || willFlipY;
            }

            // ---- 收尾：X/Y 回基准位置 ----
            if (xAxis is not null && yAxis is not null)
            {
                await MoveAxisPriorityAsync(xAxis.Key, planeBaseX, Math.Max(zSpeed, 500), ct, "X 回位").ConfigureAwait(false);
                await MoveAxisPriorityAsync(yAxis.Key, planeBaseY, Math.Max(zSpeed, 500), ct, "Y 回位").ConfigureAwait(false);
            }

            // 判定“够不够平”：公差与该机构的分辨率取大者。
            // 如果已经到机构的物理分辨率极限，就不能说“未达到预期改善”——那是参数/硬件限制，不是方法失败。
            var effectiveTolX = Math.Max(tol, double.IsNaN(tiltResolution) ? 0 : tiltResolution);
            var effectiveTolY = effectiveTolX;
            var improvedX = finalAbsX <= effectiveTolX * 1.5 || finalAbsX < firstAbsX * 0.9;
            var improvedY = finalAbsY <= effectiveTolY * 1.5 || finalAbsY < firstAbsY * 0.9;
            var ok = improvedX && improvedY;

            var atLimitX = finalAbsX <= effectiveTolX * 1.5 && effectiveTolX > tol * 1.05;
            var atLimitY = finalAbsY <= effectiveTolY * 1.5 && effectiveTolY > tol * 1.05;

            outcomes.Add(new ParallelAlignAxisOutcome(
                string.IsNullOrWhiteSpace(profile.TiltXAxisName) ? "X方向修正轴" : profile.TiltXAxisName,
                improvedX, angleBeforeX, angleX, firstAbsX, finalAbsX,
                $"沿 X 倾斜 {firstAbsX:0.####}°→{finalAbsX:0.####}°（高差 {Signed(firstDiffX)}→{Signed(finalDiffX)}μm/{2 * d:0}μm" +
                (atLimitX ? $"，已到分辨率极限 ≈{effectiveTolX:0.####}°" : "") + "）"));

            outcomes.Add(new ParallelAlignAxisOutcome(
                string.IsNullOrWhiteSpace(profile.TiltYAxisName) ? "Y方向修正轴" : profile.TiltYAxisName,
                improvedY, angleBeforeY, angleY, firstAbsY, finalAbsY,
                $"沿 Y 倾斜 {firstAbsY:0.####}°→{finalAbsY:0.####}°（高差 {Signed(firstDiffY)}→{Signed(finalDiffY)}μm/{2 * d:0}μm" +
                (atLimitY ? $"，已到分辨率极限 ≈{effectiveTolY:0.####}°" : "") + "）"));

            var elapsed = watch.ElapsedMilliseconds;
            var limitNote = double.IsNaN(tiltResolution) || tiltResolution <= tol
                ? ""
                : $"（本机构分辨率 ≈{tiltResolution:0.####}°，比公差粗，只能做到这一步）";
            var text = $"四点几何「{name}」" + (ok ? "完成" : "结束（未达到预期改善）") +
                       $"：沿 X {firstAbsX:0.####}°→{finalAbsX:0.####}°、沿 Y {firstAbsY:0.####}°→{finalAbsY:0.####}°" +
                       limitNote + $"，共压 {presses} 次，{elapsed} ms";
            ParallelAlignLog.Write($"=== {text} ===");

            return new ParallelAlignPlanResult(ok, text, outcomes, rounds, elapsed);
        }
        catch (OperationCanceledException)
        {
            ParallelAlignLog.Write($"=== 四点几何法已取消（{watch.ElapsedMilliseconds} ms） ===");
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(false);
            return new ParallelAlignPlanResult(false, "四点几何法已取消", outcomes, rounds, watch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            ParallelAlignLog.Write($"=== 四点几何法异常：{ex.GetType().Name} - {ex.Message} ===");
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(false);
            return new ParallelAlignPlanResult(false, $"四点几何法异常：{ex.GetType().Name} - {ex.Message}",
                outcomes, rounds, watch.ElapsedMilliseconds);
        }
    }

    // ==================================================================
    //  间隙三点法（非接触）
    // ==================================================================

    /// <summary>
    /// 间隙三点法：在 (0,0)、(d,0)、(0,d) 三个位置读间隙，三点定一个平面，
    /// 高差直接换算成两个方向的倾斜。**不压、不碰、不怕蠕变**，几秒就能出结果。
    /// 需要传感器能读到 FA 端面与棱镜面之间的间隙（位移/电容/光谱位移都行）。
    /// </summary>
    public static async Task<ParallelAlignPlanResult> RunGapThreePointPlanAsync(
        ParallelAlignProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        GapProbe? readGapAt = null)
    {
        var watch = Stopwatch.StartNew();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "（未命名调平方案）" : profile.Name;
        var outcomes = new List<ParallelAlignAxisOutcome>();
        var deadline = TimeSpan.FromSeconds(Math.Max(profile.TimeoutSeconds, 30));

        ParallelAlignPlanResult Fail5(string message)
        {
            ParallelAlignLog.Write($"!!! {message}");
            return new ParallelAlignPlanResult(false, message, outcomes.ToList(), 0, watch.ElapsedMilliseconds);
        }

        var d = profile.ProbeSpanUm;
        if (d < 20)
            return Fail5($"调平方案「{name}」的「取点间距」太小（{d:0}μm）：至少要 20μm");
        if (string.Equals(profile.TiltXAxisName?.Trim(), profile.TiltYAxisName?.Trim(),
                StringComparison.OrdinalIgnoreCase))
            return Fail5($"调平方案「{name}」的「X 方向修正轴」和「Y 方向修正轴」是同一根");

        var rounds = Math.Clamp(profile.Rounds, 2, 4);
        var tol = Math.Max(profile.TiltToleranceDeg, 0.001);
        var maxCorr = Math.Max(profile.MaxCorrectionDeg, 0.02);
        var signX = profile.TiltXReversed ? -1.0 : 1.0;
        var signY = profile.TiltYReversed ? -1.0 : 1.0;
        var samples = Math.Clamp(profile.GapSamples, 1, 9);
        var dwell = Math.Clamp(profile.DwellMs, 20, 2000);
        var xySpeed = Math.Max(profile.ApproachSpeed, 500);

        var xAxis = readGapAt is null ? FindAxis(profile.XAxisName) : null;
        var yAxis = readGapAt is null ? FindAxis(profile.YAxisName) : null;
        var thetaForX = readGapAt is null ? FindAxis(profile.TiltXAxisName) : null;
        var thetaForY = readGapAt is null ? FindAxis(profile.TiltYAxisName) : null;
        var gapSensor = readGapAt is null ? SensorHub.Find(profile.GapSensorName) : null;

        if (readGapAt is null)
        {
            if (xAxis is null) return Fail5($"调平方案「{name}」的 X 轴「{profile.XAxisName}」不在 Motor.ini 中");
            if (yAxis is null) return Fail5($"调平方案「{name}」的 Y 轴「{profile.YAxisName}」不在 Motor.ini 中");
            if (thetaForX is null)
                return Fail5($"调平方案「{name}」的「X 方向修正轴」「{profile.TiltXAxisName}」不在 Motor.ini 中");
            if (thetaForY is null)
                return Fail5($"调平方案「{name}」的「Y 方向修正轴」「{profile.TiltYAxisName}」不在 Motor.ini 中");
            if (gapSensor is null)
                return Fail5($"调平方案「{name}」的间隙传感器「{profile.GapSensorName}」不存在" +
                             "（这个做法必须有一个能量 FA 端面到棱镜面间隙的传感器）");
        }

        LogTiltAxisPreflight(thetaForX, tol, profile.ThetaSpeedPps);
        LogTiltAxisPreflight(thetaForY, tol, profile.ThetaSpeedPps);

        ParallelAlignLog.Write($"=== 间隙三点法（非接触）开始：方案「{name}」，沿 X→「{profile.TiltXAxisName}」、" +
                               $"沿 Y→「{profile.TiltYAxisName}」，取点 ±{d:0}μm，{rounds} 轮，公差 {tol:0.####}° ===");

        var angleX = 0.0;
        var angleY = 0.0;
        if (thetaForX is not null)
        {
            var (ok, v) = await MotionHub.Service.ReadPositionAsync(thetaForX.Key).ConfigureAwait(false);
            if (ok) angleX = v;
        }
        if (thetaForY is not null)
        {
            var (ok, v) = await MotionHub.Service.ReadPositionAsync(thetaForY.Key).ConfigureAwait(false);
            if (ok) angleY = v;
        }

        var angleBeforeX = angleX;
        var angleBeforeY = angleY;

        double baseX = 0, baseY = 0;
        if (xAxis is not null && yAxis is not null)
        {
            var (okX, bx) = await MotionHub.Service.ReadPositionAsync(xAxis.Key).ConfigureAwait(false);
            var (okY, by) = await MotionHub.Service.ReadPositionAsync(yAxis.Key).ConfigureAwait(false);
            if (!okX || !okY) return Fail5("读取 X/Y 起始坐标失败");
            baseX = bx;
            baseY = by;
        }

        // 先确保 Z 抬开（避免带着压力去移 X/Y）
        if (!string.IsNullOrWhiteSpace(profile.ZAxisName) && readGapAt is null)
        {
            var zAxis = FindAxis(profile.ZAxisName);
            if (zAxis is not null)
            {
                var (okZ, z) = await MotionHub.Service.ReadPositionAsync(zAxis.Key).ConfigureAwait(false);
                if (okZ)
                {
                    var mv = await MoveAxisPriorityAsync(zAxis.Key, z - Math.Max(profile.Clearance, 100),
                        Math.Max(profile.ApproachSpeed, 100), ct, "Z 先抬开").ConfigureAwait(false);
                    if (!mv.Ok) ParallelAlignLog.Write($"   注意：Z 先抬开失败（继续，间隙测量不接触）：{mv.Error}");
                }
            }
        }

        async Task<(bool Ok, double Gap, string Error)> ReadGapAtAsync(double dx, double dy)
        {
            if (readGapAt is not null)
                return await readGapAt(dx, dy, angleX, angleY, ct).ConfigureAwait(false);

            var xr = await MoveAxisPriorityAsync(xAxis!.Key, baseX + dx, xySpeed, ct, "X 移到取点").ConfigureAwait(false);
            if (!xr.Ok) return (false, 0, xr.Error);
            var yr = await MoveAxisPriorityAsync(yAxis!.Key, baseY + dy, xySpeed, ct, "Y 移到取点").ConfigureAwait(false);
            if (!yr.Ok) return (false, 0, yr.Error);

            await Task.Delay(dwell, ct).ConfigureAwait(false);
            var g = await ReadSensorMedianAsync(gapSensor!, samples, ct).ConfigureAwait(false);
            return g is null ? (false, 0, "读间隙失败") : (true, g.Value, "");
        }

        try
        {
            var firstAbsX = double.NaN;
            var firstAbsY = double.NaN;
            var finalAbsX = double.NaN;
            var finalAbsY = double.NaN;
            var finalDiffX = 0.0;
            var finalDiffY = 0.0;
            var firstDiffX = 0.0;
            var firstDiffY = 0.0;
            var prevAbsX = double.NaN;
            var prevAbsY = double.NaN;
            var flippedX = false;
            var flippedY = false;

            for (var round = 1; round <= rounds; round++)
            {
                ct.ThrowIfCancellationRequested();
                if (MotionHub.IsEmergencyStop)
                    return Fail5("软件急停已生效，请先「急停复位」");
                if (watch.Elapsed > deadline)
                    return Fail5($"调平超过 {profile.TimeoutSeconds:0.#} 秒仍未完成");

                progress?.Report($"间隙三点法 第{round}/{rounds} 轮");

                var g0r = await ReadGapAtAsync(0, 0).ConfigureAwait(false);
                if (!g0r.Ok) return Fail5($"第 {round} 轮中心点读间隙失败：{g0r.Error}");
                var gxr = await ReadGapAtAsync(d, 0).ConfigureAwait(false);
                if (!gxr.Ok) return Fail5($"第 {round} 轮 X+ 点读间隙失败：{gxr.Error}");
                var gyr = await ReadGapAtAsync(0, d).ConfigureAwait(false);
                if (!gyr.Ok) return Fail5($"第 {round} 轮 Y+ 点读间隙失败：{gyr.Error}");

                // 间隙越大 = 该处面越低 ⇒ +X 侧比中心高 diffX
                var diffX = g0r.Gap - gxr.Gap;
                var diffY = g0r.Gap - gyr.Gap;
                var tiltX = Math.Atan(diffX / d) * RadToDeg;
                var tiltY = Math.Atan(diffY / d) * RadToDeg;
                var absX = Math.Abs(tiltX);
                var absY = Math.Abs(tiltY);

                ParallelAlignLog.Write($"   第 {round}/{rounds} 轮：间隙 中心 {g0r.Gap:0.###}、X+ {gxr.Gap:0.###}、Y+ {gyr.Gap:0.###}；" +
                                       $"沿 X 高差 {Signed(diffX)}μm/{d:0}μm → 倾斜 {tiltX:0.####}°，" +
                                       $"沿 Y 高差 {Signed(diffY)}μm → 倾斜 {tiltY:0.####}°");

                if (double.IsNaN(firstAbsX))
                {
                    firstAbsX = absX;
                    firstAbsY = absY;
                    firstDiffX = diffX;
                    firstDiffY = diffY;
                }

                finalAbsX = absX;
                finalAbsY = absY;
                finalDiffX = diffX;
                finalDiffY = diffY;

                if (!double.IsNaN(prevAbsX) && absX > prevAbsX * 1.15 + tol && !flippedX)
                {
                    signX = -signX;
                    flippedX = true;
                    ParallelAlignLog.Write($"   注意：沿 X 修完反而变大 → 已自动翻转符号；建议把「X方向反向」{(signX > 0 ? "取消勾选" : "勾上")}");
                }

                if (!double.IsNaN(prevAbsY) && absY > prevAbsY * 1.15 + tol && !flippedY)
                {
                    signY = -signY;
                    flippedY = true;
                    ParallelAlignLog.Write($"   注意：沿 Y 修完反而变大 → 已自动翻转符号；建议把「Y方向反向」{(signY > 0 ? "取消勾选" : "勾上")}");
                }

                prevAbsX = absX;
                prevAbsY = absY;

                if (absX <= tol && absY <= tol)
                {
                    ParallelAlignLog.Write($"   两个方向都在公差 {tol:0.####}° 内，完成");
                    break;
                }

                if (round == rounds)
                {
                    ParallelAlignLog.Write($"   已是最后一轮，不再修正（本轮作为复核结果）");
                    break;
                }

                var corrX = Math.Clamp(signX * tiltX, -maxCorr, maxCorr);
                var corrY = Math.Clamp(signY * tiltY, -maxCorr, maxCorr);

                var (okX, errX) = await ApplyThetaAsync(thetaForX, angleX, corrX, profile.ThetaSpeedPps, ct)
                    .ConfigureAwait(false);
                if (!okX) return Fail5($"沿 X 修正失败：{errX}");
                angleX += corrX;

                var (okYc, errY) = await ApplyThetaAsync(thetaForY, angleY, corrY, profile.ThetaSpeedPps, ct)
                    .ConfigureAwait(false);
                if (!okYc) return Fail5($"沿 Y 修正失败：{errY}");
                angleY += corrY;

                ParallelAlignLog.Write($"   修正：沿 X 转 {corrX:+0.####;-0.####}°（θ={angleX:0.####}），" +
                                       $"沿 Y 转 {corrY:+0.####;-0.####}°（θ={angleY:0.####}）");
            }

            if (xAxis is not null && yAxis is not null)
            {
                await MoveAxisPriorityAsync(xAxis.Key, baseX, xySpeed, ct, "X 回位").ConfigureAwait(false);
                await MoveAxisPriorityAsync(yAxis.Key, baseY, xySpeed, ct, "Y 回位").ConfigureAwait(false);
            }

            var improvedX = finalAbsX < firstAbsX * 0.9 || finalAbsX <= tol * 2;
            var improvedY = finalAbsY < firstAbsY * 0.9 || finalAbsY <= tol * 2;
            var ok = improvedX && improvedY;

            outcomes.Add(new ParallelAlignAxisOutcome(
                string.IsNullOrWhiteSpace(profile.TiltXAxisName) ? "X方向修正轴" : profile.TiltXAxisName,
                improvedX, angleBeforeX, angleX, firstAbsX, finalAbsX,
                $"沿 X 倾斜 {firstAbsX:0.####}°→{finalAbsX:0.####}°（高差 {Signed(firstDiffX)}→{Signed(finalDiffX)}μm/{d:0}μm）"));

            outcomes.Add(new ParallelAlignAxisOutcome(
                string.IsNullOrWhiteSpace(profile.TiltYAxisName) ? "Y方向修正轴" : profile.TiltYAxisName,
                improvedY, angleBeforeY, angleY, firstAbsY, finalAbsY,
                $"沿 Y 倾斜 {firstAbsY:0.####}°→{finalAbsY:0.####}°（高差 {Signed(firstDiffY)}→{Signed(finalDiffY)}μm/{2 * d:0}μm）"));

            var elapsed = watch.ElapsedMilliseconds;
            var text = $"间隙三点「{name}」" + (ok ? "完成" : "结束（未达到预期改善）") +
                       $"：沿 X {firstAbsX:0.####}°→{finalAbsX:0.####}°、沿 Y {firstAbsY:0.####}°→{finalAbsY:0.####}°，{elapsed} ms";
            ParallelAlignLog.Write($"=== {text} ===");
            return new ParallelAlignPlanResult(ok, text, outcomes, rounds, elapsed);
        }
        catch (OperationCanceledException)
        {
            ParallelAlignLog.Write($"=== 间隙三点法已取消（{watch.ElapsedMilliseconds} ms） ===");
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(false);
            return new ParallelAlignPlanResult(false, "间隙三点法已取消", outcomes, rounds, watch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            ParallelAlignLog.Write($"=== 间隙三点法异常：{ex.GetType().Name} - {ex.Message} ===");
            await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(false);
            return new ParallelAlignPlanResult(false, $"间隙三点法异常：{ex.GetType().Name} - {ex.Message}",
                outcomes, rounds, watch.ElapsedMilliseconds);
        }
    }

    // ==================================================================
    //  公共小工具
    // ==================================================================

    /// <summary>
    /// 修正轴预检：它必须是**角度轴（θ 轴）**，程序给它的位移单位是“度”。
    /// <para>
    /// 三项检查：① 名字里有没有 θ（填成直线轴时量纲会错，行程虽小但白跑一趟）；
    /// ② 分辨率够不够（公差连 1 个脉冲都不到 = 永远修不到位）；
    /// ③ 修正 1° 要几秒（太慢会被“轴仍在运动中”挡住）。
    /// </para>
    /// </summary>
    private static void LogTiltAxisPreflight(AxisConfig? axis, double toleranceDeg, double thetaSpeedPps)
    {
        if (axis is null)
            return;

        var name = axis.DisplayName;
        var pulsesPerDegree = axis.ModelFactor;
        if (pulsesPerDegree <= 0)
            return;
        var degreesPerPulse = 1.0 / pulsesPerDegree;
        var tolerancePulses = toleranceDeg * pulsesPerDegree;
        var secondPerDegree = pulsesPerDegree / Math.Max(thetaSpeedPps, 1);

        ParallelAlignLog.Write($"   修正轴「{name}」：{degreesPerPulse:0.#####}°/脉冲（{pulsesPerDegree:0.##} 脉冲/度），" +
                               $"公差 {toleranceDeg:0.####}° ≈ {tolerancePulses:0.##} 脉冲，修正 1° 约 {secondPerDegree:0.##} 秒");

        if (!name.Contains('θ'))
            ParallelAlignLog.Write($"   注意：「{name}」名字里没有 θ —— 修正轴必须是**绕 X/Y 转的角度轴**；" +
                                   "填成直线轴时程序按“度”下发的量会变成别的量纲");

        if (tolerancePulses < 1)
            ParallelAlignLog.Write($"   注意：{name} 的分辨率比公差还粗（{tolerancePulses:0.##} 脉冲 < 1），" +
                                   "永远修不到公差以内 —— 去「马达设置 → 轴映射/精度」确认该轴的型号/减速比（脉冲/度）");

        if (secondPerDegree > 10)
            ParallelAlignLog.Write($"   注意：修正 1° 要 {secondPerDegree:0.#} 秒，太慢会被“轴仍在运动中”挡住 —— " +
                                   $"把方案里的「θ速度」提到 {pulsesPerDegree / 2:0}~{pulsesPerDegree:0} pps");
    }


    /// <summary>
    /// 把 Z 压到指定的力（相对空载增量）并收敛到力带内，返回收敛后的读数与估计的系统刚度。
    /// <para>
    /// 两段式：**大步接近**（还没接触时）→ **牛顿/二分收敛**（一旦有力就按 k 估步长，并且步长上限
    /// 逐步缩到上一次的 60%，最后落在 0.5μm 量级）。
    /// </para>
    /// <para>
    /// 为什么必须收敛而不是“一到力就停”：现场那套是硬面 + 很软的测力链（k≈0.05~0.5 kPa/μm），
    /// 接近步长（退开距离/4 = 75μm）一步就能把力顶到好几倍，Z 就被这个步长量化了 ——
    /// 18:40 那次日志里四个点全是 75μm 的整数倍、转 2° 后高差一点没变，就是这么来的。
    /// </para>
    /// </summary>
    /// <summary>（public 仅为便于没有真机时做收敛自测；正常只由四点法调用。）</summary>
    public static async Task<(bool Ok, bool Converged, double Delta, double Stiffness, int Moves,
        double LastStep, string Error, IReadOnlyList<string> Trace)> ConvergeProbeAsync(
        Func<double, double, CancellationToken, Task<(bool Ok, string Error)>> moveZ,
        Func<CancellationToken, Task<double?>> readForce,
        double deltaStart,
        double force,
        double limit,
        double forceTol,
        double approachStep,
        double approachSpeedPps,
        double pressSpeedPps,
        int settleMs,
        double maxTravel,
        CancellationToken ct)
    {
        const double MinStep = 0.5;
        var everTouched = false;
        var stepCap = approachStep;
        var trace = new List<string>();     // 最近若干步的轨迹：失败时打到日志里，用来定位“为什么不收敛”
        var noResponseTravel = 0.0;         // 接触之后“读数完全没变”的累计行程
        var pressed = 0.0;
        var stiffness = 0.0;
        var delta = deltaStart;
        var lastStep = 0.0;
        var moves = 0;

        // 接近阶段可能要走几百 μm（安全步长只有几十），所以给足步数；正常 10~20 步就收敛
        for (var guard = 0; guard < 60; guard++)
        {
            ct.ThrowIfCancellationRequested();
            if (MotionHub.IsEmergencyStop)
                return (false, false, delta, stiffness, moves, lastStep, "软件急停已生效", trace);

            if (delta >= limit)
                return (false, false, delta, stiffness, moves, lastStep,
                    $"取点时超压：增量 {delta:0.###} ≥ 上限 {limit:0.###}：" +
                    $"（这一步走了 {Math.Abs(lastStep):0.###}μm）—— 把「力上限」加大，或把「退开距离」改小" +
                    "（接近步长 = min(退开距离/4, 力上限的一半)），也可能是 Z 从材料里就起压", trace);

            if (Math.Abs(delta - force) <= forceTol)
                return (true, true, delta, stiffness, moves, lastStep, "", trace);

            var err = force - delta;
            double size;
            if (!everTouched && err > 0)
                size = approachStep;                                  // 还在空行程：大步接近（接触过就不再大步）
            else if (stiffness > 1e-4)
                size = Math.Clamp(err * 0.8 / stiffness, -stepCap, stepCap);
            else
                size = Math.Sign(err) * stepCap;

            if (Math.Abs(size) < MinStep)
                size = Math.Sign(err) * MinStep;

            var (mok, merr) = await moveZ(size, everTouched ? Math.Max(pressSpeedPps, 20) : Math.Max(approachSpeedPps, 100), ct)
                .ConfigureAwait(false);
            if (!mok)
                return (false, false, delta, stiffness, moves, lastStep, merr, trace);

            pressed += Math.Max(0, size);
            moves++;
            if (pressed > maxTravel)
                return (false, false, delta, stiffness, moves, lastStep,
                    $"压入 {pressed:0.###} 仍未到取点力 {force:0.###}", trace);

            await Task.Delay(Math.Clamp(settleMs, 15, 300), ct).ConfigureAwait(false);

            var probe = await readForce(ct).ConfigureAwait(false);
            if (probe is null)
                return (false, false, delta, stiffness, moves, lastStep, "读压力失败", trace);

            var newDelta = probe.Value;
            if (Math.Abs(newDelta) > 1e-9)
                everTouched = true;

            if (Math.Abs(size) > 1e-9)
            {
                var k = (newDelta - delta) / size;
                if (k > 1e-5)
                    stiffness = stiffness > 0 ? 0.5 * stiffness + 0.5 * k : k;
            }

            // 只在“确实靠近了”的步之后缩小步长上限。
            // 如果这一步没让力更接近目标（空行程/冲过头），保持大行程能力，否则会一点点爬。
            if (Math.Abs(force - newDelta) < Math.Abs(force - delta))
                stepCap = Math.Max(MinStep, Math.Min(stepCap, Math.Abs(size) * 0.8));

            if (trace.Count < 40)
                trace.Add($"{size:+0.##;-0.##}μm → {newDelta:0.###}（k≈{stiffness:0.####}，cap {stepCap:0.##}）");

            // 接触之后，如果累计走了 80μm 读数还是一点没变，才算“压力不随 Z 变化”。
            // 注意：接近阶段（还没接触）读数本来就不变，不能用这个判据。
            if (Math.Abs(newDelta - delta) < 1e-9)
            {
                if (everTouched)
                    noResponseTravel += Math.Abs(size);

                if (noResponseTravel >= 80)
                    return (false, false, delta, stiffness, moves, lastStep,
                        $"移动 Z 累计 {noResponseTravel:0.#}μm，压力读数一直停在 {delta:0.###}（纹丝不动）—— " +
                        "说明这一步没起作用：检查 ①压轴是不是驱动 Lens 的输入 Z ②Lens/FA 是否顶到夹具或机械限位" +
                        "（读数卡在饱和值） ③压力传感器接线/量程（是否已顶到满量程） ④Z 轴软限位是否把回退方向挡住", trace);
            }
            else
            {
                noResponseTravel = 0;
            }

            delta = newDelta;
            lastStep = size;
        }

        return (true, false, delta, stiffness, moves, lastStep, "", trace);
    }

    /// <summary>
    /// 把带固定零点偏置的绝对压力读数转成“相对空载基线的增量”。
    /// 现场空载可为 245kPa；力控的目标力、力带、上限全部是增量，绝不能让
    /// 绝对值直接进入收敛器，否则会被误判为严重超压并反向退开。
    /// </summary>
    internal static Func<CancellationToken, Task<double?>> RelativeForceReader(
        Func<CancellationToken, Task<double?>> readAbsolute,
        double baseline)
    {
        ArgumentNullException.ThrowIfNull(readAbsolute);
        return async ct =>
        {
            var absolute = await readAbsolute(ct).ConfigureAwait(false);
            return absolute is null ? null : absolute.Value - baseline;
        };
    }


    /// <summary>
    /// 速度预检：轴的速度单位是 pps（脉冲/秒），不是 μm/s。
    /// 现场 X/Y 常常 15 脉冲/μm，用 2000 pps 走 2mm 要 15 秒 —— 一轮四点就被拖到一分钟。
    /// </summary>
    private static void LogSpeedHint(AxisConfig? axis, double distanceUnits, double speedPps, string what)
    {
        if (axis is null)
            return;

        var pulsePerUnit = axis.ModelFactor;
        if (pulsePerUnit <= 0)
            return;
        var pulses = distanceUnits * pulsePerUnit;
        var seconds = pulses / Math.Max(speedPps, 1);

        ParallelAlignLog.Write($"   {what}「{axis.DisplayName}」：{pulsePerUnit:0.##} 脉冲/{axis.UnitText}，" +
                               $"走 {distanceUnits:0.#} → {pulses:0} 脉冲，@ {speedPps:0} pps ≈ {seconds:0.##} 秒");

        if (seconds > 2)
            ParallelAlignLog.Write($"   注意：{what}太慢（{seconds:0.##} 秒/次，一轮 4 点光这一项就 {seconds * 4:0} 秒）—— " +
                                   $"把「快进」提到 {pulses / 1.5:0} pps 左右（约 1.5 秒/次）");
    }


    /// <summary>把取点过程的轨迹写进日志（失败时用：一眼看出是没动、动反了、还是冲过头）。</summary>
    private static void DumpProbeTrace(IReadOnlyList<string>? trace)
    {
        if (trace is null || trace.Count == 0)
            return;

        ParallelAlignLog.Write($"      取点轨迹（共 {trace.Count} 步，前 6 + 后 8）：");
        var head = Math.Min(6, trace.Count);
        for (var i = 0; i < head; i++)
            ParallelAlignLog.Write($"        {i + 1}. {trace[i]}");

        if (trace.Count > head + 8)
            ParallelAlignLog.Write("        …");

        for (var i = Math.Max(head, trace.Count - 8); i < trace.Count; i++)
            ParallelAlignLog.Write($"        {i + 1}. {trace[i]}");
    }

    /// <summary>转到绝对角度（带“运动中”重试；软限位处夹住并记日志）。</summary>
    private static async Task<(bool Ok, string Error)> ApplyThetaAsync(AxisConfig? axis, double current,
        double delta, double speedPps, CancellationToken ct)
    {
        if (Math.Abs(delta) < 1e-6)
            return (true, "");

        if (axis is null)
            return (true, "");      // 离线自测：只跟踪角度

        var target = current + delta;
        if (axis.Limit.Enabled)
        {
            var clamped = Math.Clamp(target, axis.Limit.Min, axis.Limit.Max);
            if (Math.Abs(clamped - target) > 1e-9)
            {
                ParallelAlignLog.Write($"   注意：{axis.DisplayName} 目标 {target:0.####}° 超出软限位 " +
                                       $"{axis.Limit.Min:0.###}~{axis.Limit.Max:0.###}°，已夹住");
                target = clamped;
            }
        }

        var r = await MoveAxisPriorityAsync(axis.Key, target, Math.Max(speedPps, 100), ct,
            $"{axis.DisplayName} 转到 {target:0.####}°").ConfigureAwait(false);
        return r.Ok ? (true, "") : (false, r.Error);
    }

    /// <summary>定位移动：遇到“仍在运动中”就等停稳重试；不足 1 个脉冲按到位处理。</summary>
    private static async Task<(bool Ok, string Error)> MoveAxisPriorityAsync(string axisKey, double target,
        double speed, CancellationToken ct, string what)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            var move = await MotionHub.Service.MoveToAsync(axisKey, target, speed, ct, blockOnLimit: true)
                .ConfigureAwait(false);
            if (move.Success)
                return (true, "");

            if (IsSubPulseMove(move.Message))
                return (true, "");

            if (!move.Message.Contains("运动中", StringComparison.Ordinal))
                return (false, $"{what}失败：{move.Message}");

            await WaitStoppedAsync(axisKey, ct).ConfigureAwait(false);
            await Task.Delay(80, ct).ConfigureAwait(false);
        }

        return (false, $"{what}失败：轴一直处于运动状态");
    }

    /// <summary>读传感器中值（读不到返回 null）。</summary>
    private static async Task<double?> ReadSensorMedianAsync(SensorConfig sensor, int samples, CancellationToken ct)
    {
        var values = new List<double>(samples);
        for (var i = 0; i < Math.Max(1, samples); i++)
        {
            var reading = await SensorService.ReadAsync(sensor, ct).ConfigureAwait(false);
            if (!reading.Ok)
                return null;
            values.Add(reading.Value);
            if (i < samples - 1)
                await Task.Delay(30, ct).ConfigureAwait(false);
        }

        values.Sort();
        return values[values.Count / 2];
    }
}
