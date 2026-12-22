using System.IO;
using System.Text;
using AwgWpf.Beam;

namespace AwgWpf.Coupling;

/// <summary>切通道的方式。</summary>
public enum ChannelSwitchMode
{
    /// <summary>光开关 1×4。</summary>
    OpticalSwitch = 0,

    /// <summary>移动分析仪轴（现场：输出Y 按通道间距平移）。</summary>
    AxisMove = 1
}

public static class ChannelSwitchModeText
{
    /// 「切换光开关」方式的界面文本。
    public const string OpticalText = "光开关";
    /// 「移动分析仪轴」方式的界面文本。
    public const string AxisMoveText = "移动分析仪轴";

    public static IReadOnlyList<string> All { get; } = new[] { AxisMoveText, OpticalText };

    /// 把枚举值转成界面显示文本。
    public static string ToText(ChannelSwitchMode mode)
        => mode == ChannelSwitchMode.OpticalSwitch ? OpticalText : AxisMoveText;

    /// 从界面文本解析回枚举值（无法识别时用默认值）。
    public static ChannelSwitchMode Parse(string? text)
        => (text ?? "").Contains("光开关", StringComparison.Ordinal)
            ? ChannelSwitchMode.OpticalSwitch
            : ChannelSwitchMode.AxisMove;
}

/// <summary>光角度用光斑的哪个位置：峰值位置（稳）还是质心（重心，噪声敏感）。</summary>
public enum SpotPositionSource
{
    /// <summary>峰值位置（推荐：现场质心 σ 40~1600μm，峰值只有几 μm）。</summary>
    Peak = 0,

    /// <summary>质心。</summary>
    Centroid = 1
}

public static class SpotPositionSourceText
{
    /// 判据「峰值强度」的界面文本。
    public const string PeakText = "峰值位置";
    /// 判据「质心位置」的界面文本。
    public const string CentroidText = "质心";

    public static IReadOnlyList<string> All { get; } = new[] { PeakText, CentroidText };

    /// 把枚举值转成界面显示文本。
    public static string ToText(SpotPositionSource source)
        => source == SpotPositionSource.Centroid ? CentroidText : PeakText;

    /// 从界面文本解析回枚举值（无法识别时用默认值）。
    public static SpotPositionSource Parse(string? text)
        => (text ?? "").Contains("质心", StringComparison.Ordinal)
            ? SpotPositionSource.Centroid
            : SpotPositionSource.Peak;
}

/// <summary>
/// 光角度 / 发散角计算的一个方案（对应原工程「远近场坐标计算」页）。
/// <para>
/// 原工程的算法（frmMain.cs）：
/// <list type="bullet">
/// <item>光角度：<c>θ = (远场质心 − 近场质心) / (远场 z − 近场 z)</c>，小角度近似，再加角度偏置；</item>
/// <item>发散角：<c>θ = (远场宽度 − 近场宽度) / 距离</c>（用直径差 → **全角**）。</item>
/// </list>
/// 两式的量纲都是「同一单位长度 / 单位长度」，所以只要两边都用 μm 就行（原工程也是这么抵消的）。
/// </para>
/// <para>
/// 现场要处理的三件事（这个方案都包含了）：
/// ① 光开关切首/尾通道，并用**通道间距**把角度差折算成通道间角度梯度；
/// ② 抓数据前先把**光斑移到分析仪中间**（单独指定控制分析仪的 X/Y 轴，Z 轴可选）；
/// ③ 光斑会跳：每次采多个点，算中值与 σ，跳动超标就重试，仍超标就报错。
/// </para>
/// </summary>
public sealed class OpticalAngleProfile
{
    /// 名称。
    public string Name { get; set; } = "光角度方案1";

    /// 是否启用。
    public bool Enabled { get; set; } = true;

    /// 备注说明。
    public string Note { get; set; } = "";

    // ---------------- 采集 ----------------

    /// <summary>用哪个光斑指标当宽度（和「找最小光斑」一致）。</summary>
    public BeamSpotMetric Metric { get; set; } = BeamSpotMetric.ClipWidth;

    /// <summary>
    /// 光角度用光斑的哪个**位置**算：
    /// <para>
    /// <b>峰值位置（默认）</b>比质心稳得多 —— 现场日志里质心 σ 40~1600μm，峰值才几 μm：
    /// 质心是「重心」，边缘噪声/光斑被裁/背景底噪都会拉偏它；峰值位置只看最亮那根缝。
    /// 原工程 GetAVEDataXY / GetGBAVEDataXY 读的也是峰值那一类位置。
    /// </para>
    /// </summary>
    public SpotPositionSource PositionSource { get; set; } = SpotPositionSource.Peak;

    /// <summary>每次「读一次」内部取几帧中值（1 = 最快；噪声大给 3）。</summary>
    public int Frames { get; set; } = 1;

    /// <summary>每次到位后等多久再读（ms），机械停稳 + 光斑仪刷新。</summary>
    public int SettleMs { get; set; } = 300;

    // ---------------- 抗跳动（多点采样） ----------------

    /// <summary>每个点采几次（取中值），至少 1。</summary>
    public int Samples { get; set; } = 3;

    /// <summary>两次采样之间等多久（ms）。</summary>
    public int SampleIntervalMs { get; set; } = 120;

    /// <summary>质心跳动上限（μm，标准差）：超了就重试（0 = 不判）。</summary>
    public double MaxCentroidJitterUm { get; set; } = 15;

