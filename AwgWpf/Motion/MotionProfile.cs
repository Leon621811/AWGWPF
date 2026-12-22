namespace AwgWpf.Motion;

/// <summary>点位运动的速度曲线模式。</summary>
public enum MotionSpeedMode
{
    /// <summary>常速：con_pmove，立即到设定速度、到点即停（小距离、精定位常用）。</summary>
    ConstSpeed = 0,

    /// <summary>梯形：set_profile + fast_pmove，有加/减速段（长距离、防冲击）。</summary>
    Trapezoid = 1,

    /// <summary>S 曲线：梯形再加平滑段（set_s_curve / set_s_section），启停最柔和。</summary>
    SCurve = 2
}

/// <summary>
/// 一次点位运动的加减速参数（对应控制卡 set_profile(ch, Vl, Vh, Ad, Dc)）。
/// <para>速度单位与 Motor.ini 的「定点运动_高速」一致（pps）；加/减速度单位 pps/s。</para>
/// </summary>
public sealed record MotionProfile(
    MotionSpeedMode Mode,
    double SpeedPps,
    double StartSpeedPps,
    double AccelPps2,
    double DecelPps2,
    double SCurveSeconds)
{
    /// <summary>是否真的用加减速（常速模式走原来的 con_pmove）。</summary>
    public bool UsesProfile => Mode != MotionSpeedMode.ConstSpeed;

    /// <summary>规范成可用参数（缺项给安全默认值）。</summary>
    public MotionProfile Normalized(double fallbackSpeed)
    {
        var speed = SpeedPps > 0 ? SpeedPps : Math.Max(fallbackSpeed, 1000);
        var start = StartSpeedPps > 0 ? Math.Min(StartSpeedPps, speed) : 0;
        var accel = AccelPps2 > 0 ? AccelPps2 : Math.Max(speed * 10, 10000);
        var decel = DecelPps2 > 0 ? DecelPps2 : accel;
        var s = SCurveSeconds > 0 ? Math.Min(SCurveSeconds, 5) : 0.02;
        return new MotionProfile(Mode, speed, start, accel, decel, s);
    }

    /// 速度配置的中文描述。
    public string Describe()
        => Mode switch
        {
            MotionSpeedMode.Trapezoid =>
                $"梯形 速度{SpeedPps:0} 起始{StartSpeedPps:0} 加{AccelPps2:0} 减{DecelPps2:0}",
            MotionSpeedMode.SCurve =>
                $"S曲线 速度{SpeedPps:0} 起始{StartSpeedPps:0} 加{AccelPps2:0} 减{DecelPps2:0} S段{SCurveSeconds:0.###}s",
            _ => $"常速 {SpeedPps:0}"
        };

    /// 速度模式的中文文本。
    public static string ModeText(MotionSpeedMode mode) => mode switch
    {
        MotionSpeedMode.Trapezoid => "梯形（加/减速）",
        MotionSpeedMode.SCurve => "S 曲线（柔性启停）",
        _ => "常速（不加减速）"
    };

    /// 解析速度模式文本。
    public static MotionSpeedMode ParseMode(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0)
            return MotionSpeedMode.ConstSpeed;

        // 兼容界面长标签（“S 曲线（柔性启停）”“梯形（加/减速）”）与 ini 里的短值
        if (value.StartsWith("S", StringComparison.OrdinalIgnoreCase)
            && (value.Contains("曲线", StringComparison.Ordinal) || value.Contains("curve", StringComparison.OrdinalIgnoreCase)))
            return MotionSpeedMode.SCurve;

        if (value.Contains("梯形", StringComparison.Ordinal)
            || value.Equals("Trapezoid", StringComparison.OrdinalIgnoreCase))
            return MotionSpeedMode.Trapezoid;

        return value switch
        {
            "2" => MotionSpeedMode.SCurve,
            "1" => MotionSpeedMode.Trapezoid,
            _ => MotionSpeedMode.ConstSpeed
        };
    }
}
