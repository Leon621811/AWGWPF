namespace AwgWpf.Motion;

/// <summary>
/// 轴硬件限位状态，取值与厂商库 check_limit() 的返回值一一对应（手册 5.2.3.4）：
///   0 = 无限位有效；1 = 正限位有效；-1 = 负限位有效；2 = 正负限位同时有效；其余 = 查询失败。
/// </summary>
public enum AxisLimitState
{
    /// <summary>查询失败（check_limit 返回 -3 等）。</summary>
    Unknown = -3,

    /// <summary>负限位有效（check_limit 返回 -1）。</summary>
    Negative = -1,

    /// <summary>无限位有效（check_limit 返回 0）。</summary>
    None = 0,

    /// <summary>正限位有效（check_limit 返回 1）。</summary>
    Positive = 1,

    /// <summary>正负限位同时有效（check_limit 返回 2）。</summary>
    Both = 2
}

/// <summary>
/// 限位方向规则（与原工程行为对齐）：
///  · 单侧限位只挡“继续压向该侧”的方向，反方向放行 —— 轴被限位压住时仍能点动脱离；
///  · 正负限位同时有效（check_limit = 2）**不作拦截**：原工程 frmMain 用
///    Math.Abs(CheckLimit(...)) == 1 判断单侧限位，2 被视为“不是单侧限位”而直接忽略；
///    原工程点动按钮（btnInPut_X_L_Click 等）更是完全不查限位、交给控制卡 EL 输入做方向保护。
///    现场出现 2 通常是限位开关常开/常闭或 EL 电平逻辑（ElLogic）与接线不匹配，
///    软件拦死两个方向只会让人无法点动排查，所以这里放行并给出提示；
///  · 无限位 / 查询失败不拦。
/// </summary>
public static class AxisLimitRules
{
    /// <summary>把 check_limit() 的原始返回值翻译成限位状态。</summary>
    public static AxisLimitState FromCheckLimitResult(int rc) => rc switch
    {
        1 => AxisLimitState.Positive,
        -1 => AxisLimitState.Negative,
        2 => AxisLimitState.Both,
        0 => AxisLimitState.None,
        _ => AxisLimitState.Unknown
    };

    /// <summary>
    /// 该限位状态是否禁止 <paramref name="sign"/> 方向的运动。
    /// <paramref name="sign"/> 是真正下发给控制卡的脉冲方向（+1 正向 / -1 负向，已按 InvertDirection 取反）。
    /// 正限位只拦正向、负限位只拦负向；正负同时有效（接线/电平逻辑异常）不拦，交控制卡方向保护。
    /// </summary>
    public static bool BlocksDirection(this AxisLimitState state, int sign) => state switch
    {
        AxisLimitState.Positive => sign > 0,
        AxisLimitState.Negative => sign < 0,
        _ => false
    };

    /// <summary>限位状态的中文说明（写入界面与状态栏）。</summary>
    public static string Describe(this AxisLimitState state) => state switch
    {
        AxisLimitState.Positive => "正限位",
        AxisLimitState.Negative => "负限位",
        AxisLimitState.Both => "正负限位同时有效",
        AxisLimitState.Unknown => "限位状态读取失败",
        _ => "无限位"
    };
}