    /// <summary>宽度跳动上限（μm，标准差）：超了就重试（0 = 不判）。</summary>
    public double MaxWidthJitterUm { get; set; } = 10;

    /// <summary>跳动超标重试次数。</summary>
    public int JitterRetries { get; set; } = 2;

    /// <summary>重试后仍超标：true = 直接失败；false = 记日志继续用中值。</summary>
    public bool FailOnJitter { get; set; } = true;

    // ---------------- 远近场 ----------------

    /// <summary>远场轴（把光斑仪往远场方向挪的那根轴）。现场是 **Output X**。</summary>
    public string FarAxisName { get; set; } = "";

    /// <summary>远场往哪个方向挪：+1 = 正方向，-1 = 负方向。</summary>
    // 现场 输出X 的正方向已经压在软限位上，所以默认往负方向挪；跑之前会预检，越界会提示换方向
    public int FarDirection { get; set; } = 1;

    /// <summary>远近场距离（mm）。原工程填在 `参数信息 / 远近场距离`。</summary>
    public double FarDistanceMm { get; set; } = 5;

    /// <summary>勾 = 程序自己把远场轴挪过去；不勾 = 只按填的距离计算（外部已经摆好远近场）。</summary>
    public bool MoveFarAxis { get; set; } = true;

    /// <summary>远场轴移动速度（pps）。</summary>
    public double FarSpeedPps { get; set; } = 2000;

    /// <summary>
    /// 远近场**往返次数**：每趟都重采近场和远场，最后取平均。
    /// 重复性主要靠这个提上去 —— 单趟受停位/对焦漂移影响，2~3 趟平均能把随机误差压掉一半以上。
    /// </summary>
    public int FarPairs { get; set; } = 2;

    /// <summary>
    /// 远场轴用**绝对定位**往返（推荐）：先记住近场位置，然后绝对走到 近场+距离、再绝对走回近场位置。
    /// 不会把点动误差/回差一趟趟累起来，比相对移动重复性好。
    /// </summary>
    public bool UseAbsoluteFarMove { get; set; } = true;

    /// <summary>采数据前等光斑**稳定**：连续两次读数差小于容差才算稳。</summary>
    public int StableWaitMs { get; set; } = 150;

    /// <summary>稳定判定容差（μm）：连续两次质心/宽度都在这之内就认为稳定（现场光斑 σ≈2μm，给 10 比较实际）。</summary>
    public double StableToleranceUm { get; set; } = 10;

    /// <summary>稳定判定最多等几次（每次 StableWaitMs）。</summary>
    public int StableTries { get; set; } = 6;

    /// <summary>用「分析仪 Z 轴」来做远近场移动（而不是上面的远场轴）。</summary>
    public bool UseAnalyzerZForFarField { get; set; }

    // ---------------- 分析仪居中（单独指定 XYZ 轴） ----------------

    /// <summary>抓数据前先把光斑移到分析仪中间。</summary>
    public bool CenterBeforeMeasure { get; set; } = true;

    /// <summary>控制分析仪 X 的轴（把光斑往左右挪）。</summary>
    /// <summary>居中轴1（平移光斑的那根，现场是 Output Y）。</summary>
    public string AnalyzerXAxis { get; set; } = "";

    /// <summary>控制分析仪 Y 的轴（把光斑往上下挪）。</summary>
    /// <summary>居中轴2（上下那根，现场是 Output Z）。</summary>
    public string AnalyzerYAxis { get; set; } = "";

    /// <summary>控制分析仪 Z 的轴（对焦/远近场；可空）。</summary>
    public string AnalyzerZAxis { get; set; } = "";

    /// <summary>
    /// 每次测量前先**回到「光斑分析仪耦合位置」**（CouplingPositions.ini 里的一个命名位置）。
    /// 这样每个通道的起点都一样，不会因为上一次测量把轴挪偏而漂移。
    /// </summary>
    public bool UseCouplingPosition { get; set; } = true;

    /// <summary>用哪个耦合位置当「光斑分析仪耦合位置」。</summary>
    public string CouplingPositionName { get; set; } = "光斑仪耦合位";

    /// <summary>
    /// 参考通道居中完成后，把当前分析仪位置（Output X/Y/Z）**保存**回这个耦合位置，
    /// 也就是把「最优位置」记下来，下次测量从这里出发。
    /// </summary>
    public bool SaveCouplingPosition { get; set; } = true;

    /// <summary>居中目标：光斑仪坐标里的 X（默认 4500 = 分析仪中心）。</summary>
    public double CenterTargetX { get; set; }

    /// <summary>居中目标：光斑仪坐标里的 Y（默认 4500 = 分析仪中心）。</summary>
    public double CenterTargetY { get; set; }

    /// <summary>居中到位公差（μm）：两次坐标都进公差就认为居中完成。</summary>
    public double CenterToleranceUm { get; set; } = 20;

    /// <summary>居中最多迭代几次（每次按偏差挪一步）。</summary>
    public int CenterMaxIterations { get; set; } = 8;

    /// <summary>居中时单步最大行程（μm），防止一次挪过头。</summary>
    public double CenterMaxStepUm { get; set; } = 400;

    /// <summary>居中移动速度（pps）。</summary>
    public double CenterSpeedPps { get; set; } = 2000;

    /// <summary>居中标定时每根轴先挪多远（μm）：挪它看光斑往哪走，用来解方向/交叉。</summary>
    public double CenterProbeStepUm { get; set; } = 200;

    /// <summary>X 方向反了（挪 +X 光斑反而往 −X 走）就勾上。</summary>
    public bool CenterInvertX { get; set; }

