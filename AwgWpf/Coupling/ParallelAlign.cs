using System.Globalization;
using System.IO;
using System.Text;

namespace AwgWpf.Coupling;

/// <summary>调平的“类型/判据”：用哪种办法找“最平”。</summary>
public enum ParallelAlignMeasureMode
{
    /// <summary>深度法：每个角度压到目标力，记 Z；两面越平，达到同一股力所需压入越少（或越多，取决于传感器位置）。</summary>
    Depth = 0,

    /// <summary>
    /// 刚度法（推荐）：每个角度压两个力点，算刚度 k=(F2−F1)/(Z2−Z1)；两面越平刚度越大。
    /// 只看斜率，与接触点绝对位置、零点漂移、工件高低无关，抗漂移强。
    /// </summary>
    Stiffness = 1,

    /// <summary>
    /// 原工程法（定深锁 Z，找压力极值角）：**只压一次**，压到「目标力」后把 Z 锁住不动，
    /// 之后只转 θ 读压力，取压力的极值角 —— 与原 WinForms 工程
    /// <c>ShuRuDuanTiaoPingXing</c> 同一原理（它压到“传感器变化”就锁 Z，然后 0.2° 一步扫 ±1.5°，
    /// 记 ADC 最大/最小对应的角度）。
    /// <para>
    /// 优点：一次压合 + 只转角度，比“每个角度都退开重压”快 4~6 倍，且不重复碰工件。
    /// 缺点：Z 锁住后压力会随工件蠕变/贴合而缓慢下降，扫描越长越容易把极值“拖”偏；
    /// 所以默认双向各扫一遍取平均（<see cref="ParallelAlignProfile.DoublePass"/>）。
    /// </para>
    /// <para>
    /// 峰还是谷：**两种都可能**。定深下的压力是“压到同力所需 Z”的镜像 ——
    /// 深度判据在某角度要压得更深（峰），定深下该角度压力反而更小（谷）。现场 θX 就是这种。
    /// 所以拟合峰/谷都认。
    /// </para>
    /// </summary>
    PressurePeak = 2,

    /// <summary>
    /// 四点几何法（固定 FA / 移动 Lens 这类**硬面**最快最稳的做法）：
    /// 把 Z 退开 → 移到 (X±d, 0) 与 (0, Y±d) 四个点 → 各压到同一个很小的力 → 记 Z。
    /// 恒力下 Z 随位置的变化**就是**两面之间的倾斜：θX 方向的高差 = Z(−d)−Z(+d)。
    /// 一次测量同时得到两个方向的倾斜，直接算出要转多少度，**不用扫角度、不用迭代**。
    /// <para>
    /// 为什么适合 FA/Lens：两个面都是抛光硬面，接触是“边先碰”，Z(P) 几乎就是面型本身，
    /// 没有胶层那种粘弹迟滞；四点都在十几秒内测完，漂移影响小。
    /// </para>
    /// </summary>
    FourPoint = 3,

    /// <summary>
    /// 间隙三点法（**非接触**，最快最稳，但需要位移/间隙传感器）：
    /// 在 (0,0)、(d,0)、(0,d) 三个位置读间隙，三点决定一个平面，
    /// 高差直接算出两个方向要转多少度。不压、不碰、不怕蠕变，一次到位。
    /// </summary>
    GapThreePoint = 4,

    /// <summary>
    /// 压力曲线法（阈值定高）：先逼近到设定**阈值压力**就停，把 Z 锁在这个高度，
    /// 然后**正负两个方向转 θ**记录一整条压力曲线。
    /// <para>
    /// 判据（现场结论）：**压力最小的角度 = 高度最低处 = 相对最平的姿态**。
    /// 曲线上那个“谷”就是答案；程序会把整条曲线画到界面上（叠加阈值线、最小点）。
    /// </para>
    /// <para>
    /// 和「压力峰（定深）」的关系：原理相同（都是锁 Z 扫角度），区别是
    /// ① 这里用独立的「阈值压力」，语义就是“先碰到就停”；
    /// ② 扫描从**当前角度**开始、正负两个方向交替往外走（当前角度通常已经接近最优）；
    /// ③ 曲线会显示出来，谷在哪、变化多大、噪声多大一眼可见。
    /// </para>
    /// </summary>
    PressureCurve = 5,

    /// <summary>
    /// 单轴 θY 最深 Z：上方棱镜绕 θY 调整，每个角度从同一安全高度轻压到相同目标力，
    /// 记录达到目标力时最深的 Z。最高点按左右不对称折线峰拟合，以适配旋转中心不在接触区中间；
    /// 转 θY 前按偏心回转包络额外退开，防止较远边缘先碰到 FA。
    /// </summary>
    ThetaYDepthPeak = 6
}

public static class ParallelAlignMeasureModes
{
    /// 判据「深度（压到目标力的 Z）」的界面文本。
    public const string DepthText = "深度（压到目标力的 Z）";
    /// 判据「刚度（两点 ΔF/ΔZ）」的界面文本。
    public const string StiffnessText = "刚度（两点 ΔF/ΔZ，推荐）";
    /// 判据「压力峰（原工程法·定深）」的界面文本。
    public const string PressurePeakText = "压力峰（原工程法·定深）";
    /// 判据「四点几何（最快）」的界面文本。
    public const string FourPointText = "四点几何（固定FA/移动Lens·最快）";
    /// 判据「间隙三点（非接触）」的界面文本。
    public const string GapThreePointText = "间隙三点（非接触·需间隙传感器）";
    /// 判据「压力曲线（阈值定高）」的界面文本。
    public const string PressureCurveText = "压力曲线（阈值定高·看曲线）";
    /// 判据「单轴 θY 最深 Z（偏心补偿）」的界面文本。
    public const string ThetaYDepthPeakText = "单轴θY最深Z（偏心补偿·找峰值）";

