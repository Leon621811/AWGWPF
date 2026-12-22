using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AwgWpf.Beam;

public enum BeamColorMapKind
{
    Rainbow,
    Gray
}

/// <summary>从一帧测量里提取出来、可直接绑定到界面的显示数据。</summary>
public sealed class BeamPresentation
{
    /// 空展示数据单例（无图像、空指标）。
    public static BeamPresentation Empty { get; } = new();

    /// 主视图的 2D 光斑纹理。
    public BitmapSource? Texture { get; init; }

    /// <summary>
    /// 光斑附近的高分辨率纹理（全孔径 1.2 µm 采样，动态窗口）。
    /// 主 Texture 覆盖 ±4500 µm 全景；放大查看时用 DetailTexture，避免 256 像素全景纹理放大后发虚。
    /// </summary>
    public BitmapSource? DetailTexture { get; init; }

    /// 局部放大视图 X 下限（μm）。
    public double DetailXMin { get; init; }

    /// 局部放大视图 X 上限（μm）。
    public double DetailXMax { get; init; }

    /// 局部放大视图 Y 下限（μm）。
    public double DetailYMin { get; init; }

    /// 局部放大视图 Y 上限（μm）。
    public double DetailYMax { get; init; }

    /// <summary>3D 用的光斑细节曲面（192×192，覆盖 DetailX/Y 范围）。</summary>
    public double[,] DetailSurface { get; init; } = new double[0, 0];

    /// 伪彩颜色表名称。
    public BeamColorMapKind ColorMap { get; init; } = BeamColorMapKind.Rainbow;

    /// 主视图 X 范围下限（μm）。
    public double XMin { get; init; }

    /// 主视图 X 范围上限（μm）。
    public double XMax { get; init; }

    /// 主视图 Y 范围下限（μm）。
    public double YMin { get; init; }

    /// 主视图 Y 范围上限（μm）。
    public double YMax { get; init; }

    /// 主视图光标 X 位置（μm）。
    public double MarkerX { get; init; }

    /// 主视图光标 Y 位置（μm）。
    public double MarkerY { get; init; }

    /// <summary>表格“强度中心 X/Y”的十字标记（与峰值分开显示）。</summary>
    public double CenterMarkerX { get; init; }

    /// 光束质心标记 Y（μm）。
    public double CenterMarkerY { get; init; }

    /// X 方向扫描位置数组（μm）。
    public double[] XPositions { get; init; } = Array.Empty<double>();

    /// X 方向扫描强度数组。
    public double[] XValues { get; init; } = Array.Empty<double>();

    /// Y 方向扫描位置数组（μm）。
    public double[] YPositions { get; init; } = Array.Empty<double>();

    /// Y 方向扫描强度数组。
    public double[] YValues { get; init; } = Array.Empty<double>();

    /// X 扫描曲线光标位置。
    public double XMarker { get; init; }

    /// Y 扫描曲线光标位置。
    public double YMarker { get; init; }

    /// <summary>3D 曲面高度，已归一化到 0~1。</summary>
    public double[,] Surface { get; init; } = new double[0, 0];

    /// X 方向的狭缝扫描曲线。
    public BeamSlitProfile? XProfile { get; init; }

    /// Y 方向的狭缝扫描曲线。
    public BeamSlitProfile? YProfile { get; init; }

    /// 光束指标（宽度/峰值/质心等）。
    public BeamMetrics Metrics { get; init; } = BeamMetrics.Empty;

    /// 是否已有可显示的光斑图像。
    public bool HasImage => Texture is not null;
}

/// <summary>一帧光束参数（已经按 4σ/13.5% 等定义换算好）。</summary>
public sealed record BeamMetrics(
    bool Valid,
    double FourSigmaX,
    double FourSigmaY,
    double Ellipticity4Sigma,
    double PeakX,
    double PeakY,
    double CentroidX,
    double CentroidY,
    double AdSaturation,
    double PowerDbm,
    double PowerMw,
    double PowerSaturation,
    double ClipWidthX,
    double ClipWidthY,
    double EllipticityClip,
    double MinorEllipse,
    double MajorEllipse,
    double GaussianFitX,
    double GaussianFitY,
    double GaussianFitPercentageX,
    double GaussianFitPercentageY,
    string Warning)
{
    public static BeamMetrics Empty { get; } = new(
        false, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
        double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN,
        double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, double.NaN, "");
}

