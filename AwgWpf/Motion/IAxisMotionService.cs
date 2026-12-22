using System.Runtime.InteropServices;

namespace AwgWpf.Motion;

/// <summary>
/// 乐创 P1 轴级运动函数（LtMcLv1P1.dll）。
/// 签名依据《编程手册-P1系列运动控制卡V1.3》与官方 C# 封装 SDK\Common\Src\LtMcLv1P1.cs。
/// </summary>
internal static class LtMcAxis
{
    private const string Dll = "LtMcLv1P1.dll";

    [DllImport(Dll, EntryPoint = "set_conspeed", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int set_conspeed(int axis, double speed);

    [DllImport(Dll, EntryPoint = "set_maxspeed", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int set_maxspeed(int axis, double speed);

    /// <summary>梯形速度参数：Vl 起始速度、Vh 最高速度、Ad 加速度、Dc 减速度（pps / pps²）。</summary>
    [DllImport(Dll, EntryPoint = "set_profile", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int set_profile(int axis, double vl, double vh, double ad, double dc);

    /// <summary>S 曲线开关（1 = 启用）。</summary>
    [DllImport(Dll, EntryPoint = "set_s_curve", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int set_s_curve(int axis, int mode);

    /// <summary>S 曲线加速/减速段时长（秒）。</summary>
    [DllImport(Dll, EntryPoint = "set_s_section", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int set_s_section(int axis, double accelSec, double decelSec);

    /// <summary>按 set_profile 的梯形参数做相对点位运动（con_pmove 是无加减速的常速版）。</summary>
    [DllImport(Dll, EntryPoint = "fast_pmove", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int fast_pmove(int axis, double step);

    // ⚠ 第二个参数在厂商头文件里是 double（LtMcLv1P1.h: int con_pmove(int ch, double step);），
    //   之前误声明成 int：x86 cdecl 下 double 占 8 字节、int 只占 4 字节，步数被当成残缺的 double，
    //   控制卡收到 0/垃圾值 → 单击相对点动无动作（长按走的是 con_vmove(int,int)，所以正常）。
    [DllImport(Dll, EntryPoint = "con_pmove", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int con_pmove(int axis, double step);

    [DllImport(Dll, EntryPoint = "con_hmove", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int con_hmove(int axis, int dir);

    [DllImport(Dll, EntryPoint = "set_home_mode", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int set_home_mode(int axis, int mode);

    [DllImport(Dll, EntryPoint = "enable_org", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int enable_org(int axis, int flag);

    [DllImport(Dll, EntryPoint = "check_home", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int check_home(int axis);

    [DllImport(Dll, EntryPoint = "reset_pos", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int reset_pos(int axis);

    [DllImport(Dll, EntryPoint = "check_done", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int check_done(int axis);

    // 头文件：int get_abs_pos(int ch, double *pos); —— 位置是 double，之前写成 out int
    // 会让原生库往 4 字节变量里写 8 字节（位置显示错乱 + 覆盖栈上相邻数据）。
    [DllImport(Dll, EntryPoint = "get_abs_pos", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int get_abs_pos(int axis, out double pos);

    [DllImport(Dll, EntryPoint = "con_vmove", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int con_vmove(int axis, int dir);

    [DllImport(Dll, EntryPoint = "decel_stop", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int decel_stop(int axis);

    [DllImport(Dll, EntryPoint = "check_alarm", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int check_alarm(int axis);

    [DllImport(Dll, EntryPoint = "check_limit", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int check_limit(int axis);

    [DllImport(Dll, EntryPoint = "get_last_err", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int get_last_err();

    /// <summary>当前实际速度（pps）。</summary>
    [DllImport(Dll, EntryPoint = "get_rate", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern double get_rate(int axis);

    /// <summary>读常速设置值（pps）。</summary>
    [DllImport(Dll, EntryPoint = "get_conspeed", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern double get_conspeed(int axis);

    /// <summary>读梯形参数（Vl 起始、Vh 最高、Ad 加速、Dc 减速）。</summary>
    [DllImport(Dll, EntryPoint = "get_profile", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int get_profile(int axis, out double vl, out double vh, out double ad, out double dc);

    [DllImport(Dll, EntryPoint = "sudden_stop", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int sudden_stop(int axis);
}

/// <summary>轴速度状态（调试页显示用）。</summary>
public sealed record AxisSpeedState(
    bool Ok, double Conspeed, double Vl, double Vh, double Ad, double Dc, double Rate, string Error)
{
    /// 构造失败的速度状态。
    public static AxisSpeedState Fail(string error) => new(false, 0, 0, 0, 0, 0, 0, error);

    /// 把速度状态格式化为可读文本。
    public string Describe()
        => Ok
            ? $"常速 {Conspeed:0} pps｜梯形 Vl={Vl:0} Vh={Vh:0} Ad={Ad:0} Dc={Dc:0}｜当前实际 {Rate:0} pps"
            : Error;
}

/// <summary>运动操作结果。</summary>
public sealed record MotionResult(bool Success, string Message)
{
    /// 构造成功的运动结果。
    public static MotionResult Ok(string message = "OK") => new(true, message);
    /// 构造失败的运动结果（带失败原因）。
    public static MotionResult Fail(string message) => new(false, message);
}

/// <summary>轴运动服务：单位换算、方向、限位、串行化全部在这里收口。</summary>
public interface IAxisMotionService
{
    bool IsReady { get; }

    IReadOnlyList<Motor.AxisConfig> Axes { get; }

    void LoadAxes(IReadOnlyList<Motor.AxisConfig> axes);

    Motor.AxisConfig? Get(string key);

    Motor.AxisConfig? AxisAt(int channel);

    /// <summary>相对点动（工程单位）。speed=null 用该轴"步进_高速"。</summary>
    Task<MotionResult> JogAsync(string key, double distance, double? speed = null, CancellationToken ct = default);

    /// <summary>
    /// 绝对定位（工程单位）。
    /// <paramref name="blockOnLimit"/> = true 时，往已触发限位的方向直接拒绝；
    /// false 时只提示不拦截（耦合位置等定点移动，与原工程一致，由控制卡 EL 输入保护）。
    /// <paramref name="profile"/> 非空且不是常速模式时，用 set_profile + fast_pmove 做加/减速运动。
    /// </summary>
    Task<MotionResult> MoveToAsync(string key, double target, double speed, CancellationToken ct = default,
        bool blockOnLimit = true, MotionProfile? profile = null);

    Task<MotionResult> HomeAsync(string key, CancellationToken ct = default);

    Task<MotionResult> StopAsync(string key, bool emergency);

    /// <summary>读取当前位置（工程单位）。</summary>
    Task<(bool Ok, double Position)> ReadPositionAsync(string key);

    /// <summary>
    /// 读取硬件限位状态（正/负限位分别区分）。
    /// 点动只看“是否压向已触发的限位”，反向永远放行，方便脱离限位。
    /// </summary>
    Task<AxisLimitState> ReadLimitStateAsync(string key);

    /// <summary>读 A-ALM 轴报警输入（true=有效；null=未就绪/查询失败）。</summary>
    Task<bool?> ReadAlarmAsync(string key);

    /// <summary>true=运动中，false=停止，null=读取失败。</summary>
    Task<bool?> IsMovingAsync(string key);
}