    public static IReadOnlyList<string> All { get; } = new[]
    {
        FourPointText, PressurePeakText, PressureCurveText, StiffnessText, DepthText, GapThreePointText,
        ThetaYDepthPeakText
    };

    /// 把枚举值转成界面显示文本。
    public static string ToText(ParallelAlignMeasureMode mode) => mode switch
    {
        ParallelAlignMeasureMode.Stiffness => StiffnessText,
        ParallelAlignMeasureMode.PressurePeak => PressurePeakText,
        ParallelAlignMeasureMode.FourPoint => FourPointText,
        ParallelAlignMeasureMode.GapThreePoint => GapThreePointText,
        ParallelAlignMeasureMode.PressureCurve => PressureCurveText,
        ParallelAlignMeasureMode.ThetaYDepthPeak => ThetaYDepthPeakText,
        _ => DepthText
    };

    /// 从界面文本解析回枚举值（无法识别时用默认值）。
    public static ParallelAlignMeasureMode Parse(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.StartsWith("刚度", StringComparison.Ordinal) ||
            value.Contains("stiff", StringComparison.OrdinalIgnoreCase))
            return ParallelAlignMeasureMode.Stiffness;

        // 「压力曲线」也以“压力”开头，所以必须先判它，否则会被解析成「压力峰」
        if (value.Contains("曲线", StringComparison.Ordinal) ||
            value.Contains("curve", StringComparison.OrdinalIgnoreCase))
            return ParallelAlignMeasureMode.PressureCurve;

        if (value.StartsWith("压力", StringComparison.Ordinal) ||
            value.StartsWith("原工程", StringComparison.Ordinal) ||
            value.Contains("peak", StringComparison.OrdinalIgnoreCase))
            return ParallelAlignMeasureMode.PressurePeak;

        if (value.StartsWith("四点", StringComparison.Ordinal) ||
            value.Contains("几何", StringComparison.Ordinal) ||
            value.Contains("four", StringComparison.OrdinalIgnoreCase))
            return ParallelAlignMeasureMode.FourPoint;

        if (value.StartsWith("间隙", StringComparison.Ordinal) ||
            value.Contains("gap", StringComparison.OrdinalIgnoreCase))
            return ParallelAlignMeasureMode.GapThreePoint;

        if (value.Contains("θY", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("theta y", StringComparison.OrdinalIgnoreCase) ||
            value.Contains("偏心补偿", StringComparison.Ordinal) ||
            value.Contains("最深", StringComparison.Ordinal))
            return ParallelAlignMeasureMode.ThetaYDepthPeak;

        return ParallelAlignMeasureMode.Depth;
    }
}

/// <summary>
/// 一个「调平方案」= 用压力传感器调平行所需的全部参数，**独立于压胶方案**，
/// 保存到 Configuration\ParallelAlign.ini。
/// <para>
/// 为什么单独一套：调平行是“多轴、反复压合、按角度扫描”的过程，
/// 目标力、扫描范围、点数、速度、力上限都和正常压胶不一样，
/// 借压胶方案会让两件事互相牵制（改压胶参数会影响调平行）。
/// </para>
/// </summary>
public sealed class ParallelAlignProfile
{
    /// <summary>方案名（流程里引用的就是它）。</summary>
    public string Name { get; set; } = "";

    /// 是否启用。
    public bool Enabled { get; set; } = true;

    /// 备注说明。
    public string Note { get; set; } = "";

    /// <summary>压力传感器名（Sensors.ini 里的名称，类型=压力）。</summary>
    public string SensorName { get; set; } = "";

    /// <summary>压轴（Z 轴）：调平时靠它压到目标力并读压入深度。</summary>
    public string ZAxisName { get; set; } = "";

    /// <summary>第一个 θ 轴（如 输入θY）。</summary>
    public string ThetaAxisName { get; set; } = "";

    /// <summary>第二个 θ 轴（如 输入θZ），可留空。</summary>
    public string ThetaAxis2Name { get; set; } = "";

    /// <summary>两个 θ 轴交替做几轮（1~5）。只有一个 θ 轴时可设 1。</summary>
    public int Rounds { get; set; } = 2;

    /// <summary>判据：深度 / 刚度 / 压力峰（原工程法）。</summary>
    public ParallelAlignMeasureMode MeasureMode { get; set; } = ParallelAlignMeasureMode.FourPoint;

    public string MeasureModeText
    {
        get => ParallelAlignMeasureModes.ToText(MeasureMode);
        set => MeasureMode = ParallelAlignMeasureModes.Parse(value);
    }

    /// 是否为刚度判据。
    public bool IsStiffness => MeasureMode == ParallelAlignMeasureMode.Stiffness;

    /// 是否为压力峰判据。
    public bool IsPressurePeak => MeasureMode == ParallelAlignMeasureMode.PressurePeak;

    public bool IsPressureCurve => MeasureMode == ParallelAlignMeasureMode.PressureCurve;

    public bool IsThetaYDepthPeak => MeasureMode == ParallelAlignMeasureMode.ThetaYDepthPeak;

    /// <summary>“先压到一股力、锁住 Z、只转 φ”这一类（压力峰 + 压力曲线）。</summary>
    public bool IsLockedDepth => IsPressurePeak || IsPressureCurve;

    /// <summary>
    /// 压力曲线法的**阈值压力**（相对空载的增量）：逼近到这股力就停，把 Z 锁在这个高度。
    /// 小一点好（贴着“刚接触”），这样后面转角度时的压力变化相对更干净。
    /// </summary>
    public double CurveThreshold { get; set; } = 3;

