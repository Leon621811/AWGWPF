namespace AwgWpf.Coupling;

/// <summary>耦合扫描/拟合共用的稳定数值工具，避免多个 Runner 各维护一份实现。</summary>
public static class CouplingMath
{
    /// <summary>上中位数；空序列返回 NaN。保持原各扫描器的取值约定。</summary>
    public static double Median(IEnumerable<double> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var array = values.ToArray();
        if (array.Length == 0)
            return double.NaN;

        Array.Sort(array);
        return array[array.Length / 2];
    }

    /// <summary>
    /// 三点等距抛物线顶点。系数 a=(y1-2y2+y3)/(2h²)；
    /// 只有开口方向和顶点落点都有效时才返回 true。
    /// </summary>
    public static bool TryVertex3(
        double x1, double y1, double x2, double y2, double x3, double y3,
        bool maximize, out double vertex)
    {
        vertex = double.NaN;
        if (!double.IsFinite(x1) || !double.IsFinite(y1)
            || !double.IsFinite(x2) || !double.IsFinite(y2)
            || !double.IsFinite(x3) || !double.IsFinite(y3))
            return false;

        var h = x2 - x1;
        if (Math.Abs(h) < 1e-9 || Math.Abs((x3 - x2) - h) > 1e-6)
            return false;

        var a = (y1 - 2 * y2 + y3) / (2 * h * h);
        if (Math.Abs(a) < 1e-12)
            return false;

        if (maximize ? a > 0 : a < 0)
            return false;

        var b = (y3 - y1) / (2 * h) - 2 * a * x2;
        var candidate = -b / (2 * a);
        if (candidate <= x1 - 1e-6 || candidate >= x3 + 1e-6)
            return false;

        vertex = candidate;
        return true;
    }

    public static double PeakVertex3(
        double x1, double y1, double x2, double y2, double x3, double y3)
        => TryVertex3(x1, y1, x2, y2, x3, y3, maximize: true, out var vertex)
            ? vertex
            : double.NaN;
}
