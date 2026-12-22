using System.Diagnostics;
using AwgWpf.Beam;
using AwgWpf.Motor;
using AwgWpf.Motion;

namespace AwgWpf.Coupling;

/// <summary>
/// 「找最小光斑」的执行器：沿扫描轴走一段，每点读光斑仪，用光斑宽度最小当判据找焦点。
/// <para>
/// 流程：粗扫（±扫描范围 / 扫描步距）→ 抛物线拟合谷位 → 走到谷位 → 细扫（±细扫范围 / 细扫步距）
/// → 拟合 → 走到最终位置 → 复核。配了第二根轴时先轴1 再轴2，最多扫「轮数」轮，改善小于收敛值就提前停。
/// </para>
/// <para>
/// 判据只用「宽度」—— 光斑最小就是焦点，宽度对焦点的敏感度比功率高，也不受光功率抖动影响。
/// </para>
/// </summary>
public static class BeamSpotRunner
{
    /// <summary>一个采样点（扫描轴坐标 + 该处的光斑宽度）。</summary>
    public sealed record SpotSample(double Position, double Width);

    /// <summary>单段扫描结果。</summary>
    public sealed record SpotScan(bool Ok, List<SpotSample> Samples, double BestPosition, double BestWidth,
        bool AtEdge, string Error);

    /// <summary>
    /// 单段扫描：从 from 按 step 走到 to（含两端），每点等 settleMs 后读一次宽度。
    /// <para>
    /// <paramref name="readWidth"/> 的入参是**本点的目标坐标**：真实运行时用它无关（直接读光斑仪），
    /// 离线自测时正好用它对出宽度曲线 —— 这样自测不需要真的动轴。
    /// </para>
    /// </summary>
    public static async Task<SpotScan> ScanAsync(
        Func<double, CancellationToken, Task<(bool Ok, string Error)>> moveTo,
        Func<double, CancellationToken, Task<double?>> readWidth,
        double from,
        double to,
        double step,
        int settleMs,
        double maxWidth,
        CancellationToken ct)
    {
        var samples = new List<SpotSample>();
        if (step <= 1e-9)
            return new SpotScan(false, samples, 0, 0, false, "扫描步距必须大于 0");

        var direction = to >= from ? 1.0 : -1.0;
        var count = (int)Math.Floor(Math.Abs(to - from) / step + 1e-9);
        var invalid = 0;

        for (var k = 0; k <= count; k++)
        {
            ct.ThrowIfCancellationRequested();
            if (MotionHub.IsEmergencyStop)
                return new SpotScan(false, samples, 0, 0, false, "软件急停已生效");

            var position = from + direction * k * step;

            var (ok, error) = await moveTo(position, ct).ConfigureAwait(false);
            if (!ok)
                return new SpotScan(false, samples, 0, 0, false, error);

            await Task.Delay(Math.Clamp(settleMs, 0, 3000), ct).ConfigureAwait(false);

            var value = await readWidth(position, ct).ConfigureAwait(false);
            if (value is null || (maxWidth > 0 && value.Value > maxWidth))
            {
                invalid++;
                continue;
            }

            samples.Add(new SpotSample(position, value.Value));
        }

        if (samples.Count < 3)
        {
            return new SpotScan(false, samples, 0, 0, false,
                $"有效点太少（{samples.Count} 个，无效 {invalid} 个）：检查光斑仪是否连着、光是否够强、" +
                "或者「最大宽度」是不是设得太小");
        }

        var best = samples[0];
        var bestIndex = 0;
        for (var i = 1; i < samples.Count; i++)
        {
            if (samples[i].Width < best.Width)
            {
                best = samples[i];
                bestIndex = i;
            }
        }

        var atEdge = bestIndex == 0 || bestIndex == samples.Count - 1;

        // 抛物线拟合（最低点附近 ±3 点）
        var start = Math.Max(0, bestIndex - 3);
        var end = Math.Min(samples.Count - 1, bestIndex + 3);
        var window = samples.GetRange(start, end - start + 1);
        var bestPosition = best.Position;
        var bestWidth = best.Width;
        if (window.Count >= 3 && TryFitVertex(window, out var vertexX, out var vertexY))
        {
            bestPosition = vertexX;
            bestWidth = vertexY;
        }

        return new SpotScan(true, samples, bestPosition, bestWidth, atEdge, "");
    }

