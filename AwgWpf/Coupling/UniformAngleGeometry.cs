namespace AwgWpf.Coupling;

public static class UniformAngleGeometry
{
    public static double CalculateTargetDifferenceDeg(
        double spanMm,
        double outputSpacingMicrons,
        int firstChannel,
        int lastChannel)
    {
        if (!double.IsFinite(spanMm) || spanMm <= 0)
            throw new ArgumentOutOfRangeException(nameof(spanMm), "跨度必须是有限正数。");
        if (!double.IsFinite(outputSpacingMicrons) || outputSpacingMicrons <= 0)
            throw new ArgumentOutOfRangeException(nameof(outputSpacingMicrons), "输出间距必须是有限正数。");
        if (firstChannel is < 1 or > 4 || lastChannel is < 1 or > 4)
            throw new ArgumentOutOfRangeException(nameof(firstChannel), "通道编号必须在 1~4 之间。");
        if (firstChannel == lastChannel)
            throw new ArgumentException("首尾通道不能相同。", nameof(lastChannel));

        var spanMicrons = spanMm * 1000;
        var outputSeparationMicrons = outputSpacingMicrons * ((double)lastChannel - firstChannel);
        if (!double.IsFinite(spanMicrons) || !double.IsFinite(outputSeparationMicrons))
            throw new ArgumentOutOfRangeException(nameof(spanMm), "跨度或通道总间距超出可计算范围。");

        return Math.Atan2(outputSeparationMicrons, spanMicrons) * (180.0 / Math.PI);
    }
}
