using System.Diagnostics;
using AwgWpf.Sensor;
using AwgWpf.Motion;

namespace AwgWpf.Coupling;

/// <summary>
/// 自动耦合（功率爬山）运行器。
/// <para>
/// 原工程思路（frmMain 的 PaShan 系列）：逐轴从「当前位置 − 扫描范围」走到「+ 扫描范围」，
/// 每点读功率，记录最大功率点，扫完回最佳；再用「再次爬山功率」判断要不要二次爬山。
/// 这里优化为：
/// 1. 粗扫只采有限点数找峰（默认最多 15 点），命中最优点；
/// 2. 三点抛物线迭代，步长每轮 ÷2，直到步长 ≤ 最小步距或功率不再提升；
/// 3. 一轴爬到局部最优后换下一轴；整轮提升 < 收敛阈值就结束（最多 N 轮）；
/// 4. 保留「二次爬山阈值」和「突变点剔除」（跳变点重测取中值）；
/// 5. 全过程写日志；可选 CSV，便于研究自动耦合算法。
/// </para>
/// </summary>
public static class AutoCoupleRunner
{
    /// <summary>功率读数接口（dBm）。</summary>
    public interface IPowerIo
    {
        Task<double?> ReadPowerDbAsync(CancellationToken ct);
        Task MoveAxisToAsync(string axisName, double target, double speedPps, CancellationToken ct);
        Task<double?> ReadAxisPositionAsync(string axisName, CancellationToken ct);
        Task<bool> MoveToCouplingPositionAsync(string name, CancellationToken ct);
    }