    /// <summary>最小二乘抛物线的顶点（开口向上且顶点落在窗口内才信）。</summary>
    public static bool TryFitVertex(IReadOnlyList<SpotSample> samples, out double vertexX, out double vertexY)
    {
        vertexX = 0;
        vertexY = 0;
        var n = samples.Count;
        if (n < 3)
            return false;

        // 归一化横轴，避免 μm 量级下正规方程病态
        var meanX = samples.Average(s => s.Position);
        var span = samples.Max(s => s.Position) - samples.Min(s => s.Position);
        if (span < 1e-12)
            return false;

        double s0 = n, s1 = 0, s2 = 0, s3 = 0, s4 = 0, t0 = 0, t1 = 0, t2 = 0;
        foreach (var s in samples)
        {
            var x = (s.Position - meanX) / span;
            var x2 = x * x;
            s1 += x;
            s2 += x2;
            s3 += x2 * x;
            s4 += x2 * x2;
            t0 += s.Width;
            t1 += s.Width * x;
            t2 += s.Width * x2;
        }

        // 3x3 正规方程，高斯消元
        var m = new[,] { { s0, s1, s2 }, { s1, s2, s3 }, { s2, s3, s4 } };
        var v = new[] { t0, t1, t2 };

        for (var col = 0; col < 3; col++)
        {
            var pivot = col;
            for (var row = col + 1; row < 3; row++)
            {
                if (Math.Abs(m[row, col]) > Math.Abs(m[pivot, col]))
                    pivot = row;
            }

            if (Math.Abs(m[pivot, col]) < 1e-12)
                return false;

            if (pivot != col)
            {
                for (var k = 0; k < 3; k++)
                    (m[col, k], m[pivot, k]) = (m[pivot, k], m[col, k]);
                (v[col], v[pivot]) = (v[pivot], v[col]);
            }

            var d = m[col, col];
            for (var k = col; k < 3; k++)
                m[col, k] /= d;
            v[col] /= d;

            for (var row = 0; row < 3; row++)
            {
                if (row == col)
                    continue;
                var factor = m[row, col];
                if (Math.Abs(factor) < 1e-15)
                    continue;
                for (var k = col; k < 3; k++)
                    m[row, k] -= factor * m[col, k];
                v[row] -= factor * v[col];
            }
        }

        var a = v[2];
        var b = v[1];
        if (a <= 1e-12)
            return false;                 // 不是谷（开口向上才有最小值）

        var xn = -b / (2 * a);
        if (xn < -1.05 || xn > 1.05)
            return false;                 // 顶点在窗口外，不可信

        var x2v = xn * xn;
        vertexX = meanX + xn * span;
        vertexY = v[0] + v[1] * xn + v[2] * x2v;
        return double.IsFinite(vertexX) && double.IsFinite(vertexY);
    }

    /// <summary>光斑仪读一帧，按判据取两方向的几何平均宽度（μm）；无效返回 null。</summary>
    public static double? MetricOf(BeamFrame? frame, int slitWidthMicrons, BeamSpotMetric metric)
    {
        if (frame is null || !frame.Valid)
            return null;

        var x = WidthOf(frame.FindProfile(slitWidthMicrons, 0), metric);
        var y = WidthOf(frame.FindProfile(slitWidthMicrons, 1), metric);

        if (x is null && y is null)
            return null;
        if (x is null)
            return y;
        if (y is null)
            return x;

        // 几何平均：椭圆光斑时不至于只看一根方向就误判
        return Math.Sqrt(x.Value * y.Value);
    }

    private static double? WidthOf(BeamSlitProfile? profile, BeamSpotMetric metric)
    {
        if (profile is null || !profile.HasData)
            return null;

        var c = profile.Calculation;
        var fourSigma = c.Sigma > 0 ? c.Sigma * 4 : double.NaN;

        var value = metric switch
        {
            BeamSpotMetric.FourSigma => fourSigma,
            BeamSpotMetric.Gaussian => c.GaussianFitDiameter > 0 ? c.GaussianFitDiameter : fourSigma,
            _ => c.BeamWidthClip > 0 ? c.BeamWidthClip : fourSigma
        };

        return double.IsFinite(value) && value > 0 ? value : null;
    }

    /// <summary>读光斑宽度（取 frames 帧中值）。光斑仪没连时返回 null。</summary>
    public static async Task<double?> ReadWidthAsync(int slitWidthMicrons, BeamSpotMetric metric,
        int frames, CancellationToken ct)
    {
        var service = BeamProfilerHub.Service;
        if (!service.IsConnected)
            return null;

        var values = new List<double>();
        for (var i = 0; i < Math.Max(1, frames); i++)
        {
            var frame = await service.AcquireAsync(ct).ConfigureAwait(false);
            var value = MetricOf(frame, slitWidthMicrons, metric);
            if (value is not null)
                values.Add(value.Value);
        }

        if (values.Count == 0)
            return null;

        values.Sort();
        return values[values.Count / 2];
    }