public static class BeamColors
{
    /// 按伪彩方案把数值映射成颜色。
    public static Color Get(double value, BeamColorMapKind kind)
    {
        var v = double.IsNaN(value) ? 0 : Math.Clamp(value, 0, 1);

        if (kind == BeamColorMapKind.Gray)
        {
            var g = (byte)Math.Round(v * 255);
            return Color.FromRgb(g, g, g);
        }

        // 近似的“彩虹”色表：黑→蓝→青→绿→黄→红→白，和 Thorlabs Beam 的 Rainbow 观感一致
        var stops = new (double Pos, byte R, byte G, byte B)[]
        {
            (0.00, 0, 0, 12),
            (0.12, 0, 0, 140),
            (0.28, 0, 80, 255),
            (0.42, 0, 220, 255),
            (0.56, 60, 255, 80),
            (0.70, 255, 240, 0),
            (0.85, 255, 60, 0),
            (1.00, 255, 255, 255)
        };

        for (var i = 0; i < stops.Length - 1; i++)
        {
            var a = stops[i];
            var b = stops[i + 1];
            if (v < a.Pos || v > b.Pos)
                continue;

            var t = (v - a.Pos) / (b.Pos - a.Pos);
            return Color.FromRgb(
                (byte)Math.Round(a.R + (b.R - a.R) * t),
                (byte)Math.Round(a.G + (b.G - a.G) * t),
                (byte)Math.Round(a.B + (b.B - a.B) * t));
        }

        return Colors.White;
    }

    /// 解析伪彩方案名称。
    public static BeamColorMapKind ParseMap(string? name)
        => string.Equals(name, "Gray", StringComparison.OrdinalIgnoreCase) ? BeamColorMapKind.Gray : BeamColorMapKind.Rainbow;
}

public static class BeamPresentationBuilder
{
    private const int ImageSize = 512;
    private const int SurfaceSize = 96;
    private const int DetailSize = 768;
    private const int DetailSurfaceSize = 192;

    /// <summary>BP209 原始 0~9000 µm 坐标的探测器中心。</summary>
    private const double SensorCenterMicrons = 4500.0;

    /// <summary>2D 重建的底部限幅：低于峰值 1% 的归一化强度当噪声置 0（官方 2D 也做 bottom clip）。</summary>
    private const double BottomClip = 0.01;

    /// <summary>
    /// 归一化时的最小分母（AD 数字量）。没有光斑时不要用噪声最大值把整幅图拉满，
    /// 否则底噪会变成满屏彩色；用固定底噪尺度后，关光就是官方那种低强度底噪。
    /// </summary>
    private const double MinNormalizationDigits = 300.0;