    /// 执行自动耦合（爬山法：按功率反馈迭代调整轴）。
    public static async Task<AutoCoupleResult> RunAsync(
        AutoCoupleProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        IPowerIo? io = null)
    {
        var watch = Stopwatch.StartNew();
        var steps = new List<AutoCoupleStep>();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "（未命名）" : profile.Name;

        AutoCoupleResult Fail(string message, double before = 0)
        {
            AutoCoupleLog.Write($"!!! {message}");
            return new AutoCoupleResult(false, message, before, before, 0, steps,
                new Dictionary<string, double>(), "");
        }

        if (!MachineOperationCoordinator.TryAcquire("自动耦合", MachineOperationKind.Automation,
                out var operation, out var busyReason))
            return Fail(busyReason);
        using var operationScope = operation!;
        var usingHardware = io is null;

        if (!profile.Enabled)
            return Fail($"方案「{name}」已停用");

        var axes = profile.EnabledAxes.ToList();
        if (axes.Count == 0)
            return Fail("没有启用任何爬山轴");

        io ??= new HardwareAutoCoupleIo(profile.PowerSensorName);

        AutoCoupleLog.Write($"=== 自动耦合「{name}」开始：{profile.Describe()} ===");

        try
        {
            if (profile.UseCouplingPosition)
            {
                progress?.Report($"回耦合位置「{profile.CouplingPositionName}」");
                var ok = await io.MoveToCouplingPositionAsync(profile.CouplingPositionName, ct).ConfigureAwait(false);
                if (!ok)
                    return Fail($"回不到耦合位置「{profile.CouplingPositionName}」");
            }

            var baseline = await ReadPowerAsync(profile, io, null, ct).ConfigureAwait(false);
            if (baseline is null)
                return Fail("读不到功率（检查功率计是否连接/传感器是否启用）");

            var power = baseline.Value;
            var bestSeen = power;
            var bestPositions = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var rounds = 0;
            var converged = false;

            for (var round = 1; round <= Math.Max(1, profile.MaxRounds); round++)
            {
                ct.ThrowIfCancellationRequested();
                rounds = round;

                var roundStartPower = power;
                progress?.Report($"第 {round} 轮爬山（当前 {power:0.###} dB）");

                foreach (var axis in axes)
                {
                    ct.ThrowIfCancellationRequested();

                    var climbed = await ClimbAxisAsync(profile, io, axis, round, progress, ct).ConfigureAwait(false);
                    if (climbed is null)
                    {
                        AutoCoupleLog.Write($"   轴「{axis.Name}」读不到功率，跳过");
                        continue;
                    }

                    steps.Add(climbed);
                    power = climbed.PowerAfterDb;
                    bestPositions[axis.Name] = climbed.BestPosition;
                    bestSeen = Math.Max(bestSeen, power);

                    AutoCoupleLog.Write($"   {climbed.Summary}");
                    progress?.Report($"第 {round} 轮 {climbed.Summary}");
                }

                var roundGain = power - roundStartPower;
                AutoCoupleLog.Write($"   第 {round} 轮结束：功率 {roundStartPower:0.###} → {power:0.###} dB（{roundGain:+0.###;-0.###}）");

                if (Math.Abs(roundGain) < profile.ToleranceDb && round > 1)
                {
                    converged = true;
                    AutoCoupleLog.Write($"   整轮提升 {roundGain:+0.###;-0.###}dB < 收敛阈值 {profile.ToleranceDb:0.###}dB，结束");
                    break;
                }

                // 二次爬山：过程中见过更高功率、但现在掉下来了 → 再爬一轮
                if (bestSeen - power > Math.Max(0, profile.SecondClimbThresholdDb) && round < profile.MaxRounds)
                {
                    AutoCoupleLog.Write($"   二次爬山：见过最高 {bestSeen:0.###}dB，当前 {power:0.###}dB，" +
                                        $"差 {bestSeen - power:0.###}dB > {profile.SecondClimbThresholdDb:0.###}dB，再爬一轮");
                    progress?.Report("二次爬山");
                    continue;
                }

                if (round >= 2 && Math.Abs(roundGain) < profile.ToleranceDb)
                    converged = true;
            }

            var csvPath = profile.LogCsv && steps.Count > 0 ? AutoCoupleLog.SaveCsv(name, steps) : "";
            var message = $"自动耦合完成：功率 {baseline.Value:0.###} → {power:0.###} dB" +
                          $"（提升 {power - baseline.Value:+0.###;-0.###}），{rounds} 轮" +
                          (converged ? "" : "（到最大轮数）") +
                          (csvPath.Length > 0 ? $"，过程已存 {csvPath}" : "");

            AutoCoupleLog.Write($"=== {message}（{watch.ElapsedMilliseconds} ms） ===");

            return new AutoCoupleResult(true, message, baseline.Value, power, rounds, steps, bestPositions, csvPath);
        }
        catch (OperationCanceledException)
        {
            AutoCoupleLog.Write($"=== 自动耦合已取消（{watch.ElapsedMilliseconds} ms，{steps.Count} 条记录） ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(false);
            return new AutoCoupleResult(false, "已取消", 0, 0, 0, steps, new Dictionary<string, double>(), "");
        }
        catch (Exception ex)
        {
            AutoCoupleLog.Write($"=== 自动耦合异常：{ex.GetType().Name} - {ex.Message} ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(false);
            return new AutoCoupleResult(false, $"异常：{ex.GetType().Name} - {ex.Message}", 0, 0, 0, steps,
                new Dictionary<string, double>(), "");
        }
    }

    /// <summary>爬一根轴：粗扫找峰 → 三点抛物线收缩步长。</summary>
    private static async Task<AutoCoupleStep?> ClimbAxisAsync(
        AutoCoupleProfile profile,
        IPowerIo io,
        AutoCoupleAxis axis,
        int round,
        IProgress<string>? progress,
        CancellationToken ct)
    {
        var start = await io.ReadAxisPositionAsync(axis.Name, ct).ConfigureAwait(false);
        if (start is null)
        {
            AutoCoupleLog.Write($"   !!! 读不到轴「{axis.Name}」当前位置");
            return null;
        }

        var before = await ReadPowerAsync(profile, io, null, ct).ConfigureAwait(false);
        if (before is null)
            return null;

        var range = Math.Abs(axis.Range);
        var step = Math.Max(0.01, Math.Abs(axis.Step));
        var minStep = Math.Max(0.001, Math.Abs(axis.MinStep));
        if (range < step)
            range = step;

        // ---- 1) 粗扫：从 start-range 到 start+range，最多 15 点 ----
        var maxPoints = 15;
        var count = Math.Max(3, (int)Math.Floor(2 * range / step) + 1);
        if (count > maxPoints)
        {
            step = 2 * range / (maxPoints - 1);
            count = maxPoints;
        }

        var bestPosition = start.Value;
        double bestPower = before.Value;
        double previousPower = double.NaN;

        for (var i = 0; i < count; i++)
        {
            ct.ThrowIfCancellationRequested();
            if (MotionHub.IsEmergencyStop)
                throw new InvalidOperationException("软件急停已生效");

            var target = start.Value - range + i * step;
            await io.MoveAxisToAsync(axis.Name, target, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);

            var power = await ReadPowerAsync(profile, io, previousPower, ct).ConfigureAwait(false);
            if (power is null)
                continue;

            previousPower = power.Value;

            if (power.Value > bestPower)
            {
                bestPower = power.Value;
                bestPosition = target;
            }
        }

        await io.MoveAxisToAsync(axis.Name, bestPosition, profile.SpeedPps, ct).ConfigureAwait(false);
        await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);

        // ---- 2) 精扫：三点抛物线，步长每轮 ÷2 ----
        var currentStep = Math.Max(minStep, step);
        var position = bestPosition;
        var currentPower = bestPower;
        var iterations = Math.Clamp(profile.MaxRounds + 2, 2, 6);

        for (var iter = 0; iter < iterations && currentStep > minStep * 1.01; iter++)
        {
            ct.ThrowIfCancellationRequested();

            var left = position - currentStep;
            var mid = position;
            var right = position + currentStep;

            var pLeft = await MeasureAtAsync(profile, io, axis, left, ct).ConfigureAwait(false);
            var pMid = await MeasureAtAsync(profile, io, axis, mid, ct).ConfigureAwait(false);
            var pRight = await MeasureAtAsync(profile, io, axis, right, ct).ConfigureAwait(false);

            if (pLeft is null || pMid is null || pRight is null)
                break;

            var vertex = CouplingMath.PeakVertex3(left, pLeft.Value, mid, pMid.Value, right, pRight.Value);
            if (!double.IsNaN(vertex))
                position = Math.Clamp(vertex, left, right);
            else
            {
                // 三点单调：往更亮的一侧走一步
                var bestOf3 = pLeft.Value > pRight.Value
                    ? (Position: left, Power: pLeft.Value)
                    : (Position: right, Power: pRight.Value);
                if (bestOf3.Power <= pMid.Value)
                    break;
                position = bestOf3.Position;
            }

            await io.MoveAxisToAsync(axis.Name, position, profile.SpeedPps, ct).ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);

            var newPower = await ReadPowerAsync(profile, io, currentPower, ct).ConfigureAwait(false);
            if (newPower is null)
                break;

            if (newPower.Value <= currentPower + 1e-6 && currentStep <= minStep * 2.01)
            {
                currentPower = newPower.Value;
                break;
            }

            currentPower = newPower.Value;
            currentStep /= 2;
        }

        progress?.Report($"爬 {axis.Name}：{start.Value:0.###} → {position:0.###}，{before.Value:0.###} → {currentPower:0.###} dB");

        return new AutoCoupleStep(round, axis.Name, start.Value, position, before.Value, currentPower);
    }