    /// <summary>Y 方向反了就勾上。</summary>
    public bool CenterInvertY { get; set; }

    // ---------------- 光开关 / 通道间距 ----------------

    /// <summary>
    /// 切通道的方式：
    /// <list type="bullet">
    /// <item><b>移动分析仪轴（默认）</b>：分析仪装在输出 XYZ 上，靠**输出Y**按「通道间距」平移去测下一个通道
    ///（现场：间距填 −4423，切到 2 通道时输出Y 先往负方向走 4423μm）；</item>
    /// <item>光开关：用 1×4 光开关切。</item>
    /// </list>
    /// </summary>
    public ChannelSwitchMode SwitchMode => UseOpticalSwitch && MoveChannelAxis
        ? ChannelSwitchMode.OpticalSwitch
        : ChannelSwitchMode.AxisMove;

    /// <summary>
    /// 测量范围：0 = 首尾都测，1 = 只测首通道，2 = 只测尾通道（存在方案里，耦合流程也能指定）。
    /// </summary>
    public int RunScope { get; set; }

    public string RunScopeText => RunScope switch
    {
        1 => "只测首通道",
        2 => "只测尾通道",
        _ => "首尾都测"
    };

    /// <summary>切通道时**先切光开关**（现场用 1×4 光开关选通道）。</summary>
    public bool UseOpticalSwitch { get; set; } = true;

    /// <summary>切完光开关后再**平移分析仪轴**（输出Y 走「通道间距」，把光斑重新对到分析仪视场里）。</summary>
    public bool MoveChannelAxis { get; set; } = true;

    /// <summary>通道切换轴（平移分析仪那根，现场是 Output Y）。</summary>
    public string ChannelAxisName { get; set; } = "";

    /// <summary>
    /// 相邻通道的位移（μm，**带方向**）：切到下一通道时这根轴走这么远。
    /// 现场填 −4423 = 往负方向走 4423μm。
    /// </summary>
    public double ChannelStepMicrons { get; set; } = -4423;

    /// <summary>参考通道：先在这个通道上对好位置（之后按 间距×(通道−参考) 平移）。</summary>
    public int ReferenceChannel { get; set; } = 1;



    /// <summary>首通道（1~4）。</summary>
    public int FirstChannel { get; set; } = 1;

    /// <summary>尾通道（1~4）。</summary>
    public int LastChannel { get; set; } = 4;

    /// <summary>切通道后等多久（ms）。</summary>
    public int SwitchSettleMs { get; set; } = 300;

    /// <summary>相邻通道间距（μm，默认 127 = 原工程注释里的 7×127=889）。</summary>
    public double ChannelPitchMicrons { get; set; }

    /// <summary>
    /// 首尾通道间距（μm）。0 = 用「通道间距 ×（尾−首）」自动算；
    /// 填了就按填的算（直接量首尾中心的距离时用）。
    /// </summary>
    public double ChannelSpacingMicrons { get; set; }

    /// <summary>实际使用的首尾通道间距（μm）。</summary>
    public double EffectiveSpacingMicrons => ChannelSpacingMicrons > 0
        ? ChannelSpacingMicrons
        : ChannelPitchMicrons * Math.Abs(LastChannel - FirstChannel);

    // ---------------- 计算 ----------------

    /// <summary>X 角度偏置（度）：原工程的 XAngleOffset。</summary>
    public double AngleOffsetX { get; set; }

    /// <summary>Y 角度偏置（度）：原工程的 YAngleOffset。</summary>
    public double AngleOffsetY { get; set; }

    /// <summary>首尾通道允许的光角度差（度）：超了结论标红。</summary>
    public double AngleToleranceDeg { get; set; } = 0.02;

    // ---------------- 自动角度耦合（闭环） ----------------

    public bool AutoAngleCoupling { get; set; }

    /// <summary>校正 X 方向出光角度的轴（默认 输入θY）。</summary>
    public string AngleCorrectionAxisX { get; set; } = "输入Y";

    /// <summary>校正 Y 方向出光角度的轴（默认 输入θX）。</summary>
    public string AngleCorrectionAxisY { get; set; } = "输入X";

    /// <summary>校正首尾角度差的轴（默认 输入θZ）。</summary>
    public string AngleDiffCorrectionAxis { get; set; } = "输入θZ";

    /// <summary>目标出光角度 X（度，一般 0）。</summary>
    public double TargetAngleXDeg { get; set; }

    /// <summary>目标出光角度 Y（度，一般 0）。</summary>
    public double TargetAngleYDeg { get; set; }

    /// <summary>
    /// <summary>
    /// 自动角度耦合时，每个通道的近场/远场都先把光斑居中再测（默认开）。
    /// 距离远/角度大时远场光斑会跑出视场，必须居中；关掉只在光斑始终在视场中间时用。
    /// </summary>
    public bool AutoAngleCenterSpot { get; set; } = true;

    /// <summary>
    /// 首尾差的方向：0=自动（取 X/Y 里差得大的那个方向）、1=X 方向角度差、2=Y 方向角度差。
    /// 通道排列沿哪个光斑方向，就填哪个方向。
    /// </summary>
    /// 首尾差的方向：0=自动（取 X/Y 里差得大的那个方向）、1=X 方向角度差、2=Y 方向角度差。
    /// 通道排列沿哪个光斑方向，就填哪个方向。
    /// </summary>
    public int AngleDiffDirection { get; set; }

    /// <summary>目标首尾角度差（度，一般 0 = 首尾平行）。</summary>
    public double TargetAngleDiffDeg { get; set; }