    /// <summary>实际用于“锁 Z”的那股力：压力曲线用阈值，其它用目标力。</summary>
    public double EffectiveLockForce => IsPressureCurve ? CurveThreshold : TargetForce;

    /// <summary>
    /// 曲线扫描是否从**当前角度**开始、正负两个方向交替往外走（默认开）。
    /// 当前角度通常已经很接近最优，从中间开始扫，曲线两头才是远端，看起来最直观，也少跑空程。
    /// </summary>
    public bool ScanFromCenter { get; set; } = true;

    /// <summary>
    /// 原工程法的「追加压入」(μm)：压到「目标力」之后、锁住 Z 之前，再额外压这么多。
    /// <para>
    /// 默认 0（= 只用目标力锁定，最安全）。为什么可以不要：早期版本靠“传感器变化判接触”定深度，
    /// 但现场压力是 0.5kPa 量化、空载在 27.5/28 之间跳，一个量化台阶就会被当成“接触”，
    /// 锁到离工件 200μm 的高处、整轮扫描全是 0（17:04、17:10 两次现场日志）。
    /// 现在改成“压到目标力再锁”，深度天然可靠 —— 原理仍是原工程的“锁 Z + 只转角度”。
    /// </para>
    /// <para>
    /// 什么时候还要填：压力曲线太平（各角度差异压在噪声里）时，额外压一点能让斜率变大；
    /// 但转 θ 时压力会成倍升高，程序会按刚度自动限幅到「力上限」的 80% 并在日志里提示。
    /// </para>
    /// </summary>
    public double PeakDepthUm { get; set; }

    /// <summary>
    /// 原工程法是否双向（正向一遍 + 反向一遍）取平均。默认开：Z 锁住期间工件蠕变会让压力单调下降，
    /// 单向扫描会把极值“拖”偏；反向一遍与正向的时间是对称的，平均后线性漂移正好抵消。
    /// 关掉则与老程序一致、耗时减半。
    /// </summary>
    public bool DoublePass { get; set; } = true;

    /// <summary>
    /// 深度（恒力找Z）是否正反各扫一遍取平均。默认关：单程更快；
    /// 打开后时间约翻倍，但可抵消压合顺序造成的蠕变/温漂，重复性优先时使用。
    /// </summary>
    public bool DepthDoublePass { get; set; }

    // ================= 单轴 θY 最深 Z（旋转中心偏心补偿） =================

    /// <summary>
    /// θY 旋转中心相对接触区中心的 X 偏置（μm，带符号）。正数 = 旋转中心位于接触中心 +X 侧。
    /// 该值用于按最远回转半径计算转 θY 前的额外卸力包络，并对照曲线左右斜率反算的偏置。
    /// </summary>
    public double ThetaYPivotOffsetXUm { get; set; }

    /// <summary>
    /// θY 旋转中心到棱镜端面的 Z 距离（μm，取绝对值）。偏心转动时端面中心会产生
    /// dZ=|h|(1-cosΔθ) 的附加下沉，安全包络会把它一起算进去。
    /// </summary>
    public double ThetaYPivotOffsetZUm { get; set; }

    /// <summary>
    /// 接触区沿 X 方向的半长（μm）。最远回转半径按 |X偏置| + 本值保守计算；
    /// 应按棱镜实际参与接触区域的尺寸填写，宁可略大。
    /// </summary>
    public double ThetaYContactHalfLengthUm { get; set; } = 2000;

    public double ThetaYEffectiveRadiusUm =>
        Math.Abs(ThetaYPivotOffsetXUm) + Math.Max(0, ThetaYContactHalfLengthUm);

    /// <summary>转 θY 到最远允许角度时，偏心轮廓可能产生的最大 Z 位移（μm）。</summary>
    public double ThetaYSafeRotationEnvelopeUm
    {
        get
        {
            var radians = Math.Max(0, MaxAngleDegrees) * Math.PI / 180.0;
            return ThetaYEffectiveRadiusUm * Math.Sin(radians)
                   + Math.Abs(ThetaYPivotOffsetZUm) * (1 - Math.Cos(radians));
        }
    }

    /// <summary>
    /// 调平时压到多少力（传感器单位，通常 kPa）；刚度法里这是“高力点 F2”；
    /// 压力峰（原工程法）里这是“锁 Z 时的力”（转 θ 时压力会成倍变化，所以只给力上限的 1/5~1/3）。
    /// </summary>
    public double TargetForce { get; set; } = 10;

    /// <summary>刚度法的低力点 F1（相对空载的增量）。要明显低于目标力，两个力点的差越大，斜率越准。</summary>
    public double ForceLow { get; set; } = 3;

    /// <summary>力上限：调平期间达到就立即停（保护工件）。</summary>
    public double ForceLimit { get; set; } = 60;

    /// <summary>扫描半角（度）：以当前角度为中心，向两侧各扫这么多。</summary>
    public double HalfAngleDegrees { get; set; } = 1.5;

    /// <summary>
    /// 扫描**步长**（度）：每次转动多少。0 = 不用它，按「扫描半角 ÷ 采样点数」自动分。
    /// <para>
    /// 为什么单独给：压力谷常常只有 0.1~0.2° 宽，用 0.5° 一步跨过去，拟合出来的谷位就会在
    /// ±0.1° 之间乱跳（现场 11:57~12:08 那几轮就是这样）。把步长设成 0.05~0.1 才能把谷测准。
    /// 填了它以后，点数 = 2×floor(半角/步长)+1，自动算出来。
    /// </para>
    /// </summary>
    public double StepDegrees { get; set; }