    private static async Task<double?> MeasureAtAsync(
        AutoCoupleProfile profile, IPowerIo io, AutoCoupleAxis axis, double target, CancellationToken ct)
    {
        await io.MoveAxisToAsync(axis.Name, target, profile.SpeedPps, ct).ConfigureAwait(false);
        await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);
        return await ReadPowerAsync(profile, io, null, ct).ConfigureAwait(false);
    }

    /// <summary>读功率（dBm）：多次采样取中值；有跳变阈值时对突变点重测一次。</summary>
    private static async Task<double?> ReadPowerAsync(
        AutoCoupleProfile profile, IPowerIo io, double? previous, CancellationToken ct)
    {
        var samples = Math.Max(1, Math.Clamp(profile.Samples, 1, 10));
        var values = new List<double>(samples);

        for (var i = 0; i < samples; i++)
        {
            ct.ThrowIfCancellationRequested();
            var value = await io.ReadPowerDbAsync(ct).ConfigureAwait(false);
            if (value is not null && double.IsFinite(value.Value))
                values.Add(value.Value);

            if (i < samples - 1)
                await Task.Delay(40, ct).ConfigureAwait(false);
        }

        if (values.Count == 0)
            return null;

        values.Sort();
        var median = values[values.Count / 2];

        // 突变剔除：和上一点差太多 → 重测一次，取两次中值
        if (profile.JumpRejectDb > 0 && previous is not null &&
            Math.Abs(median - previous.Value) > profile.JumpRejectDb)
        {
            AutoCoupleLog.Write($"   功率突变 {previous.Value:0.###} → {median:0.###}dB，重测一次");
            var again = await io.ReadPowerDbAsync(ct).ConfigureAwait(false);
            if (again is not null && double.IsFinite(again.Value))
                median = (median + again.Value) / 2;
        }

        return median;
    }

    /// <summary>真实硬件 IO：功率来自传感器（mW → dBm），轴用 MotionHub。</summary>
    private sealed class HardwareAutoCoupleIo : IPowerIo
    {
        private readonly string? _sensorName;

        public HardwareAutoCoupleIo(string? sensorName) => _sensorName = sensorName;

        /// 读取功率 dBm。
        public async Task<double?> ReadPowerDbAsync(CancellationToken ct)
        {
            var sensor = (string.IsNullOrWhiteSpace(_sensorName)
                             ? null
                             : SensorHub.EnabledSensors.FirstOrDefault(s =>
                                 string.Equals(s.Name, _sensorName.Trim(), StringComparison.OrdinalIgnoreCase)))
                         ?? SensorHub.EnabledSensors.FirstOrDefault(s => s.Kind == SensorKinds.Power);

            if (sensor is null)
                return null;

            var reading = await SensorService.ReadAsync(sensor, ct).ConfigureAwait(false);
            if (reading is null || !reading.Ok || !double.IsFinite(reading.Value))
                return null;

            var value = reading.Value;
            // 单位是 mW 时换算 dBm；已经是 dBm 就原样返回
            var unit = (sensor.Unit ?? "").ToLowerInvariant();
            if (unit.Contains("db"))
                return value;

            return value > 0 ? 10 * Math.Log10(value) : -99;
        }

        /// 移动轴到目标位置。
        public async Task MoveAxisToAsync(string axisName, double target, double speedPps, CancellationToken ct)
        {
            var axis = MotionHub.Service.FindAxis(axisName)
                       ?? throw new InvalidOperationException($"轴「{axisName}」不在系统里");

            await WaitIdleAsync(axis.Key, ct).ConfigureAwait(false);

            var current = await ReadAxisPositionAsync(axisName, ct).ConfigureAwait(false);
            if (current is not null && Math.Abs(target - current.Value) < 1)
                return;

            var speed = speedPps > 0 ? speedPps : Math.Max(10, axis.DefaultSpeed > 0 ? axis.DefaultSpeed : 2000);
            var result = await MotionHub.Service.MoveToAsync(axis.Key, target, speed, ct).ConfigureAwait(false);
            if (!result.Success)
                throw new InvalidOperationException(result.Message);

            await WaitIdleAsync(axis.Key, ct).ConfigureAwait(false);
        }

        /// 读取轴当前位置。
        public async Task<double?> ReadAxisPositionAsync(string axisName, CancellationToken ct)
        {
            var axis = MotionHub.Service.FindAxis(axisName);
            if (axis is null)
                return null;

            var (ok, value) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
            return ok ? value : null;
        }

        /// 移动到命名耦合位置。
        public async Task<bool> MoveToCouplingPositionAsync(string name, CancellationToken ct)
        {
            var position = CouplingHub.Find(name);
            if (position is null)
            {
                AutoCoupleLog.Write($"   !!! 找不到耦合位置「{name}」");
                return false;
            }

            foreach (var key in position.AxisTargets.Keys.ToList())
            {
                try
                {
                    await WaitIdleAsync(key, ct).ConfigureAwait(false);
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
                AutoCoupleLog.Write($"   !!! 回耦合位置「{name}」失败：{result.Message}");

            return result.Success;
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
                if (moving.Value)
                    await Task.Delay(20, ct).ConfigureAwait(false);
                else
                    return;
            }

            throw new InvalidOperationException($"轴「{axisKey}」15s 内没停下来");
        }
    }
}
