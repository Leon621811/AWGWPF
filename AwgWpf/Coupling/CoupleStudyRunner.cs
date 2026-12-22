using System.Diagnostics;
using AwgWpf.Beam;
using AwgWpf.Motion;

namespace AwgWpf.Coupling;

/// <summary>
/// 耦合数据采集：在输入 X / 输入 Y / 输入θZ 的不同坐标下采出光数据（功率/峰值/质心/高斯直径/拟合度）
/// 和发散角，用于研究自动耦合算法。结果可导出 / 自动保存 CSV。
/// </summary>
public static class CoupleStudyRunner
{
    /// <summary>一次采集的原始读数（判据源可能缺某些项，用 NaN 表示）。</summary>
    private sealed record RawReading(
        double Power,
        double Peak,
        double CentroidX,
        double CentroidY,
        double GaussDiameterX,
        double GaussDiameterY,
        double FitPercent);

    /// <summary>运行结果。</summary>
    public sealed record RunResult(
        bool Ok,
        string Message,
        IReadOnlyList<CoupleStudyPoint> Points,
        string CsvPath);

    /// 执行耦合工艺研究/标定流程。
    public static async Task<RunResult> RunAsync(
        CoupleStudyProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        IBeamSpotFindIo? io = null)
    {
        var watch = Stopwatch.StartNew();
        var points = new List<CoupleStudyPoint>();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "（未命名）" : profile.Name;

        RunResult Fail(string message)
        {
            CoupleStudyLog.Write($"!!! {message}");
            return new RunResult(false, message, points, "");
        }

        if (!MachineOperationCoordinator.TryAcquire("耦合数据采集", MachineOperationKind.Automation,
                out var operation, out var busyReason))
            return Fail(busyReason);
        using var operationScope = operation!;
        var usingHardware = io is null;

        if (!profile.Enabled)
            return Fail($"方案「{name}」已停用");

        if (profile.XStep <= 0 || profile.YStep <= 0 || profile.ThetaStep <= 0)
            return Fail("步距必须大于 0");

        io ??= new HardwareCoupleStudyIo();

        CoupleStudyLog.Write($"=== 采集「{name}」开始：{profile.Describe()} ===");

        try
        {
            if (profile.UseCouplingPosition)
            {
                progress?.Report($"回耦合位置「{profile.CouplingPositionName}」");
                var ok = await io.MoveToCouplingPositionAsync(profile.CouplingPositionName, ct).ConfigureAwait(false);
                if (!ok)
                    return Fail($"回不到耦合位置「{profile.CouplingPositionName}」");

                CoupleStudyLog.Write($"   已回到耦合位置「{profile.CouplingPositionName}」");
            }

            // 采集轴顺序：二维时外层 Y、内层 X（扫完一行再换行）
            switch (profile.Mode)
            {
                case 1:
                {
                    var axisName = profile.ScanAxis switch
                    {
                        1 => profile.InputYAxis,
                        2 => profile.ThetaZAxis,
                        _ => profile.InputXAxis
                    };
                    var range = profile.ScanAxis switch
                    {
                        1 => profile.YRange,
                        2 => profile.ThetaRange,
                        _ => profile.XRange
                    };
                    var step = profile.ScanAxis switch
                    {
                        1 => profile.YStep,
                        2 => profile.ThetaStep,
                        _ => profile.XStep
                    };

                    var center = await io.ReadAxisPositionAsync(axisName, ct).ConfigureAwait(false) ?? 0;
                    var count = Math.Max(2, (int)Math.Floor(2 * range / step) + 1);
                    count = Math.Min(count, 400);   // 安全上限

                    for (var i = 0; i < count; i++)
                    {
                        ct.ThrowIfCancellationRequested();
                        var target = center - range + i * step;
                        progress?.Report($"扫 {profile.ScanAxisText} {target:0.###}（{i + 1}/{count}）");

                        await io.MoveAxisToAsync(axisName, target, profile.SpeedPps, ct).ConfigureAwait(false);
                        await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);

                        var point = await MeasurePointAsync(profile, io, $"一维-{profile.ScanAxisText}", ct).ConfigureAwait(false);
                        if (point is not null)
                        {
                            points.Add(point);
                            progress?.Report($"已采 {points.Count} 点");
                        }
                    }

                    break;
                }

                case 2:
                {
                    var xCenter = await io.ReadAxisPositionAsync(profile.InputXAxis, ct).ConfigureAwait(false) ?? 0;
                    var yCenter = await io.ReadAxisPositionAsync(profile.InputYAxis, ct).ConfigureAwait(false) ?? 0;

                    var xCount = Math.Max(2, (int)Math.Floor(2 * profile.XRange / profile.XStep) + 1);
                    var yCount = Math.Max(2, (int)Math.Floor(2 * profile.YRange / profile.YStep) + 1);
                    if ((long)xCount * yCount > 400)
                    {
                        var scale = Math.Sqrt(400.0 / (xCount * yCount));
                        xCount = Math.Max(2, (int)(xCount * scale));
                        yCount = Math.Max(2, (int)(yCount * scale));
                    }

                    for (var yi = 0; yi < yCount; yi++)
                    {
                        var y = yCenter - profile.YRange + yi * profile.YStep;
                        await io.MoveAxisToAsync(profile.InputYAxis, y, profile.SpeedPps, ct).ConfigureAwait(false);

                        for (var xi = 0; xi < xCount; xi++)
                        {
                            ct.ThrowIfCancellationRequested();
                            var x = xCenter - profile.XRange + xi * profile.XStep;
                            progress?.Report($"网格 X={x:0.#} Y={y:0.#}（{yi * xCount + xi + 1}/{xCount * yCount}）");

                            await io.MoveAxisToAsync(profile.InputXAxis, x, profile.SpeedPps, ct).ConfigureAwait(false);
                            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);

                            var point = await MeasurePointAsync(profile, io, "二维网格", ct).ConfigureAwait(false);
                            if (point is not null)
                                points.Add(point);
                        }
                    }

                    break;
                }

                default:
                {
                    progress?.Report("单点采集");
                    var point = await MeasurePointAsync(profile, io, "单点", ct).ConfigureAwait(false);
                    if (point is not null)
                        points.Add(point);
                    break;
                }
            }