    /// <summary>合格范围（度）：三个误差都小于它就算耦合合格。</summary>
    public double AngleCoupleToleranceDeg { get; set; } = 0.01;

    /// <summary>标定灵敏度时的试探角（度）。</summary>
    public double AngleProbeDeg { get; set; } = 0.02;

    /// <summary>标定灵敏度时线性轴（输入X/输入Y，μm）的试探量：原工程用「角度差×步进系数」折成 μm 走。</summary>
    public double AngleProbeLinearMicrons { get; set; } = 20;

    /// <summary>单次最大调整角（度）。</summary>
    public double AngleMaxStepDeg { get; set; } = 0.2;

    /// <summary>线性轴单次最大调整量（μm）。</summary>
    public double AngleMaxStepLinearMicrons { get; set; } = 200;

    /// <summary>最大迭代次数。</summary>
    public int AngleMaxIterations { get; set; } = 8;

    /// <summary>阻尼（0.3~1）：每步只走误差的这么多，防止过冲。</summary>
    public double AngleDamping { get; set; } = 0.9;

    // ---------------- 均匀角度几何校正 ----------------

    /// <summary>均匀角度计算的几何跨度（mm）。</summary>
    public double UniformAngleSpanMm { get; set; } = 35;

    /// <summary>相邻输出通道的实际中心间距（μm）。</summary>
    public double UniformAngleOutputSpacingMicrons { get; set; } = 127;

    /// <summary>单次均匀角度校正允许的最大角度误差（度）。</summary>
    public double UniformAngleCorrectionLimitDeg { get; set; } = 0.2;

    /// <summary>均匀角度测量和运动的总超时（秒）。</summary>
    public int UniformAngleTimeoutSeconds { get; set; } = 120;

    /// 判据的中文显示文本。
    public string MetricText => BeamSpotMetrics.ToText(Metric);

    public string PositionSourceText => PositionSource == SpotPositionSource.Peak ? "峰值位置" : "质心";

    public string FarDirectionText => FarDirection >= 0 ? "正方向" : "负方向";

    public string DistanceText => $"{FarDistanceMm:0.###} mm";

    public string ChannelText
    {
        get
        {
            var parts = new List<string>();
            if (UseOpticalSwitch)
                parts.Add("光开关");
            if (MoveChannelAxis)
                parts.Add($"平移{ChannelAxisName} {ChannelStepMicrons:0.###}μm/通道");
            return parts.Count == 0
                ? "不切通道（只测当前）"
                : $"{string.Join(" → ", parts)}：{FirstChannel} → {LastChannel}（参考 CH{ReferenceChannel}）";
        }
    }

    public string SpacingText
    {
        get
        {
            var spacing = EffectiveSpacingMicrons;
            if (spacing <= 0)
                return "未设";

            return ChannelSpacingMicrons > 0
                ? $"{spacing:0.###} μm（直接填）"
                : $"{spacing:0.###} μm（{ChannelPitchMicrons:0.###}×{Math.Abs(LastChannel - FirstChannel)}）";
        }
    }

    public string CenterText => CenterBeforeMeasure
        ? $"抓数据前居中到 ({CenterTargetX:0.#}, {CenterTargetY:0.#}) ±{CenterToleranceUm:0.#}μm" +
          $"（X={AnalyzerXAxis}，Y={AnalyzerYAxis}{(string.IsNullOrWhiteSpace(AnalyzerZAxis) ? "" : $"，Z={AnalyzerZAxis}")}）"
        : "不居中";

    public string JitterText => Samples <= 1
        ? "单次采样"
        : $"{Samples} 次取中值，间隔 {SampleIntervalMs}ms，跳动上限 质心 {MaxCentroidJitterUm:0.###}/宽度 {MaxWidthJitterUm:0.###}μm，重试 {JitterRetries} 次";

    /// 生成可读的描述文本。
    public string Describe()
        => $"{ChannelText}，远近场距离 {FarDistanceMm:0.###}mm" +
           (UseAnalyzerZForFarField && !string.IsNullOrWhiteSpace(AnalyzerZAxis)
               ? $"（用分析仪 Z「{AnalyzerZAxis}」挪）"
               : MoveFarAxis ? $"（自动移动「{FarAxisName}」）" : "（按已摆好的位置算）") +
            $"；首尾间距 {SpacingText}；{CenterText}；{JitterText}；{RunScopeText}；远近场往返 {FarPairs} 趟" +
            (UseCouplingPosition
                ? $"；测前回耦合位置「{CouplingPositionName}」" + (SaveCouplingPosition ? "，参考通道居中后存回去" : "")
                : "");

    /// 启用状态的中文文本。
    public string StateText => Enabled ? "启用" : "停用";

    /// 界面提示文本（方案摘要）。
    public string Tooltip => $"{Name}\n{Describe()}" + (string.IsNullOrWhiteSpace(Note) ? "" : $"\n{Note}");

    /// 深拷贝。
    public OpticalAngleProfile Clone() => (OpticalAngleProfile)MemberwiseClone();

    public static OpticalAngleProfile CreateDefault(int index) => new()
    {
        Name = $"光角度方案{Math.Max(1, index)}",
        ChannelPitchMicrons = 127
    };
}