    /// <summary>是否用固定步长扫描。</summary>
    public bool HasStepDegrees => StepDegrees > 1e-6;

    /// <summary>
    /// 压力曲线用**快速扫掠**（几秒钟扫完一条曲线）：每步只停几十毫秒、只读一次，
    /// 不做细扫、一轮结束 —— 就是老工程那种「0.2° 一步、SLEEP(20)、扫一遍」的节奏。
    /// 关掉则用逐点停读（每点等 200ms、读 3 次、再细扫，慢但单点更稳）。
    /// </summary>
    public bool FastSweep { get; set; }

    /// <summary>快速扫掠时每步停多久再读（ms）。20~40 兼顾速度与稳定；噪声大就加大到 50~80。</summary>
    public int SweepSettleMs { get; set; } = 20;

    /// <summary>粗扫点数（3~9，建议 5）。细扫自动用 5 点、范围为 1/3。</summary>
    public int Points { get; set; } = 5;

    /// <summary>最大允许角度（度）：扫描角度会被夹在 ±本值 内，防止撞限位。</summary>
    public double MaxAngleDegrees { get; set; } = 10;

    /// <summary>
    /// θ 轴转动速度（pps）。**必须按 θ 轴分辨率给**：θ 轴常常是几万脉冲/度，
    /// 用 200 pps 走 0.75° 要 50 多秒（日志表现就是“轴仍在运动中”）。
    /// 经验：让 1° 大约 1~2 秒 → 速度 ≈ 脉冲/度 × 1~2。
    /// </summary>
    public double ThetaSpeedPps { get; set; } = 20000;

    public double ApproachSpeed { get; set; } = 2000;

    public double PressSpeed { get; set; } = 500;

    public double BackoffSpeed { get; set; } = 2000;

    /// <summary>每个角度点先退开多少（μm），保证同方向逼近、消除反向间隙。</summary>
    public double Clearance { get; set; } = 100;

    /// <summary>每个角度点停稳多久再读（ms）。</summary>
    public int DwellMs { get; set; } = 200;

    /// <summary>整次调平（含所有轮次）超时秒数。</summary>
    public double TimeoutSeconds { get; set; } = 180;

    // ================= 几何类（四点 / 间隙三点）专用参数 =================
    // 这些字段只有 FourPoint / GapThreePoint 用；扫描类（深度/刚度/压力峰）不看它们。

    /// <summary>X 轴（四点法要在它上面取 ±d 两个点）。</summary>
    public string XAxisName { get; set; } = "";

    /// <summary>Y 轴。</summary>
    public string YAxisName { get; set; } = "";

    /// <summary>
    /// 修正“沿 X 方向倾斜”的 θ 轴：通常就是**绕 Y 转**的那根轴（转动它 → 沿 X 的高度差变化）。
    /// 现场有 θX/θY 两根，填错不要紧：第 2 轮发现偏差变大时程序会自动翻转符号并提示。
    /// </summary>
    public string TiltXAxisName { get; set; } = "";

    /// <summary>修正“沿 Y 方向倾斜”的 θ 轴（通常绕 X 转的那根）。</summary>
    public string TiltYAxisName { get; set; } = "";

    /// <summary>X 方向的修正方向反过来（勾上 = 反号）。装夹/坐标系反向时用；不勾也行，程序第 2 轮会自动翻一次。</summary>
    public bool TiltXReversed { get; set; }

    /// <summary>Y 方向的修正方向反过来。</summary>
    public bool TiltYReversed { get; set; }

    /// <summary>取点间距（μm，半间距）：在 ±本值 处取点。太大超出工件，太小放大噪声 → 建议 ±(FA 长度的 30~40%)。</summary>
    public double ProbeSpanUm { get; set; } = 1000;

    /// <summary>
    /// 取点中心的 X 绝对坐标（轴单位）。NaN = 用“运行时的当前位置”。
    /// <para>
    /// FA 固定、Lens 由输入 X/Y/Z 移动时，建议把中心**固定**下来：这样每次都在 Lens 的同一块区域取 4 点，
    /// 换工件/重跑都可比，也不会因为上一次耦合把 X/Y 挪走了而取到 Lens 边缘。
    /// </para>
    /// </summary>
    public double ProbeCenterX { get; set; } = double.NaN;

    /// <summary>取点中心的 Y 绝对坐标（NaN = 用当前位置）。</summary>
    public double ProbeCenterY { get; set; } = double.NaN;

    /// <summary>是否固定了取点中心（两个坐标都填了才算）。</summary>
    public bool HasProbeCenter => !double.IsNaN(ProbeCenterX) && !double.IsNaN(ProbeCenterY);

    /// <summary>四点法的取点力（相对空载的增量）。**用小力**（1~5 kPa）：只要“碰到且读数稳定”，不要压深。</summary>
    public double ProbeForce { get; set; } = 3;

    /// <summary>
    /// 预测接触平面后的轻触悬停间隙（μm）。首点测完后，后续点先快速到“预测最高接触点 + 本间隙”，
    /// 再以小步低速找接触；数值越大越安全但轻触段略长，建议 80~250。
    /// </summary>
    public double ProbeApproachGapUm { get; set; } = 120;

    /// <summary>轻触段每次 Z 步长（μm）。硬面/软测力链建议 4~10，避免一步跨过多倍取点力。</summary>
    public double ProbeApproachStepUm { get; set; } = 8;