    /// 从一帧采集数据构建展示对象（含纹理、曲线、指标）。
    public static BeamPresentation Build(
        BeamFrame frame, int slitWidthMicrons, BeamColorMapKind map, double displayRangeMicrons = 0)
    {
        var xProfile = frame.FindProfile(slitWidthMicrons, 0);
        var yProfile = frame.FindProfile(slitWidthMicrons, 1);

        if (xProfile is null || yProfile is null || !xProfile.HasData || !yProfile.HasData)
            return new BeamPresentation();

        // 只有确实有光斑（>2% AD）时才把图像峰值拉到 1；无光斑/底噪保持低强度。
        var normalizePeak = Math.Max(
            xProfile.Calculation.PeakIntensity,
            yProfile.Calculation.PeakIntensity) >= 2.0;


        // 驱动给的 SlitSamplesPositions 是“相对第一个采样点”的局部坐标；
        // 计算结果里的 CentroidPos/PeakPosition 是带参考位置的绝对坐标。
        // 2D/3D 必须平移到绝对坐标，否则光斑仪移动后显示会留在 0 附近。
        xProfile = ToAbsolutePosition(xProfile);
        yProfile = ToAbsolutePosition(yProfile);

        double xMin, xMax, yMin, yMax;
        if (displayRangeMicrons > 0)
        {
            var range = Math.Clamp(displayRangeMicrons, 500, 10000);
            xMin = -range;
            xMax = range;
            yMin = -range;
            yMax = range;
        }
        else
        {
            (xMin, xMax) = Bounds(xProfile);
            (yMin, yMax) = Bounds(yProfile);

            // 全孔径即使设置里选了“自动范围”，也固定成官方 ±4500 坐标。
            // 否则自动边界可能落在 0~9000 这类非对称区间，1× 视图中心不是 0，
            // 十字线看起来会跑到 X 正方向；8× 以光标为中心又看不出来。
            if (xMax - xMin > 7000)
            {
                xMin = -SensorCenterMicrons;
                xMax = SensorCenterMicrons;
            }

            if (yMax - yMin > 7000)
            {
                yMin = -SensorCenterMicrons;
                yMax = SensorCenterMicrons;
            }
        }

        if (xMax <= xMin)
        {
            xMin -= 500;
            xMax += 500;
        }

        if (yMax <= yMin)
        {
            yMin -= 500;
            yMax += 500;
        }

        var xs = Resample(xProfile, xMin, xMax, ImageSize);
        var ys = Resample(yProfile, yMin, yMax, ImageSize);

        // 扫描缝只有 X/Y 两个正交投影；按可分离光斑重建 2D 分布 I(x,y)=Ix(x)*Iy(y)。
        var max = 0.0;
        var grid = new double[ImageSize, ImageSize];
        for (var j = 0; j < ImageSize; j++)
        {
            for (var i = 0; i < ImageSize; i++)
            {
                var z = xs[i] * ys[j];
                grid[j, i] = z;
                if (z > max)
                    max = z;
            }
        }

        if (max <= 1e-12)
            max = 1;

        // 只有明显光斑时才把峰值拉到 1；没有光斑的底噪保持低强度，不要满屏彩色。
        if (normalizePeak && max > 0.05)
        {
            for (var j = 0; j < ImageSize; j++)
                for (var i = 0; i < ImageSize; i++)
                    grid[j, i] /= max;
        }

        var texture = CreateBitmap(grid, map);

        var xCalc = xProfile.Calculation;
        var yCalc = yProfile.Calculation;
        var sigmaX = ResolveSigma(xProfile, xCalc);
        var sigmaY = ResolveSigma(yProfile, yCalc);
        var w4x = sigmaX * 4;
        var w4y = sigmaY * 4;
        var clipX = xCalc.BeamWidthClip > 0 ? xCalc.BeamWidthClip : w4x;
        var clipY = yCalc.BeamWidthClip > 0 ? yCalc.BeamWidthClip : w4y;
        var ell4 = Ellipticity(w4x, w4y);
        var ellClip = Ellipticity(clipX, clipY);
        var minor = Math.Min(clipX, clipY);
        var major = Math.Max(clipX, clipY);

        var peakX = xCalc.PeakPosition;
        var peakY = yCalc.PeakPosition;
        var centroidX = xCalc.CentroidPosition;
        var centroidY = yCalc.CentroidPosition;
        if (!double.IsFinite(peakX) || Math.Abs(peakX) < 1e-9)
            peakX = WeightedPeak(xProfile);
        if (!double.IsFinite(peakY) || Math.Abs(peakY) < 1e-9)
            peakY = WeightedPeak(yProfile);
        if (!double.IsFinite(centroidX) || Math.Abs(centroidX) < 1e-9)
            centroidX = WeightedCentroid(xProfile);
        if (!double.IsFinite(centroidY) || Math.Abs(centroidY) < 1e-9)
            centroidY = WeightedCentroid(yProfile);

        var adSat = Math.Max(xCalc.PeakIntensity, yCalc.PeakIntensity);
        var powerDbm = frame.PowerDbm;
        var warning = BuildWarning(frame, adSat);

        // 2D 十字光标用“显示曲线”的质心，和已经做过滚动平均的纹理保持一致；
        // 计算表仍用驱动当前帧的 CentroidPosition，避免光标比光斑跳得快。
        var displayCentroidX = WeightedCentroid(xProfile);
        var displayCentroidY = WeightedCentroid(yProfile);
        if (!double.IsFinite(displayCentroidX))
            displayCentroidX = centroidX;
        if (!double.IsFinite(displayCentroidY))
            displayCentroidY = centroidY;

        var detail = BuildDetailTexture(
            xProfile, yProfile, displayCentroidX, displayCentroidY, clipX, clipY, map);

        var metrics = new BeamMetrics(
            true,
            w4x, w4y, ell4,
            peakX, peakY,
            centroidX, centroidY,
            adSat,
            powerDbm, frame.PowerMw, frame.PowerSaturation * 100,
            clipX, clipY, ellClip, minor, major,
            xCalc.GaussianFitDiameter, yCalc.GaussianFitDiameter,
            xCalc.GaussianFitPercentage, yCalc.GaussianFitPercentage,
            warning);

        return new BeamPresentation
        {
            Texture = texture,
            ColorMap = map,
            XMin = xMin,
            XMax = xMax,
            YMin = yMin,
            YMax = yMax,
            DetailTexture = detail.Texture,
            DetailSurface = detail.Surface,
            DetailXMin = detail.XMin,
            DetailXMax = detail.XMax,
            DetailYMin = detail.YMin,
            DetailYMax = detail.YMax,
            MarkerX = peakX,
            MarkerY = peakY,
            CenterMarkerX = centroidX,
            CenterMarkerY = centroidY,
            XPositions = UniformPositions(xMin, xMax, ImageSize),
            XValues = xs,
            YPositions = UniformPositions(yMin, yMax, ImageSize),
            YValues = ys,
            XMarker = peakX,
            YMarker = peakY,
            Surface = Downsample(grid, SurfaceSize),
            XProfile = xProfile,
            YProfile = yProfile,
            Metrics = metrics
        };
    }