    // ---------------- 执行 ----------------

    /// <summary>
    /// 按方案执行一次找最小光斑。<paramref name="measureAt"/> 仅供离线自测（坐标 → 宽度，null = 无效点）。
    /// </summary>
    public static async Task<MotionResult> RunPlanAsync(
        BeamSpotProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        Func<double, CancellationToken, Task<double?>>? measureAt = null)
    {
        var watch = Stopwatch.StartNew();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "（未命名）" : profile.Name;

        MotionResult Fail(string message)
        {
            BeamSpotLog.Write($"!!! {message}");
            return MotionResult.Fail(message);
        }

        if (!MachineOperationCoordinator.TryAcquire("找最小光斑", MachineOperationKind.Automation,
                out var operation, out var busyReason))
            return Fail(busyReason);
        using var operationScope = operation!;
        var usingHardware = measureAt is null;

        if (!profile.Enabled)
            return Fail($"方案「{name}」已停用");
        if (profile.Range <= 0 || profile.Step <= 0)
            return Fail($"方案「{name}」的扫描范围/扫描步距必须大于 0");
        if (profile.FineRange <= 0 || profile.FineStep <= 0)
            return Fail($"方案「{name}」的细扫范围/细扫步距必须大于 0");
        if (profile.StepCount > 2001)
            return Fail($"方案「{name}」按步距 {profile.Step:0.####}、范围 ±{profile.Range:0.###} 要扫 {profile.StepCount} 点，" +
                        "太多（上限 2001）：把范围改小或步距改大");

        var axis = FindAxis(profile.AxisName);
        if (axis is null)
            return Fail($"方案「{name}」的扫描轴「{profile.AxisName}」不在 Motor.ini 中");

        AxisConfig? axis2 = null;
        if (profile.HasAxis2)
        {
            axis2 = FindAxis(profile.Axis2Name);
            if (axis2 is null)
                return Fail($"方案「{name}」的第二扫描轴「{profile.Axis2Name}」不在 Motor.ini 中");
            if (string.Equals(axis2.Key, axis.Key, StringComparison.Ordinal))
                return Fail($"方案「{name}」的扫描轴和扫描轴2 是同一根：改成两根不同的轴，或把扫描轴2 留空");
        }

        var offline = measureAt is not null;
        var slitWidth = Math.Max(1, BeamProfilerHub.Settings.SlitWidthMicrons);
        if (!offline && !BeamProfilerHub.Service.IsConnected)
            return Fail("光斑仪没连上：先在「光束分析」页连接 BP209（或在设备设置里勾自动连接）再跑找最小光斑");

        var speed = Math.Max(profile.SpeedPps, 10);
        var settle = Math.Clamp(profile.SettleMs, 0, 3000);
        var frames = Math.Clamp(profile.Frames, 1, 9);
        var deadline = TimeSpan.FromSeconds(Math.Max(profile.TimeoutSeconds, 30));
        var rounds = axis2 is null ? 1 : Math.Clamp(profile.Rounds, 1, 4);

        BeamSpotLog.Write($"=== 找最小光斑「{name}」开始：轴「{axis.DisplayName}」" +
                          (axis2 is null ? "" : $" + 「{axis2.DisplayName}」×{rounds} 轮") +
                          $"，判据 {profile.MetricText}，粗扫 ±{profile.Range:0.###}/{profile.Step:0.###}（{profile.StepCount} 点），" +
                          $"细扫 ±{profile.FineRange:0.###}/{profile.FineStep:0.###}，速度 {speed:0} pps，" +
                          $"停留 {settle}ms×{frames} 帧，收敛 {profile.Tolerance:0.###} ===");
        BeamSpotLog.Write($"   光斑仪狭缝 {slitWidth}μm，离线={(offline ? "是" : "否")}");

        var (okPos, readPos) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
        if (!okPos && !offline)
            return Fail($"读不到「{axis.DisplayName}」当前位置");

        // 离线自测没有运动卡：起点按 0 算，也不真的动轴
        var startPos = okPos ? readPos : 0;

        async Task<(bool Ok, string Error)> MoveToAsync(AxisConfig target, double position, CancellationToken c)
        {
            if (measureAt is not null)
                return (true, "");   // 离线自测：不动轴

            var result = await MotionHub.Service.MoveToAsync(target.Key, position, speed, c, blockOnLimit: true)
                .ConfigureAwait(false);
            if (!result.Success)
                return (false, $"「{target.DisplayName}」定位到 {position:0.###} 失败：{result.Message}");

            await WaitStoppedAsync(target.Key, c).ConfigureAwait(false);
            return (true, "");
        }

        // 一次采样：真实运行读光斑仪；离线自测用传入的函数（拿目标坐标当输入）
        async Task<double?> SampleAsync(double position, CancellationToken c)
        {
            if (measureAt is not null)
                return await measureAt.Invoke(position, c).ConfigureAwait(false);

            return await ReadWidthAsync(slitWidth, profile.Metric, frames, c).ConfigureAwait(false);
        }

        // 一段扫描（粗或细）：返回结果 + 最终停的位置
        async Task<(bool Ok, SpotScan Scan, double FinalPos)> ScanStageAsync(
            AxisConfig target, double center, double range, double step, string label, CancellationToken c)
        {
            var from = center - range;
            var to = center + range;
            if (profile.Direction < 0)
                (from, to) = (to, from);

            var scan = await ScanAsync(
                    (pos, cc) => MoveToAsync(target, pos, cc),
                    (pos, cc) => SampleAsync(pos, cc),
                    @from, to, step, settle, profile.MaxWidth, c)
                .ConfigureAwait(false);

            if (!scan.Ok)
                return (false, scan, center);

            foreach (var s in scan.Samples)
                BeamSpotLog.Write($"   [{label}] {target.DisplayName}={s.Position:0.####}  宽度={s.Width:0.####}μm");

            var lo = scan.Samples.Min(s => s.Width);
            var hi = scan.Samples.Max(s => s.Width);
            BeamSpotLog.Write($"   [{label}] 扫完：{scan.Samples.Count} 点，宽度 {lo:0.###}~{hi:0.###}（变化 {hi - lo:0.###}），" +
                              $"最小 {scan.BestWidth:0.####}μm @ {scan.BestPosition:0.####}" +
                              (scan.AtEdge ? "；注意：最小点贴着扫描边界，真实最小可能在范围外（加大扫描范围）" : ""));

            // 曲线给界面：这一段扫到哪就画到哪
            BeamSpotCurveHub.Publish(new BeamSpotCurve(
                target.DisplayName,
                $"{target.DisplayName} 光斑宽度（{label}）",
                profile.MaxWidth,
                scan.Samples.Select(s => new BeamSpotCurvePoint(s.Position, s.Width)).ToList(),
                scan.BestPosition,
                scan.BestWidth,
                center,
                $"{profile.MetricText}，{label}"));

            if (scan.AtEdge)
                return (true, scan, center);   // 贴边不动，别把光斑推出传感器

            if (Math.Abs(scan.BestPosition - center) > 1e-6)
            {
                var (ok, error) = await MoveToAsync(target, scan.BestPosition, c).ConfigureAwait(false);
                if (!ok)
                    return (false, scan with { Error = error }, center);

                return (true, scan, scan.BestPosition);
            }

            return (true, scan, scan.BestPosition);
        }

        var axis1Pos = startPos;
        double? bestWidth = null;

        try
        {
            for (var round = 1; round <= rounds; round++)
            {
                ct.ThrowIfCancellationRequested();
                if (watch.Elapsed > deadline)
                    return Fail($"方案「{name}」超时（{deadline.TotalSeconds:0} 秒）：检查扫描范围/步距、光斑仪状态");

                progress?.Report($"找最小光斑：第 {round}/{rounds} 轮 粗扫「{axis.DisplayName}」");

                var (ok1, coarse, pos1) = await ScanStageAsync(axis, axis1Pos, profile.Range, profile.Step, "粗扫", ct)
                    .ConfigureAwait(false);
                if (!ok1)
                    return Fail($"粗扫「{axis.DisplayName}」失败：{coarse.Error}");

                progress?.Report($"找最小光斑：第 {round}/{rounds} 轮 细扫「{axis.DisplayName}」");

                var (ok2, fine, pos2) = await ScanStageAsync(axis, pos1, profile.FineRange, profile.FineStep, "细扫", ct)
                    .ConfigureAwait(false);
                if (!ok2)
                    return Fail($"细扫「{axis.DisplayName}」失败：{fine.Error}");

                var improvement = coarse.BestWidth - fine.BestWidth;
                BeamSpotLog.Write($"   第 {round}/{rounds} 轮「{axis.DisplayName}」：粗扫 {coarse.BestWidth:0.####} → 细扫 " +
                                  $"{fine.BestWidth:0.####}μm（改善 {improvement:0.####}，收敛阈值 {profile.Tolerance:0.###}）");

                axis1Pos = pos2;
                bestWidth = fine.BestWidth;

                if (axis2 is not null)
                {
                    var (okB, posB) = await MotionHub.Service.ReadPositionAsync(axis2.Key).ConfigureAwait(false);
                    var axis2Start = offline ? 0 : (okB ? posB : 0);

                    progress?.Report($"找最小光斑：第 {round}/{rounds} 轮 粗扫「{axis2.DisplayName}」");
                    var (ok3, coarse2, posC2) = await ScanStageAsync(axis2, axis2Start, profile.Range, profile.Step,
                        "粗扫", ct).ConfigureAwait(false);
                    if (!ok3)
                        return Fail($"粗扫「{axis2.DisplayName}」失败：{coarse2.Error}");

                    progress?.Report($"找最小光斑：第 {round}/{rounds} 轮 细扫「{axis2.DisplayName}」");
                    var (ok4, fine2, _) = await ScanStageAsync(axis2, posC2, profile.FineRange, profile.FineStep,
                        "细扫", ct).ConfigureAwait(false);
                    if (!ok4)
                        return Fail($"细扫「{axis2.DisplayName}」失败：{fine2.Error}");

                    BeamSpotLog.Write($"   第 {round}/{rounds} 轮「{axis2.DisplayName}」：粗扫 {coarse2.BestWidth:0.####} → " +
                                      $"细扫 {fine2.BestWidth:0.####}μm");
                    bestWidth = fine2.BestWidth;

                    if (profile.Tolerance > 0 && improvement < profile.Tolerance)
                    {
                        BeamSpotLog.Write($"   「{axis.DisplayName}」这轮只改善 {improvement:0.####} < {profile.Tolerance:0.###}，" +
                                          "认为已经收敛，结束迭代");
                        break;
                    }
                }
            }

            // ---- 复核 ----
            var (okEnd, endPos) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
            var verifyPos = offline ? axis1Pos : (okEnd ? endPos : axis1Pos);
            var verify = await SampleAsync(verifyPos, ct).ConfigureAwait(false);
            if (profile.Verify)
            {
                BeamSpotLog.Write($"   复核：{axis.DisplayName}={verifyPos:0.####}，宽度 = " +
                                  (verify is null ? "读不到" : $"{verify.Value:0.####}μm"));
            }

            if (profile.RestoreOnFinish)
            {
                var (okBack, _) = await MoveToAsync(axis, startPos, ct).ConfigureAwait(false);
                BeamSpotLog.Write(okBack
                    ? $"   已回到起点 {startPos:0.###}"
                    : $"   注意：结束后回起点失败（{startPos:0.###}），轴停在 {axis1Pos:0.###}");
            }

            var text = $"找最小光斑「{name}」完成：{axis.DisplayName} {startPos:0.####} → {axis1Pos:0.####}" +
                       (verify is null
                           ? "（复核读数无效）"
                           : $"，光斑宽度 {bestWidth:0.###} → {verify.Value:0.###}μm") +
                       $"，用时 {watch.ElapsedMilliseconds} ms";
            BeamSpotLog.Write($"=== {text} ===");
            return MotionResult.Ok(text);
        }
        catch (OperationCanceledException)
        {
            BeamSpotLog.Write($"=== 找最小光斑已取消（{watch.ElapsedMilliseconds} ms） ===");
            try
            {
                await MotionHub.Service.StopAsync(axis.Key, emergency: true).ConfigureAwait(false);
                if (axis2 is not null)
                    await MotionHub.Service.StopAsync(axis2.Key, emergency: true).ConfigureAwait(false);
            }
            catch
            {
                // 停不下来也不掩盖原始原因
            }

            return MotionResult.Fail("找最小光斑已取消");
        }
        catch (Exception ex)
        {
            BeamSpotLog.Write($"=== 找最小光斑异常：{ex.GetType().Name} - {ex.Message} ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(false);
            return MotionResult.Fail($"找最小光斑异常：{ex.GetType().Name} - {ex.Message}");
        }
    }

    private static async Task WaitStoppedAsync(string axisKey, CancellationToken ct, int timeoutMs = 8000)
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

    /// <summary>按显示名或段名找轴。</summary>
    public static AxisConfig? FindAxis(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var text = name.Trim();
        return MotionHub.Axes.FirstOrDefault(a => string.Equals(a.DisplayName, text, StringComparison.Ordinal))
               ?? MotionHub.Axes.FirstOrDefault(a => string.Equals(a.Key, text, StringComparison.OrdinalIgnoreCase));
    }
}