/// <summary>OpticalAngle.ini 读写（一个 [光角度N] 段 = 一个方案）。</summary>
public sealed class OpticalAngleStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public OpticalAngleStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("OpticalAngle.ini");

    public List<OpticalAngleProfile> Load()
    {
        var list = new List<OpticalAngleProfile>();
        if (!File.Exists(Path))
            return list;

        OpticalAngleProfile? current = null;
        try
        {
            foreach (var raw in File.ReadAllLines(Path, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                    continue;

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    current = new OpticalAngleProfile();
                    list.Add(current);
                    continue;
                }

                var index = line.IndexOf('=');
                if (current is null || index <= 0)
                    continue;

                Apply(current, line[..index].Trim(), line[(index + 1)..].Trim());
            }
        }
        catch
        {
            // 读不出来就是空列表，页面还能打开
        }

        list.RemoveAll(p => string.IsNullOrWhiteSpace(p.Name));
        return list;
    }

    public void Save(IEnumerable<OpticalAngleProfile> profiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 光角度 / 发散角计算方案（耦合设置 → 光角度/发散角计算设置）");
        sb.AppendLine("; 光角度 = (远场质心-近场质心)/远近场距离；发散角(全角) = (远场宽度-近场宽度)/远近场距离");
        sb.AppendLine("; 通道间距：相邻通道间距(μm)×(尾-首) = 首尾间距，用来把角度差折算成通道间角度梯度");
        sb.AppendLine("; 分析仪居中：抓数据前用分析仪 X/Y 轴把光斑挪到 (目标X,目标Y)，Z 轴可用于远近场");
        sb.AppendLine("; 抗跳动：每点采 N 次取中值，超跳动上限就重试");
        sb.AppendLine();

        var index = 0;
        foreach (var p in profiles)
        {
            index++;
            sb.AppendLine($"[光角度{index}]");
            sb.AppendLine($"名称={p.Name}");
            sb.AppendLine($"启用={(p.Enabled ? "是" : "否")}");
            sb.AppendLine($"备注={p.Note}");
            sb.AppendLine($"宽度判据={BeamSpotMetrics.ToText(p.Metric)}");
            sb.AppendLine($"位置来源={p.PositionSourceText}");
            sb.AppendLine($"取帧数={p.Frames}");
            sb.AppendLine($"稳定毫秒={p.SettleMs}");
            sb.AppendLine($"采样次数={p.Samples}");
            sb.AppendLine($"采样间隔={p.SampleIntervalMs}");
            sb.AppendLine($"质心跳动上限={p.MaxCentroidJitterUm.ToString("0.####")}");
            sb.AppendLine($"宽度跳动上限={p.MaxWidthJitterUm.ToString("0.####")}");
            sb.AppendLine($"跳动重试={p.JitterRetries}");
            sb.AppendLine($"跳动失败即中止={(p.FailOnJitter ? "是" : "否")}");
            sb.AppendLine($"远场轴={p.FarAxisName}");
            sb.AppendLine($"远场方向={p.FarDirectionText}");
            sb.AppendLine($"远近场距离mm={p.FarDistanceMm.ToString("0.####")}");
            sb.AppendLine($"自动移动远场轴={(p.MoveFarAxis ? "是" : "否")}");
            sb.AppendLine($"远场轴速度={p.FarSpeedPps.ToString("0.####")}");
            sb.AppendLine($"远近场往返次数={p.FarPairs}");
            sb.AppendLine($"远场绝对定位={(p.UseAbsoluteFarMove ? "是" : "否")}");
            sb.AppendLine($"稳定等待毫秒={p.StableWaitMs}");
            sb.AppendLine($"稳定容差={p.StableToleranceUm.ToString("0.####")}");
            sb.AppendLine($"稳定判定次数={p.StableTries}");
            sb.AppendLine($"用分析仪Z做远场={(p.UseAnalyzerZForFarField ? "是" : "否")}");
            sb.AppendLine($"抓数据前居中={(p.CenterBeforeMeasure ? "是" : "否")}");
            sb.AppendLine($"分析仪X轴={p.AnalyzerXAxis}");
            sb.AppendLine($"分析仪Y轴={p.AnalyzerYAxis}");
            sb.AppendLine($"分析仪Z轴={p.AnalyzerZAxis}");
            sb.AppendLine($"居中目标X={p.CenterTargetX.ToString("0.####")}");
            sb.AppendLine($"居中目标Y={p.CenterTargetY.ToString("0.####")}");
            sb.AppendLine($"居中公差={p.CenterToleranceUm.ToString("0.####")}");
            sb.AppendLine($"居中迭代={p.CenterMaxIterations}");
            sb.AppendLine($"居中单步={p.CenterMaxStepUm.ToString("0.####")}");
            sb.AppendLine($"居中速度={p.CenterSpeedPps.ToString("0.####")}");
            sb.AppendLine($"居中探测步={p.CenterProbeStepUm.ToString("0.####")}");
            sb.AppendLine($"用耦合位置={(p.UseCouplingPosition ? "是" : "否")}");
            sb.AppendLine($"耦合位置名={p.CouplingPositionName}");
            sb.AppendLine($"居中后保存耦合位置={(p.SaveCouplingPosition ? "是" : "否")}");
            sb.AppendLine($"居中X反向={(p.CenterInvertX ? "是" : "否")}");
            sb.AppendLine($"居中Y反向={(p.CenterInvertY ? "是" : "否")}");
            sb.AppendLine($"用光开关={(p.UseOpticalSwitch ? "是" : "否")}");
            sb.AppendLine($"测量范围={p.RunScopeText}");
            sb.AppendLine($"平移通道轴={(p.MoveChannelAxis ? "是" : "否")}");
            sb.AppendLine($"通道轴={p.ChannelAxisName}");
            sb.AppendLine($"通道间距位移={p.ChannelStepMicrons.ToString("0.####")}");
            sb.AppendLine($"参考通道={p.ReferenceChannel}");
            sb.AppendLine($"首通道={p.FirstChannel}");
            sb.AppendLine($"尾通道={p.LastChannel}");
            sb.AppendLine($"切换等待={p.SwitchSettleMs}");
            sb.AppendLine($"通道间距={p.ChannelPitchMicrons.ToString("0.####")}");
            sb.AppendLine($"首尾间距={p.ChannelSpacingMicrons.ToString("0.####")}");
            sb.AppendLine($"X角度偏置={p.AngleOffsetX.ToString("0.####")}");
            sb.AppendLine($"Y角度偏置={p.AngleOffsetY.ToString("0.####")}");
            sb.AppendLine($"允许角度差={p.AngleToleranceDeg.ToString("0.####")}");
            sb.AppendLine($"自动角度耦合={(p.AutoAngleCoupling ? "是" : "否")}");
            sb.AppendLine($"校正轴X={p.AngleCorrectionAxisX}");
            sb.AppendLine($"校正轴Y={p.AngleCorrectionAxisY}");
            sb.AppendLine($"校正轴首尾差={p.AngleDiffCorrectionAxis}");
            sb.AppendLine($"目标角度X={p.TargetAngleXDeg.ToString("0.####")}");
            sb.AppendLine($"目标角度Y={p.TargetAngleYDeg.ToString("0.####")}");
            sb.AppendLine($"目标角度差={p.TargetAngleDiffDeg.ToString("0.####")}");
            sb.AppendLine($"首尾差方向={(p.AngleDiffDirection == 1 ? "X" : p.AngleDiffDirection == 2 ? "Y" : "自动")}");
            sb.AppendLine($"耦合时居中={(p.AutoAngleCenterSpot ? "是" : "否")}");
            sb.AppendLine($"角度合格范围={p.AngleCoupleToleranceDeg.ToString("0.####")}");
            sb.AppendLine($"角度试探角={p.AngleProbeDeg.ToString("0.####")}");
            sb.AppendLine($"线性试探量={p.AngleProbeLinearMicrons.ToString("0.####")}");
            sb.AppendLine($"线性最大步={p.AngleMaxStepLinearMicrons.ToString("0.####")}");
            sb.AppendLine($"角度最大步={p.AngleMaxStepDeg.ToString("0.####")}");
            sb.AppendLine($"角度迭代={p.AngleMaxIterations}");
            sb.AppendLine($"角度阻尼={p.AngleDamping.ToString("0.####")}");
            sb.AppendLine($"均匀角度跨度mm={p.UniformAngleSpanMm.ToString("0.####")}");
            sb.AppendLine($"均匀角度输出间距μm={p.UniformAngleOutputSpacingMicrons.ToString("0.####")}");
            sb.AppendLine($"均匀角度修正上限={p.UniformAngleCorrectionLimitDeg.ToString("0.####")}");
            sb.AppendLine($"均匀角度超时秒={p.UniformAngleTimeoutSeconds}");
            sb.AppendLine();
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static void Apply(OpticalAngleProfile p, string key, string value)
    {
        switch (key)
        {
            case "名称": p.Name = value; break;
            case "启用": p.Enabled = value is "是" or "true" or "True" or "1"; break;
            case "备注": p.Note = value; break;
            case "宽度判据": p.Metric = BeamSpotMetrics.Parse(value); break;
            case "位置来源": p.PositionSource = SpotPositionSourceText.Parse(value); break;
            case "远场方向": p.FarDirection = value.StartsWith('负') ? -1 : 1; break;
            case "取帧数": if (int.TryParse(value, out var f)) p.Frames = f; break;
            case "稳定毫秒": if (int.TryParse(value, out var s)) p.SettleMs = s; break;
            case "采样次数": if (int.TryParse(value, out var n)) p.Samples = n; break;
            case "采样间隔": if (int.TryParse(value, out var si)) p.SampleIntervalMs = si; break;
            case "质心跳动上限": if (double.TryParse(value, out var cj)) p.MaxCentroidJitterUm = cj; break;
            case "宽度跳动上限": if (double.TryParse(value, out var wj)) p.MaxWidthJitterUm = wj; break;
            case "跳动重试": if (int.TryParse(value, out var jr)) p.JitterRetries = jr; break;
            case "跳动失败即中止": p.FailOnJitter = value is "是" or "true" or "True" or "1"; break;
            case "远场轴": p.FarAxisName = value; break;
            case "远近场距离mm": if (double.TryParse(value, out var d)) p.FarDistanceMm = d; break;
            case "自动移动远场轴": p.MoveFarAxis = value is "是" or "true" or "True" or "1"; break;
            case "远场轴速度": if (double.TryParse(value, out var v)) p.FarSpeedPps = v; break;
            case "远近场往返次数": if (int.TryParse(value, out var fp)) p.FarPairs = fp; break;
            case "远场绝对定位": p.UseAbsoluteFarMove = value is "是" or "true" or "True" or "1"; break;
            case "稳定等待毫秒": if (int.TryParse(value, out var stw)) p.StableWaitMs = stw; break;
            case "稳定容差": if (double.TryParse(value, out var st)) p.StableToleranceUm = st; break;
            case "稳定判定次数": if (int.TryParse(value, out var str)) p.StableTries = str; break;
            case "用分析仪Z做远场": p.UseAnalyzerZForFarField = value is "是" or "true" or "True" or "1"; break;
            case "抓数据前居中": p.CenterBeforeMeasure = value is "是" or "true" or "True" or "1"; break;
            case "分析仪X轴": p.AnalyzerXAxis = value; break;
            case "分析仪Y轴": p.AnalyzerYAxis = value; break;
            case "分析仪Z轴": p.AnalyzerZAxis = value; break;
            case "居中目标X": if (double.TryParse(value, out var tx)) p.CenterTargetX = tx; break;
            case "居中目标Y": if (double.TryParse(value, out var ty)) p.CenterTargetY = ty; break;
            case "居中公差": if (double.TryParse(value, out var tol2)) p.CenterToleranceUm = tol2; break;
            case "居中迭代": if (int.TryParse(value, out var it)) p.CenterMaxIterations = it; break;
            case "居中单步": if (double.TryParse(value, out var ms)) p.CenterMaxStepUm = ms; break;
            case "居中速度": if (double.TryParse(value, out var cs)) p.CenterSpeedPps = cs; break;
            case "居中探测步": if (double.TryParse(value, out var cps)) p.CenterProbeStepUm = cps; break;
            case "用耦合位置": p.UseCouplingPosition = value is "是" or "true" or "True" or "1"; break;
            case "耦合位置名": p.CouplingPositionName = value; break;
            case "居中后保存耦合位置": p.SaveCouplingPosition = value is "是" or "true" or "True" or "1"; break;
            case "居中X反向": p.CenterInvertX = value is "是" or "true" or "True" or "1"; break;
            case "居中Y反向": p.CenterInvertY = value is "是" or "true" or "True" or "1"; break;
            case "切通道方式": p.UseOpticalSwitch = value.StartsWith('光'); break;
            case "平移通道轴": p.MoveChannelAxis = value is "是" or "true" or "True" or "1"; break;
            case "用光开关": p.UseOpticalSwitch = value is "是" or "true" or "True" or "1"; break;
            case "测量范围": p.RunScope = value.Contains("首") && !value.Contains("尾") ? 1 : value.Contains("尾") ? 2 : 0; break;
            case "通道轴": p.ChannelAxisName = value; break;
            case "通道间距位移": if (double.TryParse(value, out var cstep)) p.ChannelStepMicrons = cstep; break;
            case "参考通道": if (int.TryParse(value, out var refch)) p.ReferenceChannel = refch; break;
            case "首通道": if (int.TryParse(value, out var c1)) p.FirstChannel = c1; break;
            case "尾通道": if (int.TryParse(value, out var c2)) p.LastChannel = c2; break;
            case "切换等待": if (int.TryParse(value, out var sw)) p.SwitchSettleMs = sw; break;
            case "通道间距": if (double.TryParse(value, out var pitch)) p.ChannelPitchMicrons = pitch; break;
            case "首尾间距": if (double.TryParse(value, out var sp)) p.ChannelSpacingMicrons = sp; break;
            case "X角度偏置": if (double.TryParse(value, out var ox)) p.AngleOffsetX = ox; break;
            case "Y角度偏置": if (double.TryParse(value, out var oy)) p.AngleOffsetY = oy; break;
            case "允许角度差": if (double.TryParse(value, out var tol)) p.AngleToleranceDeg = tol; break;
            case "自动角度耦合": p.AutoAngleCoupling = value is "是" or "true" or "True" or "1"; break;
            case "校正轴X": p.AngleCorrectionAxisX = value; break;
            case "校正轴Y": p.AngleCorrectionAxisY = value; break;
            case "校正轴首尾差": p.AngleDiffCorrectionAxis = value; break;
            case "目标角度X": if (double.TryParse(value, out var ax)) p.TargetAngleXDeg = ax; break;
            case "目标角度Y": if (double.TryParse(value, out var ay)) p.TargetAngleYDeg = ay; break;
            case "目标角度差": if (double.TryParse(value, out var ad)) p.TargetAngleDiffDeg = ad; break;
            case "首尾差方向": p.AngleDiffDirection = value switch { "X" or "x" => 1, "Y" or "y" => 2, _ => 0 }; break;
            case "耦合时居中": p.AutoAngleCenterSpot = value is "是" or "true" or "True" or "1"; break;
            case "角度合格范围": if (double.TryParse(value, out var at)) p.AngleCoupleToleranceDeg = at; break;
            case "角度试探角": if (double.TryParse(value, out var ap)) p.AngleProbeDeg = ap; break;
            case "线性试探量": if (double.TryParse(value, out var apl)) p.AngleProbeLinearMicrons = apl; break;
            case "线性最大步": if (double.TryParse(value, out var aml)) p.AngleMaxStepLinearMicrons = aml; break;
            case "角度最大步": if (double.TryParse(value, out var am)) p.AngleMaxStepDeg = am; break;
            case "角度迭代": if (int.TryParse(value, out var ai)) p.AngleMaxIterations = ai; break;
            case "角度阻尼": if (double.TryParse(value, out var adm)) p.AngleDamping = adm; break;
            case "均匀角度跨度mm": if (double.TryParse(value, out var uas)) p.UniformAngleSpanMm = uas; break;
            case "均匀角度输出间距μm": if (double.TryParse(value, out var uos)) p.UniformAngleOutputSpacingMicrons = uos; break;
            case "均匀角度修正上限": if (double.TryParse(value, out var ucl)) p.UniformAngleCorrectionLimitDeg = ucl; break;
            case "均匀角度超时秒": if (int.TryParse(value, out var uts)) p.UniformAngleTimeoutSeconds = uts; break;
        }
    }
}

/// <summary>OpticalAngle.ini 的进程内缓存。</summary>
public static class OpticalAngleHub
{
    private static readonly object Gate = new();
    private static readonly OpticalAngleStore Store = new();
    private static IReadOnlyList<OpticalAngleProfile> _profiles = Load();

    public static string ConfigPath => Store.Path;

    public static IReadOnlyList<OpticalAngleProfile> Profiles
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

    public static OpticalAngleProfile? Find(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? null
            : Profiles.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static void Update(IEnumerable<OpticalAngleProfile> profiles)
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

    private static IReadOnlyList<OpticalAngleProfile> Load()
    {
        try
        {
            return Store.Load();
        }
        catch
        {
            return Array.Empty<OpticalAngleProfile>();
        }
    }
}

/// <summary>
/// 一次「多点采样」的结果：中值 + 跳动（标准差）。
/// 光斑会跳，所以每个点都要看这两个数，跳得厉害就重试。
/// </summary>
public sealed record SpotSampleStats(
    double CentroidX,
    double CentroidY,
    double WidthX,
    double WidthY,
    double CentroidJitterX,
    double CentroidJitterY,
    double WidthJitterX,
    double WidthJitterY,
    int Count,
    int Attempts)
{
    public double MaxCentroidJitter => Math.Max(CentroidJitterX, CentroidJitterY);

    public double MaxWidthJitter => Math.Max(WidthJitterX, WidthJitterY);

    /// 是否有效。
    public bool IsValid => Count > 0 && double.IsFinite(CentroidX) && double.IsFinite(WidthX);

    public string JitterText => $"{Count} 点，质心σ {MaxCentroidJitter:0.###}μm，宽度σ {MaxWidthJitter:0.###}μm" +
                                (Attempts > 1 ? $"（重试 {Attempts - 1} 次）" : "");
}

/// <summary>一个通道在远近场的实测值 + 算出来的角度。</summary>
public sealed record ChannelAngleResult(
    int Channel,
    double NearCentroidX,
    double NearCentroidY,
    double NearWidthX,
    double NearWidthY,
    double FarCentroidX,
    double FarCentroidY,
    double FarWidthX,
    double FarWidthY,
    double AngleXDeg,
    double AngleYDeg,
    double DivergenceXDeg,
    double DivergenceYDeg,
    double DistanceMicrons,
    string JitterText = "",
    bool Centered = false)
{
    public string ChannelText => Channel <= 0 ? "当前" : $"CH{Channel}";

    public string CenteredText => Centered ? "已居中" : "未居中";

    public string Summary
        => $"光角度 X {AngleXDeg:+0.####;-0.####}° / Y {AngleYDeg:+0.####;-0.####}°，" +
           $"发散角(全角) X {DivergenceXDeg:0.####}° / Y {DivergenceYDeg:0.####}°";
}

/// <summary>光角度/发散角的计算结果（含首尾通道对比与通道间角度梯度）。</summary>
public sealed record OpticalAngleResult(
    bool Ok,
    string Message,
    IReadOnlyList<ChannelAngleResult> Channels,
    double DistanceMicrons,
    double SpacingMicrons)
{
    public ChannelAngleResult? First => Channels.Count > 0 ? Channels[0] : null;

    public ChannelAngleResult? Last => Channels.Count > 1 ? Channels[Channels.Count - 1] : null;

    /// <summary>首→尾 光角度差（度）。只有一个通道时为 NaN。</summary>
    public double DeltaAngleX => First is null || Last is null || Channels.Count < 2
        ? double.NaN
        : Last.AngleXDeg - First.AngleXDeg;

    public double DeltaAngleY => First is null || Last is null || Channels.Count < 2
        ? double.NaN
        : Last.AngleYDeg - First.AngleYDeg;

    public double DeltaDivergenceX => First is null || Last is null || Channels.Count < 2
        ? double.NaN
        : Last.DivergenceXDeg - First.DivergenceXDeg;

    public double DeltaDivergenceY => First is null || Last is null || Channels.Count < 2
        ? double.NaN
        : Last.DivergenceYDeg - First.DivergenceYDeg;

    /// <summary>通道间角度梯度（mrad/mm）：首尾角度差 ÷ 首尾间距。间距没设时为 NaN。</summary>
    public double GradientXmradPerMm => SpacingMicrons <= 0 || double.IsNaN(DeltaAngleX)
        ? double.NaN
        : DeltaAngleX * Math.PI / 180.0 * 1000.0 / (SpacingMicrons / 1000.0);

    public double GradientYmradPerMm => SpacingMicrons <= 0 || double.IsNaN(DeltaAngleY)
        ? double.NaN
        : DeltaAngleY * Math.PI / 180.0 * 1000.0 / (SpacingMicrons / 1000.0);

    public string Summary
        => Channels.Count == 0
            ? Message
            : $"测了 {Channels.Count} 个通道（远近场距离 {DistanceMicrons / 1000.0:0.###}mm" +
              (SpacingMicrons > 0 ? $"，首尾间距 {SpacingMicrons:0.###}μm" : "") + "）" +
              (Channels.Count >= 2
                  ? $"，首尾角度差 X {DeltaAngleX:+0.####;-0.####}° / Y {DeltaAngleY:+0.####;-0.####}°"
                  : "");
}

/// <summary>光角度计算的日志（Logs\OpticalAngle.log）。</summary>
public static class OpticalAngleLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("OpticalAngle");

    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "OpticalAngle.log");

    public static void Write(string message) => Log.Info(message);
}