    private static (double Min, double Max) Bounds(BeamSlitProfile profile)
    {
        var min = double.PositiveInfinity;
        var max = double.NegativeInfinity;
        foreach (var p in profile.Positions)
        {
            if (!double.IsFinite(p))
                continue;
            if (p < min) min = p;
            if (p > max) max = p;
        }

        if (!double.IsFinite(min) || !double.IsFinite(max))
            return (-1000, 1000);
        return (min, max);
    }

    private static double[] UniformPositions(double min, double max, int count)
    {
        var result = new double[count];
        for (var i = 0; i < count; i++)
            result[i] = min + (max - min) * i / (count - 1.0);
        return result;
    }

    /// <summary>把狭缝曲线插值到等间距网格并归一化到 0~1。</summary>
    private static double[] Resample(BeamSlitProfile profile, double min, double max, int count)
    {
        var positions = profile.Positions;
        var values = profile.Intensities;
        var n = Math.Min(positions.Length, values.Length);
        if (n < 2)
            return new double[count];

        // 采样点可能按位置反向排列，先按位置排序（只复制索引）
        var order = Enumerable.Range(0, n).OrderBy(i => positions[i]).ToArray();
        var resampled = new double[count];
        var maxValue = 0.0;

        for (var i = 0; i < count; i++)
        {
            var x = min + (max - min) * i / (count - 1.0);
            var value = Interpolate(positions, values, order, x);
            if (value < 0 || !double.IsFinite(value))
                value = 0;
            resampled[i] = value;
            if (value > maxValue)
                maxValue = value;
        }

        if (maxValue > 1e-12)
        {
            // 不用本帧噪声最大值当分母，否则关光后底噪会被放大到满屏彩色；
            // 用固定最小 AD 尺度，关光时保留低强度底噪，光斑仍按真实峰值归一化。
            var scale = Math.Max(maxValue, MinNormalizationDigits);
            for (var i = 0; i < count; i++)
            {
                var normalized = resampled[i] / scale;
                // 官方 2D 重建会做“底部限幅”，把归一化后的低强度噪声压成 0，
                // 否则轴移开/信号变弱时噪声会被当成峰，整幅图看起来乱跳。
                resampled[i] = normalized < BottomClip ? 0 : normalized;
            }
        }
        else
        {
            // 没有有效信号时不要拿噪声当图像
            for (var i = 0; i < count; i++)
                resampled[i] = 0;
        }

        return resampled;
    }

