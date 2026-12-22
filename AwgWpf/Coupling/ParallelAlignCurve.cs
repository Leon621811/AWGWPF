using System.Collections.Generic;

namespace AwgWpf.Coupling;

/// <summary>压力曲线上的一个点（角度 → 压力增量）。</summary>
public sealed record ParallelAlignCurvePoint(double Angle, double Pressure);

/// <summary>
/// 一次「定高扫角度」得到的压力曲线：Z 锁住不动，只转 θ，记录每个角度的压力增量。
/// <para>
/// 现场结论（也是这套方案的定义）：**压力最小的角度 = 高度最低的地方 = 相对最平的姿态**。
/// 这条曲线就是调平的证据，界面上直接画出来，看得见“谷”在哪、平不平、噪声多大。
/// </para>
/// </summary>
public sealed record ParallelAlignCurve(
    string AxisName,
    string Title,
    double Threshold,
    IReadOnlyList<ParallelAlignCurvePoint> Points,
    double BestAngle,
    double BestPressure,
    bool IsMinimum,
    double BestAngleMoved,
    string Note,
    string ValueName = "压力增量",
    string ValueUnit = "kPa")
{
    /// 元素数量。
    public int Count => Points.Count;

    /// 最小角度值。
    public double MinAngle => Points.Count == 0 ? 0 : Points[0].Angle;
    /// 最大角度值。
    public double MaxAngle => Points.Count == 0 ? 0 : Points[^1].Angle;

    public double MinPressure
    {
        get
        {
            var min = double.MaxValue;
            foreach (var p in Points)
                min = System.Math.Min(min, p.Pressure);
            return min == double.MaxValue ? 0 : min;
        }
    }

    public double MaxPressure
    {
        get
        {
            var max = double.MinValue;
            foreach (var p in Points)
                max = System.Math.Max(max, p.Pressure);
            return max == double.MinValue ? 0 : max;
        }
    }

    /// 扫描单边范围（μm）。
    public double Range => MaxPressure - MinPressure;

    public string Summary =>
        $"{Title}：θ {MinAngle:0.###}°~{MaxAngle:0.###}°，{ValueName} {MinPressure:0.###}~{MaxPressure:0.###}{ValueUnit}" +
        $"（变化 {Range:0.###}{ValueUnit}），{(IsMinimum ? "谷" : "峰")}在 θ={BestAngle:0.####}°、{BestPressure:0.###}{ValueUnit}";
}

/// <summary>压力曲线总线：执行器发、界面收（窗口关闭也不影响，取最后一次）。</summary>
public static class ParallelAlignCurveHub
{
    private static readonly object Gate = new();

    public static ParallelAlignCurve? Last { get; private set; }

    /// <summary>曲线更新（可能在工作线程上，订阅方自己切回 UI 线程）。</summary>
    public static event System.Action<ParallelAlignCurve>? Updated;

    public static void Publish(ParallelAlignCurve curve)
    {
        lock (Gate)
            Last = curve;

        try
        {
            Updated?.Invoke(curve);
        }
        catch
        {
            // 界面异常不能让调平中断
        }
    }

    public static void Clear()
    {
        lock (Gate)
            Last = null;
    }
}