    /// <summary>
    /// 取点力的允许带宽（相对空载增量）。取点时力落在 目标±本值 就算到位。
    /// <para>
    /// 这个值直接决定 Z 的分辨率：Z 分辨率 ≈ 本值 ÷ 系统刚度。现场测力链很软（k≈0.05~0.5 kPa/μm）
    /// 时，带宽给 0.3kPa 就只有几 μm 的 Z 分辨率；给太宽（>1kPa）四点法就测不准了。
    /// </para>
    /// </summary>
    public double ProbeForceTolerance { get; set; } = 0.3;

    /// <summary>
    /// 四点法 2×2 修正矩阵：把测得的 [沿X倾斜, 沿Y倾斜] 映射为 [θX修正, θY修正]。
    /// 默认单位阵；现场可通过两次已知小角度修正标定，或由程序根据实测响应自动在线更新。
    /// </summary>
    public double MatrixXX { get; set; } = 1;
    public double MatrixXY { get; set; }
    public double MatrixYX { get; set; }
    public double MatrixYY { get; set; } = 1;

    /// <summary>四点法是否根据每轮“修正→复测”的响应，自动在线更新 2×2 矩阵并保存到标定文件。</summary>
    public bool AutoCalibrateMatrix { get; set; } = true;

    public bool HasCustomMatrix
        => Math.Abs(MatrixXX - 1) > 1e-9 || Math.Abs(MatrixXY) > 1e-9
           || Math.Abs(MatrixYX) > 1e-9 || Math.Abs(MatrixYY - 1) > 1e-9;

    /// <summary>倾斜公差（度）：两个方向都不超过它就认为平了。0.02° ≈ 2mm 跨度上 0.7μm。</summary>
    public double TiltToleranceDeg { get; set; } = 0.02;

    /// <summary>单次最大修正角（度）：算出来更大就按这个夹住，防止标定/符号错了把机构转飞。</summary>
    public double MaxCorrectionDeg { get; set; } = 5;

    /// <summary>间隙三点法的传感器名（Sensors.ini，类型=位移/间隙）。</summary>
    public string GapSensorName { get; set; } = "";

    /// <summary>间隙每个位置读几次取中值。</summary>
    public int GapSamples { get; set; } = 3;

    public bool IsFourPoint => MeasureMode == ParallelAlignMeasureMode.FourPoint;

    public bool IsGapThreePoint => MeasureMode == ParallelAlignMeasureMode.GapThreePoint;

    /// <summary>几何类做法（不扫 θ，直接用高差算角度）。</summary>
    public bool IsGeometric => IsFourPoint || IsGapThreePoint;

    public bool HasSecondAxis => !string.IsNullOrWhiteSpace(ThetaAxis2Name);

    /// <summary>本方案实际要调的 θ 轴列表。</summary>
    public IReadOnlyList<string> Axes
    {
        get
        {
            var list = new List<string>();
            if (!string.IsNullOrWhiteSpace(ThetaAxisName))
                list.Add(ThetaAxisName.Trim());
            if (!IsThetaYDepthPeak && HasSecondAxis
                && !list.Contains(ThetaAxis2Name.Trim(), StringComparer.OrdinalIgnoreCase))
                list.Add(ThetaAxis2Name.Trim());
            return list;
        }
    }

    /// 生成可读的描述文本。
    public string Describe()
    {
        if (string.IsNullOrWhiteSpace(Name))
            return "（未命名调平方案）";

        var sensor = string.IsNullOrWhiteSpace(SensorName) ? "未选传感器" : SensorName;
        var z = string.IsNullOrWhiteSpace(ZAxisName) ? "未选压轴" : ZAxisName;

        if (IsGeometric)
        {
            var method = IsFourPoint ? "四点几何" : "间隙三点";
            var xa = string.IsNullOrWhiteSpace(TiltXAxisName) ? "未选X修正轴" : TiltXAxisName;
            var ya = string.IsNullOrWhiteSpace(TiltYAxisName) ? "未选Y修正轴" : TiltYAxisName;
            return $"{method}：X→{xa}、Y→{ya}，取点 ±{ProbeSpanUm:0}μm" +
                   (IsFourPoint ? $"、取点力 {ProbeForce:0.###}（{z}，{sensor}）" : $"、{GapSensorName}") +
                   $"，{Rounds} 轮，公差 {TiltToleranceDeg:0.###}°";
        }

        var axes = Axes.Count == 0 ? "未选θ轴" : string.Join(" + ", Axes);
        if (IsThetaYDepthPeak)
        {
            return $"{axes} 单轴最深Z（目标增量 {TargetForce:0.###}，只找峰值）" +
                   $"，扫描 ±{HalfAngleDegrees:0.##}°" +
                   $"，θY中心X偏置 {ThetaYPivotOffsetXUm:+0;-0;0}μm / Z偏置 {Math.Abs(ThetaYPivotOffsetZUm):0}μm" +
                   $" / 接触区半长 {ThetaYContactHalfLengthUm:0}μm，安全回转包络 {ThetaYSafeRotationEnvelopeUm:0.###}μm";
        }
        var measure = IsPressureCurve
            ? $"压力曲线（{(FastSweep ? "快速扫掠" : "逐点")}，阈值 {CurveThreshold:0.###} 锁 Z，±{HalfAngleDegrees:0.##}°）"
            : IsPressurePeak
            ? $"原工程法（压到 {TargetForce:0.###} 锁 Z{(PeakDepthUm > 0 ? $"，追加 {PeakDepthUm:0.###}" : "")}{(DoublePass ? "，双向扫描" : "")}）"
            : IsStiffness
                ? $"刚度法（{ForceLow:0.###}→{TargetForce:0.###}）"
                : $"深度法（压到 {TargetForce:0.###}{(DepthDoublePass ? "，双向平均" : "")}）";
        return $"{axes} × {Rounds} 轮，{z} {measure}（{sensor}），" +
               $"扫描 ±{HalfAngleDegrees:0.##}°" + (HasStepDegrees ? $"（步长 {StepDegrees:0.###}°）" : $"/{Points} 点") + $"，θ速度 {ThetaSpeedPps:0} pps，力上限 {ForceLimit:0.###}";
    }

    /// 深拷贝。
    public ParallelAlignProfile Clone() => (ParallelAlignProfile)MemberwiseClone();

    public static ParallelAlignProfile CreateDefault(int index) => new()
    {
        Name = $"调平方案{Math.Max(1, index)}",
        Enabled = true,
        // 新方案默认用固定 FA / 移动 Lens 的四点几何；深度扫描保留兼容，不再作为新方案初调默认。
        MeasureMode = ParallelAlignMeasureMode.FourPoint
    };
}

/// <summary>ParallelAlign.ini 读写（一个 [调平N] 段 = 一个调平方案）。</summary>
public sealed class ParallelAlignStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public ParallelAlignStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("ParallelAlign.ini");