    private static double Interpolate(double[] positions, double[] values, int[] order, double x)
    {
        // 二分查找 x 所在的区间
        var lo = 0;
        var hi = order.Length - 1;
        if (x <= positions[order[0]])
            return x < positions[order[0]] - 1e-6 ? 0 : Math.Max(0, values[order[0]]);
        if (x >= positions[order[hi]])
            return x > positions[order[hi]] + 1e-6 ? 0 : Math.Max(0, values[order[hi]]);

        while (hi - lo > 1)
        {
            var mid = (lo + hi) / 2;
            if (positions[order[mid]] <= x)
                lo = mid;
            else
                hi = mid;
        }

        var x0 = positions[order[lo]];
        var x1 = positions[order[hi]];
        if (Math.Abs(x1 - x0) < 1e-9)
            return Math.Max(0, values[order[lo]]);

        var t = (x - x0) / (x1 - x0);
        var y0 = values[order[lo]];
        var y1 = values[order[hi]];
        return Math.Max(0, y0 + (y1 - y0) * t);
    }

    /// <summary>
    /// 在光斑周围生成 512×512 的细节纹理。全孔径数据本身有 7500 个 1.2 µm 采样点，
    /// 只是全景 256 纹理每个像素约 35 µm；单独生成光斑附近窗口后，放大时就不会是马赛克。
    /// </summary>
    private static (BitmapSource? Texture, double[,] Surface, double XMin, double XMax, double YMin, double YMax)
        BuildDetailTexture(
            BeamSlitProfile xProfile,
            BeamSlitProfile yProfile,
            double centerX,
            double centerY,
            double clipX,
            double clipY,
            BeamColorMapKind map)
    {
        var half = Math.Clamp(Math.Max(clipX, clipY) * 3.0, 650.0, 2000.0);
        // 细节窗口保持完整半宽，中心夹在传感器范围内；否则光斑靠近 4500 时窗口会被裁短，
        // 8× 视图可能超出细节纹理而退回粗糙全景。
        var detailCenterX = Math.Clamp(centerX, -SensorCenterMicrons + half, SensorCenterMicrons - half);
        var detailCenterY = Math.Clamp(centerY, -SensorCenterMicrons + half, SensorCenterMicrons - half);
        var xMin = detailCenterX - half;
        var xMax = detailCenterX + half;
        var yMin = detailCenterY - half;
        var yMax = detailCenterY + half;
        if (xMax - xMin < 50 || yMax - yMin < 50)
            return (null, new double[0, 0], 0, 0, 0, 0);

        var xs = Resample(xProfile, xMin, xMax, DetailSize);
        var ys = Resample(yProfile, yMin, yMax, DetailSize);
        var grid = new double[DetailSize, DetailSize];
        var max = 0.0;
        for (var j = 0; j < DetailSize; j++)
        {
            for (var i = 0; i < DetailSize; i++)
            {
                var z = xs[i] * ys[j];
                grid[j, i] = z;
                if (z > max)
                    max = z;
            }
        }

        if (max <= 1e-12)
            return (null, new double[0, 0], 0, 0, 0, 0);

        // 同全景：无光斑底噪不要拉满
        var normalizePeak = Math.Max(
            xProfile.Calculation.PeakIntensity,
            yProfile.Calculation.PeakIntensity) >= 2.0;
        if (normalizePeak && max > 0.05)
        {
            for (var j = 0; j < DetailSize; j++)
                for (var i = 0; i < DetailSize; i++)
                    grid[j, i] /= max;
        }

        return (CreateBitmap(grid, map), Downsample(grid, DetailSurfaceSize), xMin, xMax, yMin, yMax);
    }