            var csvPath = "";
            if (points.Count > 0)
            {
                csvPath = CoupleStudyCsv.AppendRun(name, points);
                CoupleStudyLog.Write($"   数据已保存：{csvPath}（{points.Count} 点）");
            }

            var message = points.Count > 0
                ? $"采集完成：{points.Count} 点（{watch.ElapsedMilliseconds} ms）" +
                  (profile.MeasureDivergence ? "，含发散角" : "")
                : "采集完成，但没有有效数据（检查功率计/光斑仪是否连着、光是否够强）";

            CoupleStudyLog.Write($"=== {message} ===");
            return new RunResult(points.Count > 0, message, points, csvPath);
        }
        catch (OperationCanceledException)
        {
            CoupleStudyLog.Write($"=== 采集已取消（{watch.ElapsedMilliseconds} ms，{points.Count} 点） ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(false);
            return new RunResult(false, "已取消", points, "");
        }
        catch (Exception ex)
        {
            CoupleStudyLog.Write($"=== 采集异常：{ex.GetType().Name} - {ex.Message} ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(false);
            return new RunResult(false, $"异常：{ex.GetType().Name} - {ex.Message}", points, "");
        }
    }

    /// <summary>采一个点：功率 + 光斑 (+ 可选发散角)。</summary>
    private static async Task<CoupleStudyPoint?> MeasurePointAsync(
        CoupleStudyProfile profile, IBeamSpotFindIo io, string source, CancellationToken ct)
    {
        var samples = Math.Max(1, Math.Clamp(profile.Samples, 1, 10));
        var powers = new List<double>();
        var peaks = new List<double>();
        var centroidsX = new List<double>();
        var centroidsY = new List<double>();
        var diametersX = new List<double>();
        var diametersY = new List<double>();
        var fits = new List<double>();

        for (var i = 0; i < samples; i++)
        {
            ct.ThrowIfCancellationRequested();

            if (profile.ReadPower)
            {
                var power = await io.ReadPowerAsync(profile.PowerSensorName, ct).ConfigureAwait(false);
                if (power is not null && double.IsFinite(power.Value))
                    powers.Add(power.Value);
            }

            if (profile.ReadSpot)
            {
                var spot = await io.ReadSpotAsync(ct).ConfigureAwait(false);
                if (spot is not null)
                {
                    peaks.Add(spot.Value.Peak);
                    centroidsX.Add(spot.Value.CentroidX);
                    centroidsY.Add(spot.Value.CentroidY);
                    diametersX.Add(spot.Value.WidthX);
                    diametersY.Add(spot.Value.WidthY);
                    fits.Add(spot.Value.GaussFitPercent <= 1 ? spot.Value.GaussFitPercent * 100 : spot.Value.GaussFitPercent);
                }
            }

            if (i < samples - 1)
                await Task.Delay(40, ct).ConfigureAwait(false);
        }

        if (powers.Count == 0 && peaks.Count == 0)
            return null;

        var reading = new RawReading(
            Median(powers), Median(peaks), Median(centroidsX), Median(centroidsY),
            Median(diametersX), Median(diametersY), Median(fits));

        double divergenceX = 0, divergenceY = 0;
        if (profile.MeasureDivergence && reading.CentroidX is not double.NaN && !double.IsNaN(reading.CentroidX))
        {
            var far = await MeasureFarAsync(profile, io, ct).ConfigureAwait(false);
            if (far is not null)
            {
                var distanceMm = Math.Max(0.01, profile.FarDistanceMm);
                divergenceX = Math.Abs(far.CentroidX - reading.CentroidX) / distanceMm;
                divergenceY = Math.Abs(far.CentroidY - reading.CentroidY) / distanceMm;
            }
        }

        var xPos = await io.ReadAxisPositionAsync(profile.InputXAxis, ct).ConfigureAwait(false) ?? double.NaN;
        var yPos = await io.ReadAxisPositionAsync(profile.InputYAxis, ct).ConfigureAwait(false) ?? double.NaN;
        var thetaPos = await io.ReadAxisPositionAsync(profile.ThetaZAxis, ct).ConfigureAwait(false) ?? double.NaN;

        return new CoupleStudyPoint(DateTime.Now, source, xPos, yPos, thetaPos,
            reading.Power, reading.Peak, reading.CentroidX, reading.CentroidY,
            reading.GaussDiameterX, reading.GaussDiameterY, reading.FitPercent,
            divergenceX, divergenceY)
        {
            MeasureDivergenceEnabled = profile.MeasureDivergence
        };
    }

    /// <summary>把远场轴挪 FarDistanceMm 后读一次光斑，再挪回来。</summary>
    private static async Task<RawReading?> MeasureFarAsync(
        CoupleStudyProfile profile, IBeamSpotFindIo io, CancellationToken ct)
    {
        var farAxis = profile.FarAxis;
        if (string.IsNullOrWhiteSpace(farAxis))
            return null;

        var start = await io.ReadAxisPositionAsync(farAxis, ct).ConfigureAwait(false);
        if (start is null)
            return null;

        try
        {
            await io.MoveAxisToAsync(farAxis, start.Value + profile.FarDistanceMm * 1000, profile.FarSpeedPps, ct)
                .ConfigureAwait(false);
            await Task.Delay(Math.Clamp(profile.SettleMs, 0, 3000), ct).ConfigureAwait(false);

            var spot = await io.ReadSpotAsync(ct).ConfigureAwait(false);
            if (spot is null)
                return null;

            return new RawReading(0, spot.Value.Peak, spot.Value.CentroidX, spot.Value.CentroidY,
                spot.Value.WidthX, spot.Value.WidthY,
                spot.Value.GaussFitPercent <= 1 ? spot.Value.GaussFitPercent * 100 : spot.Value.GaussFitPercent);
        }
        finally
        {
            try
            {
                await io.MoveAxisToAsync(farAxis, start.Value, profile.FarSpeedPps, ct).ConfigureAwait(false);
            }
            catch
            {
                // 挪不回来不掩盖采集结果
            }
        }
    }

    /// <summary>按显示名/段名找轴（和页面里选的名字一致）。</summary>
    private static AwgWpf.Motor.AxisConfig? FindAxis(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;

        var norm = name.Trim();
        return MotionHub.Axes.FirstOrDefault(a =>
                   string.Equals(a.DisplayName, norm, StringComparison.OrdinalIgnoreCase))
               ?? MotionHub.Axes.FirstOrDefault(a =>
                   string.Equals(a.Key, norm, StringComparison.OrdinalIgnoreCase));
    }

    private static double Median(IEnumerable<double> values) => CouplingMath.Median(values);

    /// <summary>真实硬件实现。</summary>
    private sealed class HardwareCoupleStudyIo : IBeamSpotFindIo
    {
        public async Task MoveAxisToAsync(string axisName, double target, double speedPps, CancellationToken ct)
        {
            var axis = FindAxis(axisName);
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
            var axis = FindAxis(axisName);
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

        /// 读取功率传感器。
        public async Task<double?> ReadPowerAsync(string sensorName, CancellationToken ct)
        {
            var sensor = AwgWpf.Sensor.SensorHub.EnabledSensors.FirstOrDefault(s => s.Kind == AwgWpf.Sensor.SensorKinds.Power);
            if (sensor is null)
                return null;

            var reading = await AwgWpf.Sensor.SensorService.ReadAsync(sensor, ct).ConfigureAwait(false);
            return reading is not null && reading.Ok ? reading.Value : null;
        }

        /// 切换光开关（研究流程无需切通道，直接返回完成）。
        public Task SwitchChannelAsync(int channel, CancellationToken ct) => Task.CompletedTask;

        public async Task<bool> MoveToCouplingPositionAsync(string name, CancellationToken ct)
        {
            var position = CouplingHub.Find(name);
            if (position is null)
            {
                CoupleStudyLog.Write($"   !!! 找不到耦合位置「{name}」");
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
                CoupleStudyLog.Write($"   !!! 回耦合位置「{name}」失败：{result.Message}");

            return result.Success;
        }

        public Task<bool> SaveCouplingPositionAsync(string name, IReadOnlyList<string> axisKeys, CancellationToken ct)
            => Task.FromResult(false);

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
