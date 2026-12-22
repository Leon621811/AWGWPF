namespace AwgWpf.Beam;

/// <summary>
/// 没有 BP209 时用于预览界面的模拟数据源。只在明确点击「演示」时使用，
/// 主界面会显示“演示模式”标识，避免和真实测量混淆。
/// </summary>
public static class BeamSimulator
{
    private const int SampleCount = 480;

    /// 按时间参数生成一帧模拟采集数据。
    public static BeamFrame CreateFrame(double seconds)
    {
        var cx = 55 * Math.Sin(seconds * 0.55);
        var cy = -35 * Math.Cos(seconds * 0.42);
        var sx = 245 + 18 * Math.Sin(seconds * 0.31);
        var sy = 175 + 13 * Math.Cos(seconds * 0.37);

        var x25 = CreateProfile(0, 0, 25, sx, cx, seconds, 0.0);
        var y25 = CreateProfile(1, 1, 25, sy, cy, seconds, 0.8);
        var x5 = CreateProfile(2, 0, 5, sx, cx, seconds, 0.4);
        var y5 = CreateProfile(3, 1, 5, sy, cy, seconds, 1.2);

        var power = 0.85 + 0.08 * Math.Sin(seconds * 0.23);
        var device = CreateDeviceInfo();

        return new BeamFrame(
            DateTime.Now,
            true,
            $"演示模式 · 模拟 {sx * 4:0.0} × {sy * 4:0.0} µm 光斑",
            new[] { x25, y25, x5, y5 },
            power,
            0.021,
            10.0,
            850.0,
            0.135,
            device);
    }

    /// 生成模拟设备信息。
    public static BeamDeviceInfo CreateDeviceInfo() => new(
        ResourceString: "DEMO::BP209",
        InstrumentName: "BP209 (演示)",
        SerialNumber: "DEMO",
        DriverVersion: "演示数据",
        FirmwareVersion: "—",
        WavelengthNm: 850,
        WavelengthMinNm: 200,
        WavelengthMaxNm: 1100,
        DrumSpeedRps: 10,
        DrumSpeedMinRps: 2,
        DrumSpeedMaxRps: 20,
        SampleCount: SampleCount,
        SampleResolutionMicrons: 4.2,
        Slits: new[]
        {
            new BeamSlitInfo(0, true, 9, 25, 0),
            new BeamSlitInfo(1, true, 9, 25, 1),
            new BeamSlitInfo(2, true, 9, 5, 0),
            new BeamSlitInfo(3, true, 9, 5, 1)
        },
        IsSimulated: true);

    private static BeamSlitProfile CreateProfile(
        int index, int orientation, int width, double sigma, double center, double t, double phase)
    {
        var positions = new double[SampleCount];
        var intensities = new double[SampleCount];
        var range = width == 5 ? 900.0 : 1100.0;
        var noise = width == 5 ? 95.0 : 55.0;

        for (var i = 0; i < SampleCount; i++)
        {
            var x = -range + 2 * range * i / (SampleCount - 1.0);
            var gaussian = Math.Exp(-(x - center) * (x - center) / (2 * sigma * sigma));
            // 轻微不对称，让曲线看起来更接近真实测量
            gaussian *= 1 + 0.035 * Math.Sin((x + center) / 160.0 + t * 0.7 + phase);
            var ripple = 0.004 * Math.Sin(x / 13.0 + t * 2.0 + phase);
            var noiseValue = noise * (Math.Sin(i * 12.9898 + t * 5.0 + phase) * 43758.5453 % 1.0);
            positions[i] = x;
            intensities[i] = Math.Max(0, 29000 * gaussian + ripple * 29000 + noiseValue);
        }

        var calc = Measure(positions, intensities);
        return new BeamSlitProfile(
            index, orientation, width, "Slit Scanning",
            positions, intensities, 12.0f, SampleCount, calc);
    }

    private static BeamCalculation Measure(double[] positions, double[] intensities)
    {
        var peakIndex = 0;
        for (var i = 1; i < intensities.Length; i++)
        {
            if (intensities[i] > intensities[peakIndex])
                peakIndex = i;
        }

        var sum = 0.0;
        var weighted = 0.0;
        for (var i = 0; i < intensities.Length; i++)
        {
            sum += intensities[i];
            weighted += intensities[i] * positions[i];
        }

        var centroid = sum > 0 ? weighted / sum : positions[positions.Length / 2];

        var variance = 0.0;
        for (var i = 0; i < intensities.Length; i++)
        {
            var d = positions[i] - centroid;
            variance += intensities[i] * d * d;
        }

        var sigma = sum > 0 ? Math.Sqrt(variance / sum) : 0;
        var peak = intensities[peakIndex];
        var peakPercent = Math.Clamp(peak * 100.0 / 32767.0, 0, 100);

        return new BeamCalculation(
            IsValid: true,
            PeakPosition: positions[peakIndex],
            PeakIntensity: peakPercent,
            CentroidPosition: centroid,
            BeamWidthClip: sigma * 4.0,
            Sigma: sigma,
            GaussianFitDiameter: sigma * 2.0,
            GaussianFitCentroid: centroid,
            GaussianFitPercentage: 98.2);
    }
}