    private static BitmapSource CreateBitmap(double[,] grid, BeamColorMapKind map)
    {
        var height = grid.GetLength(0);
        var width = grid.GetLength(1);
        var pixels = new byte[width * height * 4];
        var stride = width * 4;

        for (var y = 0; y < height; y++)
        {
            var row = height - 1 - y; // WPF 位图第 0 行在顶部；Y 轴向上
            for (var x = 0; x < width; x++)
            {
                var color = BeamColors.Get(grid[row, x], map);
                var i = y * stride + x * 4;
                pixels[i + 0] = color.B;
                pixels[i + 1] = color.G;
                pixels[i + 2] = color.R;
                pixels[i + 3] = 255;
            }
        }

        var bitmap = BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static double[,] Downsample(double[,] source, int size)
    {
        var h = source.GetLength(0);
        var w = source.GetLength(1);
        var result = new double[size, size];
        for (var y = 0; y < size; y++)
        {
            var sy = (int)((long)y * (h - 1) / (size - 1));
            for (var x = 0; x < size; x++)
            {
                var sx = (int)((long)x * (w - 1) / (size - 1));
                result[y, x] = source[sy, sx];
            }
        }

        return result;
    }

    private static double ResolveSigma(BeamSlitProfile profile, BeamCalculation calc)
    {
        if (calc.IsValid && calc.Sigma > 0 && double.IsFinite(calc.Sigma))
            return calc.Sigma;

        var sigma = WeightedSigma(profile);
        return sigma > 0 ? sigma : 0;
    }

    private static double WeightedSigma(BeamSlitProfile profile)
    {
        var n = Math.Min(profile.Positions.Length, profile.Intensities.Length);
        if (n == 0)
            return 0;

        var sum = 0.0;
        var weighted = 0.0;
        for (var i = 0; i < n; i++)
        {
            var v = Math.Max(0, profile.Intensities[i]);
            sum += v;
            weighted += v * profile.Positions[i];
        }

        if (sum <= 1e-12)
            return 0;

        var center = weighted / sum;
        var variance = 0.0;
        for (var i = 0; i < n; i++)
        {
            var d = profile.Positions[i] - center;
            variance += Math.Max(0, profile.Intensities[i]) * d * d;
        }

        return Math.Sqrt(variance / sum);
    }

    private static double WeightedCentroid(BeamSlitProfile profile)
    {
        var n = Math.Min(profile.Positions.Length, profile.Intensities.Length);
        var sum = 0.0;
        var weighted = 0.0;
        for (var i = 0; i < n; i++)
        {
            var v = Math.Max(0, profile.Intensities[i]);
            sum += v;
            weighted += v * profile.Positions[i];
        }

        return sum > 1e-12 ? weighted / sum : 0;
    }

    /// <summary>
    /// 把驱动“相对采样点”的局部曲线平移到官方坐标。
    /// 直接让曲线峰位对齐表格的 PeakPosition：无论驱动局部起點、X/Y 方向、ROI 如何，
    /// 2D 光斑峰和表格峰值必定落在同一坐标；不再依赖质心标定，避免两者差几百微米。
    /// </summary>
    private static BeamSlitProfile ToAbsolutePosition(BeamSlitProfile profile)
    {
        var n = profile.Positions.Length;
        if (n < 2)
            return profile;

        var calc = profile.Calculation;
        if (!calc.IsValid || !double.IsFinite(calc.PeakPosition))
            return profile;

        var localPeak = WeightedPeak(profile);
        if (!double.IsFinite(localPeak))
            return profile;

        var offset = calc.PeakPosition - localPeak;
        if (Math.Abs(offset) < 0.001)
            return profile;

        var shifted = new double[n];
        for (var i = 0; i < n; i++)
            shifted[i] = profile.Positions[i] + offset;
        return profile with { Positions = shifted };
    }

    private static double WeightedPeak(BeamSlitProfile profile)
    {
        var n = Math.Min(profile.Positions.Length, profile.Intensities.Length);
        if (n == 0)
            return 0;
        var index = 0;
        for (var i = 1; i < n; i++)
        {
            if (profile.Intensities[i] > profile.Intensities[index])
                index = i;
        }

        return profile.Positions[index];
    }

    private static double Ellipticity(double a, double b)
    {
        var max = Math.Max(a, b);
        return max > 1e-9 ? Math.Min(a, b) / max * 100.0 : double.NaN;
    }

    private static string BuildWarning(BeamFrame frame, double adSat)
    {
        var warnings = new List<string>();
        if (frame.SpeedUnstable)
            warnings.Add(frame.Status);
        if (adSat >= 95)
            warnings.Add("AD 接近饱和，建议降低光强或增益");
        if (frame.PowerSaturation >= 0.9)
            warnings.Add("功率窗口接近饱和");
        if (!frame.Valid && !frame.SpeedUnstable)
            warnings.Add(frame.Status);
        return string.Join("；", warnings);
    }
}