    public List<ParallelAlignProfile> Load()
    {
        var list = new List<ParallelAlignProfile>();
        if (!File.Exists(Path))
            return list;

        string[] lines;
        try
        {
            lines = File.ReadAllLines(Path, Encoding.UTF8);
        }
        catch
        {
            return list;
        }

        ParallelAlignProfile? current = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                current = new ParallelAlignProfile();
                list.Add(current);
                continue;
            }

            var index = line.IndexOf('=');
            if (current is null || index <= 0)
                continue;

            Apply(current, line[..index].Trim(), line[(index + 1)..].Trim());
        }

        list.RemoveAll(p => string.IsNullOrWhiteSpace(p.Name));
        return list;
    }

    public void Save(IEnumerable<ParallelAlignProfile> profiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 调平方案（压力法）（耦合设置 → 调平方案设置）");
        sb.AppendLine("; 判据=深度：恒力下“Z 压入深度”的极值 = 最平（峰/谷取决于传感器装哪边）");
        sb.AppendLine("; 判据=刚度：ΔF/ΔZ 最大 = 最平（推荐，抗零点漂移）");
        sb.AppendLine("; 判据=压力峰（原工程法）：压到「目标力」后锁住 Z，只转 θ 找压力的极值角（峰/谷都可能）");
        sb.AppendLine("; 判据=四点几何：FA 固定，输入 X/Y/Z 移动 Lens；4 点各轻触一次，用恒力下的 Z 高差计算两个方向倾斜；输入 θZ 保持不动");
        sb.AppendLine("; 判据=间隙三点：(0,0)/(d,0)/(0,d) 三个位置读间隙，三点定平面，不接触（需间隙传感器）");
        sb.AppendLine("; 判据=单轴θY最深Z：只调θY，恒力下只接受最深Z峰值；不对称拟合适配旋转中心偏心，转前按回转包络额外卸力");
        sb.AppendLine("; 一个 [调平N] 段 = 一个方案；流程里用「调平行（压力法）」+ 方案名引用");
        sb.AppendLine("; 力的单位 = 该压力传感器的工程单位（如 kPa）；角度单位 = 度；行程单位 = 轴单位（μm）");
        sb.AppendLine();

        var index = 0;
        foreach (var p in profiles)
        {
            index++;
            sb.AppendLine($"[调平{index}]");
            sb.AppendLine($"名称={p.Name}");
            sb.AppendLine($"启用={(p.Enabled ? "是" : "否")}");
            sb.AppendLine($"备注={p.Note}");
            sb.AppendLine($"压力传感器={p.SensorName}");
            sb.AppendLine($"压轴={p.ZAxisName}");
            sb.AppendLine($"θ轴1={p.ThetaAxisName}");
            sb.AppendLine($"θ轴2={p.ThetaAxis2Name}");
            sb.AppendLine($"轮数={p.Rounds}");
            sb.AppendLine($"判据={p.MeasureModeText}");
            sb.AppendLine($"追加压入={F(p.PeakDepthUm)}");
            sb.AppendLine($"阈值压力={F(p.CurveThreshold)}");
            sb.AppendLine($"从中间开始扫={(p.ScanFromCenter ? "是" : "否")}");
            sb.AppendLine($"快速扫掠={(p.FastSweep ? "是" : "否")}");
            sb.AppendLine($"扫掠停留={p.SweepSettleMs}");
            sb.AppendLine($"双向扫描={(p.DoublePass ? "是" : "否")}");
            sb.AppendLine($"深度双向扫描={(p.DepthDoublePass ? "是" : "否")}");
            sb.AppendLine($"目标力={F(p.TargetForce)}");
            sb.AppendLine($"低力={F(p.ForceLow)}");
            sb.AppendLine($"力上限={F(p.ForceLimit)}");
            sb.AppendLine($"扫描半角={F(p.HalfAngleDegrees)}");
            sb.AppendLine($"扫描步长={F(p.StepDegrees)}");
            sb.AppendLine($"采样点数={p.Points}");
            sb.AppendLine($"最大角度={F(p.MaxAngleDegrees)}");
            sb.AppendLine($"θ速度={F(p.ThetaSpeedPps)}");
            sb.AppendLine($"快进速度={F(p.ApproachSpeed)}");
            sb.AppendLine($"细压速度={F(p.PressSpeed)}");
            sb.AppendLine($"退让速度={F(p.BackoffSpeed)}");
            sb.AppendLine($"退开距离={F(p.Clearance)}");
            sb.AppendLine($"停留毫秒={p.DwellMs}");
            sb.AppendLine($"超时秒={F(p.TimeoutSeconds)}");
            sb.AppendLine("; ---- 几何类（四点 / 间隙三点）专用 ----");
            sb.AppendLine($"X轴={p.XAxisName}");
            sb.AppendLine($"Y轴={p.YAxisName}");
            sb.AppendLine($"X方向修正轴={p.TiltXAxisName}");
            sb.AppendLine($"Y方向修正轴={p.TiltYAxisName}");
            sb.AppendLine($"X方向反向={(p.TiltXReversed ? "是" : "否")}");
            sb.AppendLine($"Y方向反向={(p.TiltYReversed ? "是" : "否")}");
            sb.AppendLine($"取点间距={F(p.ProbeSpanUm)}");
            sb.AppendLine($"取点中心X={(double.IsNaN(p.ProbeCenterX) ? "" : F(p.ProbeCenterX))}");
            sb.AppendLine($"取点中心Y={(double.IsNaN(p.ProbeCenterY) ? "" : F(p.ProbeCenterY))}");
            sb.AppendLine($"取点力={F(p.ProbeForce)}");
            sb.AppendLine($"取点力带宽={F(p.ProbeForceTolerance)}");
            sb.AppendLine($"预测悬停间隙={F(p.ProbeApproachGapUm)}");
            sb.AppendLine($"轻触步长={F(p.ProbeApproachStepUm)}");
            sb.AppendLine($"矩阵XX={F(p.MatrixXX)}");
            sb.AppendLine($"矩阵XY={F(p.MatrixXY)}");
            sb.AppendLine($"矩阵YX={F(p.MatrixYX)}");
            sb.AppendLine($"矩阵YY={F(p.MatrixYY)}");
            sb.AppendLine($"自动更新矩阵={(p.AutoCalibrateMatrix ? "是" : "否")}");
            sb.AppendLine($"倾斜公差={F(p.TiltToleranceDeg)}");
            sb.AppendLine($"最大修正角={F(p.MaxCorrectionDeg)}");
            sb.AppendLine($"间隙传感器={p.GapSensorName}");
            sb.AppendLine($"间隙采样={p.GapSamples}");
            sb.AppendLine("; ---- 单轴θY最深Z / 偏心补偿 ----");
            sb.AppendLine($"θY中心X偏置={F(p.ThetaYPivotOffsetXUm)}");
            sb.AppendLine($"θY中心Z偏置={F(p.ThetaYPivotOffsetZUm)}");
            sb.AppendLine($"接触区半长X={F(p.ThetaYContactHalfLengthUm)}");
            sb.AppendLine();
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    /// <summary>旧字段「定深压入」只提示一次（否则每个方案、每次载入都刷日志）。</summary>
    private static bool _legacyPeakDepthWarned;

    private static void Apply(ParallelAlignProfile p, string key, string value)
    {
        switch (key)
        {
            case "名称":
                p.Name = value;
                break;
            case "启用":
                p.Enabled = value is "是" or "true" or "True" or "1";
                break;
            case "备注":
                p.Note = value;
                break;
            case "压力传感器":
                p.SensorName = value;
                break;
            case "压轴":
            case "Z轴":
                p.ZAxisName = value;
                break;
            case "θ轴1":
            case "θ轴":
                p.ThetaAxisName = value;
                break;
            case "θ轴2":
                p.ThetaAxis2Name = value;
                break;
            case "轮数":
                if (int.TryParse(value, out var rounds)) p.Rounds = rounds;
                break;
            case "判据":
            case "测量方式":
                p.MeasureMode = ParallelAlignMeasureModes.Parse(value);
                break;
            case "阈值压力":
                if (TryParse(value, out var curveThreshold)) p.CurveThreshold = curveThreshold;
                break;
            case "从中间开始扫":
                p.ScanFromCenter = value is "是" or "true" or "True" or "1";
                break;
            case "快速扫掠":
                p.FastSweep = value is "是" or "true" or "True" or "1";
                break;
            case "扫掠停留":
                if (int.TryParse(value, out var sweepSettle)) p.SweepSettleMs = sweepSettle;
                break;
            case "追加压入":
                if (TryParse(value, out var peakDepth)) p.PeakDepthUm = peakDepth;
                break;
            case "定深压入":
            case "压入深度":
                // 旧字段：含义变了（以前是“刚接触后追加”，现在是“压到目标力后追加”），
                // 直接沿用会把 50μm 追加到一个已经压到目标力的状态上，容易撞力上限 → 按 0 处理
                p.PeakDepthUm = 0;
                if (!_legacyPeakDepthWarned)
                {
                    _legacyPeakDepthWarned = true;
                    ParallelAlignLog.Write($"配置里还有旧字段「定深压入={value}」：压力峰判据已改成" +
                                           "“先压到目标力再锁 Z”，旧值不再适用，已按「追加压入=0」处理；" +
                                           "请在「调平方案设置」里保存一次以更新配置");
                }
                break;
            case "双向扫描":
                p.DoublePass = value is "是" or "true" or "True" or "1";
                break;
            case "深度双向扫描":
                p.DepthDoublePass = value is "是" or "true" or "True" or "1";
                break;
            case "目标力":
                if (TryParse(value, out var force)) p.TargetForce = force;
                break;
            case "低力":
                if (TryParse(value, out var lowForce)) p.ForceLow = lowForce;
                break;
            case "力上限":
                if (TryParse(value, out var limit)) p.ForceLimit = limit;
                break;
            case "扫描半角":
                if (TryParse(value, out var half)) p.HalfAngleDegrees = half;
                break;
            case "扫描步长":
            case "转动步长":
                if (TryParse(value, out var stepDeg)) p.StepDegrees = stepDeg < 0 ? 0 : stepDeg;
                break;
            case "采样点数":
                if (int.TryParse(value, out var points)) p.Points = points;
                break;
            case "最大角度":
                if (TryParse(value, out var maxAngle)) p.MaxAngleDegrees = maxAngle;
                break;
            case "θ速度":
                if (TryParse(value, out var thetaSpeed)) p.ThetaSpeedPps = thetaSpeed;
                break;
            case "快进速度":
                if (TryParse(value, out var approach)) p.ApproachSpeed = approach;
                break;
            case "细压速度":
                if (TryParse(value, out var press)) p.PressSpeed = press;
                break;
            case "退让速度":
                if (TryParse(value, out var backoff)) p.BackoffSpeed = backoff;
                break;
            case "退开距离":
                if (TryParse(value, out var clearance)) p.Clearance = clearance;
                break;
            case "停留毫秒":
                if (int.TryParse(value, out var dwell)) p.DwellMs = dwell;
                break;
            case "超时秒":
                if (TryParse(value, out var timeout)) p.TimeoutSeconds = timeout;
                break;
            case "X轴":
                p.XAxisName = value;
                break;
            case "Y轴":
                p.YAxisName = value;
                break;
            case "X方向修正轴":
                p.TiltXAxisName = value;
                break;
            case "Y方向修正轴":
                p.TiltYAxisName = value;
                break;
            case "X方向反向":
            case "X方向符号":
                p.TiltXReversed = value is "是" or "true" or "True" or "1" || value.Trim().StartsWith("-");
                break;
            case "Y方向反向":
            case "Y方向符号":
                p.TiltYReversed = value is "是" or "true" or "True" or "1" || value.Trim().StartsWith("-");
                break;
            case "取点间距":
                if (TryParse(value, out var span)) p.ProbeSpanUm = span;
                break;
            case "取点中心X":
                p.ProbeCenterX = TryParse(value, out var cx) ? cx : double.NaN;
                break;
            case "取点中心Y":
                p.ProbeCenterY = TryParse(value, out var cy) ? cy : double.NaN;
                break;
            case "取点力":
                if (TryParse(value, out var probeForce)) p.ProbeForce = probeForce;
                break;
            case "取点力带宽":
                if (TryParse(value, out var probeForceTol)) p.ProbeForceTolerance = probeForceTol;
                break;
            case "预测悬停间隙":
                if (TryParse(value, out var approachGap)) p.ProbeApproachGapUm = approachGap;
                break;
            case "轻触步长":
                if (TryParse(value, out var approachStep)) p.ProbeApproachStepUm = approachStep;
                break;
            case "矩阵XX":
                if (TryParse(value, out var mxx)) p.MatrixXX = mxx;
                break;
            case "矩阵XY":
                if (TryParse(value, out var mxy)) p.MatrixXY = mxy;
                break;
            case "矩阵YX":
                if (TryParse(value, out var myx)) p.MatrixYX = myx;
                break;
            case "矩阵YY":
                if (TryParse(value, out var myy)) p.MatrixYY = myy;
                break;
            case "自动更新矩阵":
                p.AutoCalibrateMatrix = value is "是" or "true" or "True" or "1";
                break;
            case "倾斜公差":
                if (TryParse(value, out var tol)) p.TiltToleranceDeg = tol;
                break;
            case "最大修正角":
                if (TryParse(value, out var maxCorr)) p.MaxCorrectionDeg = maxCorr;
                break;
            case "间隙传感器":
                p.GapSensorName = value;
                break;
            case "间隙采样":
                if (int.TryParse(value, out var gapSamples)) p.GapSamples = gapSamples;
                break;
            case "θY中心X偏置":
            case "旋转中心X偏置":
                if (TryParse(value, out var pivotX)) p.ThetaYPivotOffsetXUm = pivotX;
                break;
            case "θY中心Z偏置":
            case "旋转中心Z偏置":
                if (TryParse(value, out var pivotZ)) p.ThetaYPivotOffsetZUm = pivotZ;
                break;
            case "接触区半长X":
                if (TryParse(value, out var halfLength)) p.ThetaYContactHalfLengthUm = halfLength;
                break;
        }
    }

    private static string F(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static bool TryParse(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
           || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
}

/// <summary>调平方案全局持有者（设置窗口 / 流程执行共用）。</summary>
public static class ParallelAlignHub
{
    private static readonly object Gate = new();
    private static readonly ParallelAlignStore Store = new();
    private static IReadOnlyList<ParallelAlignProfile> _profiles = Load();

    public static string ConfigPath => Store.Path;

    public static IReadOnlyList<ParallelAlignProfile> Profiles
    {
        get
        {
            lock (Gate)
                return _profiles;
        }
    }

    /// 取所有方案名称列表。
    public static IReadOnlyList<string> Names()
        => Profiles.Where(p => p.Enabled).Select(p => p.Name).ToArray();

    public static ParallelAlignProfile? Find(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? null
            : Profiles.FirstOrDefault(p =>
                string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static void Update(IEnumerable<ParallelAlignProfile> profiles)
    {
        lock (Gate)
        {
            var list = profiles.Select(p => p.Clone()).ToList();
            Store.Save(list);
            _profiles = list;
        }
    }

    public static void Reload()
    {
        lock (Gate)
            _profiles = Load();
    }

    private static IReadOnlyList<ParallelAlignProfile> Load()
    {
        try
        {
            return new ParallelAlignStore().Load();
        }
        catch
        {
            return Array.Empty<ParallelAlignProfile>();
        }
    }
}
