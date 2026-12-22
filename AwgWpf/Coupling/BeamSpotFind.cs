using System.IO;
using AwgWpf.Motion;
using System.Text;

namespace AwgWpf.Coupling;

/// <summary>找最小光斑用的判据（可以按需要选）。</summary>
public enum SpotFindMetric
{
    /// <summary>功率（功率计）：越大越好。</summary>
    Power = 0,

    /// <summary>光斑宽度（光斑仪）：越小越好（聚焦最好）。</summary>
    Width = 1,

    /// <summary>峰值强度（光斑仪）：越大越好。</summary>
    Peak = 2,

    /// <summary>
    /// 高斯质量（强度 × 拟合度，防假光）：越大越好。
    /// 假光（鬼像/杂散光）峰值可能很高，但高斯拟合度差、直径也不对，这个判据能压掉它。
    /// </summary>
    GaussQuality = 3
}

public static class SpotFindMetrics
{
    /// 判据「功率」的界面文本。
    public const string PowerText = "功率（功率计）";
    /// 判据「光斑宽度」的界面文本。
    public const string WidthText = "光斑宽度（光斑仪）";
    /// 判据「峰值强度」的界面文本。
    public const string PeakText = "峰值强度（光斑仪）";
    /// 判据「高斯质量」的界面文本（含防假光）。
    public const string GaussText = "高斯质量（强度×拟合度，防假光）";

    public static IReadOnlyList<string> All { get; } = new[] { PowerText, GaussText, WidthText, PeakText };

    /// 把枚举值转成界面显示文本。
    public static string ToText(SpotFindMetric metric) => metric switch
    {
        SpotFindMetric.Width => WidthText,
        SpotFindMetric.Peak => PeakText,
        SpotFindMetric.GaussQuality => GaussText,
        _ => PowerText
    };

    /// 从界面文本解析回枚举值（无法识别时用默认值）。
    public static SpotFindMetric Parse(string? text)
    {
        if ((text ?? "").Contains("宽度", StringComparison.Ordinal))
            return SpotFindMetric.Width;
        if ((text ?? "").Contains("高斯", StringComparison.Ordinal))
            return SpotFindMetric.GaussQuality;
        if ((text ?? "").Contains("峰值", StringComparison.Ordinal))
            return SpotFindMetric.Peak;
        return SpotFindMetric.Power;
    }

    /// <summary>这个判据是不是「越大越好」。</summary>
    public static bool IsMaximize(SpotFindMetric metric) => metric != SpotFindMetric.Width;

    /// <summary>这个判据要不要读光斑仪（宽度/峰值/高斯质量都要）。</summary>
    public static bool NeedsSpot(SpotFindMetric metric) => metric != SpotFindMetric.Power;
}

/// <summary>找哪个/哪些通道。</summary>
public enum SpotFindChannels
{
    First = 0,
    Last = 1,
    Both = 2
}

/// <summary>找哪一端（输入 / 输出 / 都找）。</summary>
public enum SpotFindSides
{
    Input = 0,
    Output = 1,
    Both = 2
}

public static class SpotFindTexts
{
    public static IReadOnlyList<string> ChannelOptions { get; } = new[] { "只找首通道", "只找尾通道", "首尾都找" };
    public static IReadOnlyList<string> SideOptions { get; } = new[] { "只找输入端", "只找输出端", "输入输出都找" };

    /// 通道选择项的中文文本。
    public static string Channels(SpotFindChannels c) => c switch
    {
        SpotFindChannels.Last => "只找尾通道",
        SpotFindChannels.Both => "首尾都找",
        _ => "只找首通道"
    };

    public static SpotFindChannels ParseChannels(string? text)
    {
        var t = text ?? "";
        if (t.Contains("尾") && !t.Contains("首"))
            return SpotFindChannels.Last;
        return t.Contains("首") && t.Contains("尾") ? SpotFindChannels.Both : (t.Contains("尾") ? SpotFindChannels.Last : SpotFindChannels.First);
    }

    /// 端选择项的中文文本。
    public static string Sides(SpotFindSides s) => s switch
    {
        SpotFindSides.Output => "只找输出端",
        SpotFindSides.Both => "输入输出都找",
        _ => "只找输入端"
    };

    public static SpotFindSides ParseSides(string? text)
    {
        var t = text ?? "";
        if (t.Contains("输入") && t.Contains("输出"))
            return SpotFindSides.Both;
        if (t.Contains("输出"))
            return SpotFindSides.Output;
        return SpotFindSides.Input;
    }
}

/// <summary>
/// 「多通道找最小光斑」方案：可选首/尾/首尾、输入/输出/双端、判据（功率/宽度/峰值），
/// 每端各配 X/Y 扫描轴与扫描参数，扫完居中、再确认一次，参考通道保存耦合位置，
/// 首尾都找时最后用 θZ 把首尾通道对齐。
/// </summary>
public sealed class BeamSpotFindProfile
{
    /// 名称。
    public string Name { get; set; } = "找光斑方案1";
    /// 是否启用。
    public bool Enabled { get; set; } = true;
    /// 备注说明。
    public string Note { get; set; } = "";

    // ---------------- 找哪些 ----------------

    /// 通道选择项的中文文本。
    public SpotFindChannels Channels { get; set; } = SpotFindChannels.Both;
    /// 端选择项的中文文本。
    public SpotFindSides Sides { get; set; } = SpotFindSides.Both;

    /// <summary>找光斑的判据。</summary>
    public SpotFindMetric Metric { get; set; } = SpotFindMetric.Power;

    /// <summary>判据=功率时，用哪个功率传感器（留空 = 第一个启用的「功率」传感器）。</summary>
    public string PowerSensorName { get; set; } = "";

    // ---------------- 防假光（鬼像 / 杂散光） ----------------

    /// <summary>开启「假光过滤」：高斯拟合度不够 / 高斯直径超限 / 峰值过低 的点一律算无效。</summary>
    public bool RejectFakeLight { get; set; } = true;

    /// <summary>高斯拟合度下限（%）：低于这个数就判为假光（真光斑一般 90% 以上）。</summary>
    public double GaussMinFitPercent { get; set; } = 85;

    /// <summary>
    /// 拟合度刻度：0 = 自动（≤1 认为是 0~1 小数，×100 换算成百分比），1 = 强制 ×100，2 = 就是百分比。
    /// 现场 BP209 驱动返回的是 0.5 这种小数（=50%），不换算会全被当假光。
    /// </summary>
    public int GaussFitScale { get; set; }

    public string GaussFitScaleText => GaussFitScale switch
    {
        1 => "×100（小数→%）",
        2 => "就是百分比",
        _ => "自动"
    };

    /// <summary>高斯直径上限（μm）：超过就判为假光（散开的光/杂散光直径很大）。</summary>
    public double GaussMaxDiameterUm { get; set; } = 1200;

    /// <summary>峰值强度下限（0 = 不判）：太弱的点直接跳过。</summary>
    public double GaussMinPeak { get; set; }

    // ---------------- 输入端轴 ----------------

    /// 输入侧 X 轴名。
    public string InputXAxis { get; set; } = "输入X";
    /// 输入侧 Y 轴名。
    public string InputYAxis { get; set; } = "输入Y";
    public string InputThetaZAxis { get; set; } = "输入θZ";

    // ---------------- 输出端轴 ----------------

    public string OutputXAxis { get; set; } = "输出X";
    public string OutputYAxis { get; set; } = "输出Y";
    public string OutputThetaZAxis { get; set; } = "输出θZ";

    // ---------------- 扫描参数（每端共用） ----------------

    /// <summary>粗扫范围（±μm）。</summary>
    public double ScanRange { get; set; } = 400;

    /// <summary>粗扫步距（μm）。</summary>
    public double ScanStep { get; set; } = 40;

    /// <summary>精扫范围（±μm）。</summary>
    public double FineRange { get; set; } = 40;

    /// <summary>精扫步距（μm）。</summary>
    public double FineStep { get; set; } = 5;

    // ---------------- X / Y 各自的扫描范围（0 = 用上面的通用值） ----------------

    /// <summary>X 轴粗扫范围（±μm），0 = 用通用 ScanRange。</summary>
    public double XScanRange { get; set; }

    /// <summary>X 轴粗扫步距（μm），0 = 用通用 ScanStep。</summary>
    public double XScanStep { get; set; }

    /// <summary>X 轴精扫范围（±μm），0 = 用通用 FineRange。</summary>
    public double XFineRange { get; set; }

    /// <summary>X 轴精扫步距（μm），0 = 用通用 FineStep。</summary>
    public double XFineStep { get; set; }

    /// <summary>Y 轴粗扫范围（±μm），0 = 用通用 ScanRange。</summary>
    public double YScanRange { get; set; }

    /// <summary>Y 轴粗扫步距（μm），0 = 用通用 ScanStep。</summary>
    public double YScanStep { get; set; }

    /// <summary>Y 轴精扫范围（±μm），0 = 用通用 FineRange。</summary>
    public double YFineRange { get; set; }

    /// <summary>Y 轴精扫步距（μm），0 = 用通用 FineStep。</summary>
    public double YFineStep { get; set; }

    public double RangeOfX => XScanRange > 0 ? XScanRange : ScanRange;

    public double StepOfX => XScanStep > 0 ? XScanStep : ScanStep;

    public double FineRangeOfX => XFineRange > 0 ? XFineRange : FineRange;

    public double FineStepOfX => XFineStep > 0 ? XFineStep : FineStep;

    public double RangeOfY => YScanRange > 0 ? YScanRange : ScanRange;

    public double StepOfY => YScanStep > 0 ? YScanStep : ScanStep;

    public double FineRangeOfY => YFineRange > 0 ? YFineRange : FineRange;

    public double FineStepOfY => YFineStep > 0 ? YFineStep : FineStep;

    /// <summary>扫描速度（pps）。</summary>
    public double SpeedPps { get; set; } = 3000;

    /// <summary>每点等待（ms）。</summary>
    public int SettleMs { get; set; } = 80;

    /// <summary>扫完后「再扫确认一次」。</summary>
    public bool ConfirmRescan { get; set; } = true;


    /// <summary>
    /// 粗扫最多采多少个点（默认 12）。范围填得很大时自动放大步距，
    /// 避免一次扫出 40~80 个点（现场一次 41 点要 25 秒）。
    /// </summary>
    public int MaxCoarsePoints { get; set; } = 12;

    /// <summary>
    /// 扫到高斯直径 ≤ 这个值就立刻停（0 = 关）。原工程就是「直径低于阈值马上 return」，
    /// 只对直径类判据（宽度 / 高斯质量）有效。
    /// </summary>
    public double StopWhenBelowUm { get; set; }

    /// <summary>扫哪些轴：0 = 先 X 后 Y（默认）；1 = 只扫 X；2 = 只扫 Y。</summary>
    public int ScanAxisMode { get; set; }

    public string ScanAxisModeText => ScanAxisMode switch
    {
        1 => "只扫 X",
        2 => "只扫 Y",
        _ => "先 X 后 Y"
    };

    /// <summary>没找到/出错时是否把轴退回扫描前的位置。</summary>
    public bool RestoreOnFail { get; set; } = true;

    // ---------------- 预扫描定位光斑仪（切完光开关、回耦合位置之后） ----------------

    /// <summary>
    /// 切完光开关、回耦合位置后，先用分析仪的横向轴（现场 输出y）在范围内扫一遍，
    /// 看光斑大约落在哪，把光斑仪挪到光斑附近再开始找。
    /// </summary>
    public bool ProbeBeforeFind { get; set; } = true;

    /// <summary>预扫描用的分析仪轴（横向，现场 输出y）。</summary>
    public string ProbeAxisName { get; set; } = "输出y";

    /// <summary>预扫描范围（±μm）。</summary>
    public double ProbeRange { get; set; } = 3000;

    /// <summary>预扫描步距（μm）。</summary>
    public double ProbeStep { get; set; } = 300;

    /// <summary>预扫描速度（pps）。</summary>
    public double ProbeSpeedPps { get; set; } = 3000;

    /// <summary>预扫描每点等待（ms）。</summary>
    public int ProbeSettleMs { get; set; } = 80;

    /// <summary>
    /// 预扫描判定「看到光斑」的峰值下限（0 = 自动用找到的最大峰值的一半）。
    /// </summary>
    public double ProbeMinPeak { get; set; }

    /// <summary>找到最好位置后，把 输入XY/θZ、输出XYZ 的坐标存成「首/尾通道最好位置」。</summary>
    /// <summary>
    /// 预扫定位后，先把光斑挪到光斑仪中心（用居中轴），再继续找。
    /// 预扫只能保证「看得到」，居中后直径/峰值才准。
    /// </summary>
    public bool CenterAfterProbe { get; set; } = true;

    public bool SaveBestPositions { get; set; } = true;

    /// <summary>精扫用「三点抛物线迭代」代替逐点扫（默认开，约 7~9 个点就收敛）。</summary>
    public bool FastFineSearch { get; set; } = true;

    /// <summary>精扫迭代轮数（每轮 2~3 个点）。</summary>
    public int FineIterations { get; set; } = 2;

    /// <summary>最佳点落在扫描边缘时，自动往那个方向扩展再扫（默认开）。</summary>
    public bool EdgeExtend { get; set; } = true;

    /// <summary>边缘最多扩展几次。</summary>
    public int EdgeExtendMax { get; set; } = 2;

    /// <summary>边缘扩展倍数（新范围 = 原范围 × 这个倍数）。</summary>
    public double EdgeExtendFactor { get; set; } = 2.0;
    /// <summary>采样次数（每点读几次取中值）。</summary>
    public int Samples { get; set; } = 1;

    // ---------------- 居中 ----------------

    /// <summary>每端扫完后把光斑挪到分析仪中心。</summary>
    public bool CenterAfterScan { get; set; } = true;

    /// <summary>居中轴1（控制光斑 X 的那根，现场 输出y）。</summary>
    public string CenterAxis1 { get; set; } = "输出y";

    /// <summary>居中轴2（控制光斑 Y 的那根，现场 输出Z）。</summary>
    public string CenterAxis2 { get; set; } = "输出Z";

    /// <summary>居中目标（光斑仪坐标）。</summary>
    public double CenterTargetX { get; set; }
    /// 居中的目标 Y 坐标（μm）。
    public double CenterTargetY { get; set; }

    /// <summary>居中公差（μm）。</summary>
    public double CenterToleranceUm { get; set; } = 30;

    /// <summary>居中最多迭代。</summary>
    public int CenterMaxIterations { get; set; } = 8;

    /// <summary>居中单步上限（μm）。</summary>
    public double CenterMaxStepUm { get; set; } = 400;

    /// <summary>居中标定探测步（μm）。</summary>
    public double CenterProbeStepUm { get; set; } = 200;

    // ---------------- 耦合位置 ----------------

    public bool UseCouplingPosition { get; set; } = true;
    /// 目标耦合位置名。
    public string CouplingPositionName { get; set; } = "光斑仪耦合位";
    public bool SaveCouplingPosition { get; set; } = true;

    // ---------------- 通道切换 ----------------

    public int FirstChannel { get; set; } = 1;
    /// 上次使用的通道（下次启动恢复）。
    public int LastChannel { get; set; } = 2;

    /// 是否使用光开关切换通道。
    public bool UseOpticalSwitch { get; set; } = true;
    /// 切通道后等待稳定的时间（ms）。
    public int SwitchSettleMs { get; set; } = 300;

    /// <summary>平移分析仪去下一个通道（按通道间距）。</summary>
    public bool MoveChannelAxis { get; set; } = true;
    public string ChannelAxisName { get; set; } = "输出y";
    public double ChannelStepMicrons { get; set; } = -4423;

    // ---------------- 首尾对齐（θZ） ----------------

    /// <summary>首尾都找完后，用输入/输出端的 θZ 把首尾通道对齐。</summary>
    public bool AlignChannels { get; set; } = true;

    /// <summary>对齐用哪一端的 θZ（跟找光斑的端一致时最直接）。</summary>
    public SpotFindSides AlignSide { get; set; } = SpotFindSides.Input;

    /// <summary>对齐目标：首尾最佳 X 差 ≤ 这个值（μm）就算对齐。</summary>
    public double AlignToleranceUm { get; set; } = 5;

    /// <summary>θZ 标定试探角度（度）。</summary>
    public double AlignProbeDeg { get; set; } = 0.2;

    /// <summary>θZ 单次最大调整角度（度），防止一下转过头。</summary>
    public double AlignMaxStepDeg { get; set; } = 2;

    /// <summary>对齐最多迭代次数。</summary>
    public int AlignMaxIterations { get; set; } = 4;

    /// <summary>
    /// 首尾插值对齐时，每次重新测「最佳 X」的局部找峰范围（±μm）：
    /// 以该通道上次最佳 X 为中心，用小范围三点抛物线找峰，比整段细扫快很多。
    /// </summary>
    public double InterpLocalRangeUm { get; set; } = 25;

    /// <summary>局部找峰的初始步距（μm）。</summary>
    public double InterpLocalStepUm { get; set; } = 5;

    /// <summary>
    /// 对齐完成后，把输入 X 平移回「首通道原来的最佳 X」，避免只做到首尾平行、整体偏移。
    /// </summary>
    public bool InterpCompensateX { get; set; } = true;

    // ---------------- θZ 扫角：找首尾通道 XY 最接近的角度 ----------------

    /// <summary>
    /// 找完首尾最好位置后，以首通道最好位置为参考，在 ±范围 内按步距转 θZ，
    /// 每个角度分别找首/尾通道的局部最佳 XY，取「两通道 XY 距离最小」的角度。
    /// </summary>
    public bool ThetaSweepEnabled { get; set; }

    /// <summary>扫角用的 θZ 轴（默认 输入θZ）。</summary>
    public string ThetaSweepAxisName { get; set; } = "输入θZ";

    /// <summary>扫角范围 ±（度）。</summary>
    public double ThetaSweepRangeDeg { get; set; } = 2;

    /// <summary>扫角步距（度）。</summary>
    public double ThetaSweepStepDeg { get; set; } = 0.5;

    /// <summary>每个角度下，每通道找最佳 XY 的局部范围 ±（μm）。</summary>
    public double ThetaSweepLocalRangeUm { get; set; } = 30;

    /// <summary>每个角度下，每通道找最佳 XY 的局部步距（μm）。</summary>
    public double ThetaSweepLocalStepUm { get; set; } = 10;

    /// <summary>扫完后再在最优点附近用 step/4 细扫一次。</summary>
    public bool ThetaSweepRefine { get; set; } = true;

    /// <summary>对齐后回到最佳位置（参考通道最佳坐标）。</summary>
    public bool RestoreBest { get; set; } = true;

    /// 判据的中文显示文本。
    public string MetricText => SpotFindMetrics.ToText(Metric);

    public string ChannelsText => SpotFindTexts.Channels(Channels);

    public string SidesText => SpotFindTexts.Sides(Sides);

    /// 生成可读的描述文本。
    public string Describe()
        => $"{ChannelsText}，{SidesText}，判据 {MetricText}" +
           (RejectFakeLight ? $"（防假光：拟合度≥{GaussMinFitPercent:0.#}%，直径≤{GaussMaxDiameterUm:0.#}μm）" : "") +
           $"；X 粗扫 ±{RangeOfX:0.#}/{StepOfX:0.#} 精扫 ±{FineRangeOfX:0.#}/{FineStepOfX:0.#}μm，" +
           $"Y 粗扫 ±{RangeOfY:0.#}/{StepOfY:0.#} 精扫 ±{FineRangeOfY:0.#}/{FineStepOfY:0.#}μm，" +
           (ConfirmRescan ? "，再扫确认" : "") +
           (CenterAfterScan ? $"，扫完居中 ±{CenterToleranceUm:0.#}μm" : "") +
           (AlignChannels && Channels == SpotFindChannels.Both ? $"，首尾用 θZ 对齐 ≤{AlignToleranceUm:0.#}μm" : "") +
           (ProbeBeforeFind ? $"；测前先扫 {ProbeAxisName} ±{ProbeRange:0.#}/{ProbeStep:0.#} 定位光斑" : "") +
           (SaveBestPositions ? "，存首/尾最好位置" : "") +
           (UseCouplingPosition ? $"；测前回耦合位置「{CouplingPositionName}」" : "");

    /// 启用状态的中文文本。
    public string StateText => Enabled ? "启用" : "停用";

    /// 界面提示文本（方案摘要）。
    public string Tooltip => $"{Name}\n{Describe()}" + (string.IsNullOrWhiteSpace(Note) ? "" : $"\n{Note}");

    /// 深拷贝。
    public BeamSpotFindProfile Clone() => (BeamSpotFindProfile)MemberwiseClone();

    public static BeamSpotFindProfile CreateDefault(int index) => new()
    {
        Name = $"找光斑方案{Math.Max(1, index)}"
    };
}

/// <summary>BeamSpotFind.ini 读写（[找光斑N] 一段一个方案）。</summary>
public sealed class BeamSpotFindStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public BeamSpotFindStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("BeamSpotFind.ini");

    public List<BeamSpotFindProfile> Load()
    {
        var list = new List<BeamSpotFindProfile>();
        if (!File.Exists(Path))
            return list;

        BeamSpotFindProfile? current = null;
        try
        {
            foreach (var raw in File.ReadAllLines(Path, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                    continue;

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    current = new BeamSpotFindProfile();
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
            // 读不出来就空列表
        }

        list.RemoveAll(p => string.IsNullOrWhiteSpace(p.Name));
        return list;
    }

    public void Save(IEnumerable<BeamSpotFindProfile> profiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 多通道找最小光斑方案（耦合设置 → 多通道找最小光斑...）");
        sb.AppendLine("; 流程：切通道 → 回耦合位置 → 平移通道 → 扫 X → 扫 Y → 居中 → 再扫确认 → （参考通道）保存耦合位置");
        sb.AppendLine(";      首尾都找时：最后用 θZ 把首尾最佳位置对齐，再回最佳位置");
        sb.AppendLine();

        var i = 0;
        foreach (var p in profiles)
        {
            i++;
            sb.AppendLine($"[找光斑{i}]");
            sb.AppendLine($"名称={p.Name}");
            sb.AppendLine($"启用={(p.Enabled ? "是" : "否")}");
            sb.AppendLine($"备注={p.Note}");
            sb.AppendLine($"通道范围={p.ChannelsText}");
            sb.AppendLine($"端范围={p.SidesText}");
            sb.AppendLine($"判据={p.MetricText}");
            sb.AppendLine($"功率传感器={p.PowerSensorName}");
            sb.AppendLine($"防假光={(p.RejectFakeLight ? "是" : "否")}");
            sb.AppendLine($"拟合度下限={p.GaussMinFitPercent:0.####}");
            sb.AppendLine($"直径上限={p.GaussMaxDiameterUm:0.####}");
            sb.AppendLine($"峰值下限={p.GaussMinPeak:0.####}");
            sb.AppendLine($"拟合度刻度={p.GaussFitScaleText}");
            sb.AppendLine($"X粗扫范围={p.XScanRange:0.####}");
            sb.AppendLine($"X粗扫步距={p.XScanStep:0.####}");
            sb.AppendLine($"X精扫范围={p.XFineRange:0.####}");
            sb.AppendLine($"X精扫步距={p.XFineStep:0.####}");
            sb.AppendLine($"Y粗扫范围={p.YScanRange:0.####}");
            sb.AppendLine($"Y粗扫步距={p.YScanStep:0.####}");
            sb.AppendLine($"Y精扫范围={p.YFineRange:0.####}");
            sb.AppendLine($"Y精扫步距={p.YFineStep:0.####}");
            sb.AppendLine($"输入X轴={p.InputXAxis}");
            sb.AppendLine($"输入Y轴={p.InputYAxis}");
            sb.AppendLine($"输入θZ轴={p.InputThetaZAxis}");
            sb.AppendLine($"输出X轴={p.OutputXAxis}");
            sb.AppendLine($"输出Y轴={p.OutputYAxis}");
            sb.AppendLine($"输出θZ轴={p.OutputThetaZAxis}");
            sb.AppendLine($"粗扫范围={p.ScanRange:0.####}");
            sb.AppendLine($"粗扫步距={p.ScanStep:0.####}");
            sb.AppendLine($"精扫范围={p.FineRange:0.####}");
            sb.AppendLine($"精扫步距={p.FineStep:0.####}");
            sb.AppendLine($"扫描速度={p.SpeedPps:0.####}");
            sb.AppendLine($"扫描等待={p.SettleMs}");
            sb.AppendLine($"再扫确认={(p.ConfirmRescan ? "是" : "否")}");
            sb.AppendLine($"采样次数={p.Samples}");
            sb.AppendLine($"粗扫最多点数={p.MaxCoarsePoints}");
            sb.AppendLine($"预扫描={(p.ProbeBeforeFind ? "是" : "否")}");
            sb.AppendLine($"预扫轴={p.ProbeAxisName}");
            sb.AppendLine($"预扫范围={p.ProbeRange:0.####}");
            sb.AppendLine($"预扫步距={p.ProbeStep:0.####}");
            sb.AppendLine($"预扫速度={p.ProbeSpeedPps:0.####}");
            sb.AppendLine($"预扫等待={p.ProbeSettleMs}");
            sb.AppendLine($"预扫峰值下限={p.ProbeMinPeak:0.####}");
            sb.AppendLine($"保存最好位置={(p.SaveBestPositions ? "是" : "否")}");
            sb.AppendLine($"预扫后居中={(p.CenterAfterProbe ? "是" : "否")}");
            sb.AppendLine($"直径早停={p.StopWhenBelowUm:0.####}");
            sb.AppendLine($"扫描轴={p.ScanAxisModeText}");
            sb.AppendLine($"失败回原位={(p.RestoreOnFail ? "是" : "否")}");
            sb.AppendLine($"三点精扫={(p.FastFineSearch ? "是" : "否")}");
            sb.AppendLine($"精扫轮数={p.FineIterations}");
            sb.AppendLine($"边缘扩展={(p.EdgeExtend ? "是" : "否")}");
            sb.AppendLine($"边缘扩展次数={p.EdgeExtendMax}");
            sb.AppendLine($"边缘扩展倍数={p.EdgeExtendFactor:0.####}");
            sb.AppendLine($"扫完居中={(p.CenterAfterScan ? "是" : "否")}");
            sb.AppendLine($"居中轴1={p.CenterAxis1}");
            sb.AppendLine($"居中轴2={p.CenterAxis2}");
            sb.AppendLine($"居中目标X={p.CenterTargetX:0.####}");
            sb.AppendLine($"居中目标Y={p.CenterTargetY:0.####}");
            sb.AppendLine($"居中公差={p.CenterToleranceUm:0.####}");
            sb.AppendLine($"居中迭代={p.CenterMaxIterations}");
            sb.AppendLine($"居中单步={p.CenterMaxStepUm:0.####}");
            sb.AppendLine($"居中探测步={p.CenterProbeStepUm:0.####}");
            sb.AppendLine($"用耦合位置={(p.UseCouplingPosition ? "是" : "否")}");
            sb.AppendLine($"耦合位置名={p.CouplingPositionName}");
            sb.AppendLine($"保存耦合位置={(p.SaveCouplingPosition ? "是" : "否")}");
            sb.AppendLine($"首通道={p.FirstChannel}");
            sb.AppendLine($"尾通道={p.LastChannel}");
            sb.AppendLine($"用光开关={(p.UseOpticalSwitch ? "是" : "否")}");
            sb.AppendLine($"切换等待={p.SwitchSettleMs}");
            sb.AppendLine($"平移通道轴={(p.MoveChannelAxis ? "是" : "否")}");
            sb.AppendLine($"通道轴={p.ChannelAxisName}");
            sb.AppendLine($"通道间距={p.ChannelStepMicrons:0.####}");
            sb.AppendLine($"首尾对齐={(p.AlignChannels ? "是" : "否")}");
            sb.AppendLine($"对齐端={SpotFindTexts.Sides(p.AlignSide)}");
            sb.AppendLine($"对齐公差={p.AlignToleranceUm:0.####}");
            sb.AppendLine($"对齐试探角={p.AlignProbeDeg:0.####}");
            sb.AppendLine($"对齐最大角={p.AlignMaxStepDeg:0.####}");
            sb.AppendLine($"对齐迭代={p.AlignMaxIterations}");
            sb.AppendLine($"局部找峰范围={p.InterpLocalRangeUm:0.####}");
            sb.AppendLine($"局部找峰步距={p.InterpLocalStepUm:0.####}");
            sb.AppendLine($"对齐后补偿输入X={(p.InterpCompensateX ? "是" : "否")}");
            sb.AppendLine($"θZ扫角={(p.ThetaSweepEnabled ? "是" : "否")}");
            sb.AppendLine($"扫角轴={p.ThetaSweepAxisName}");
            sb.AppendLine($"扫角范围={p.ThetaSweepRangeDeg:0.####}");
            sb.AppendLine($"扫角步距={p.ThetaSweepStepDeg:0.####}");
            sb.AppendLine($"扫角局部范围={p.ThetaSweepLocalRangeUm:0.####}");
            sb.AppendLine($"扫角局部步距={p.ThetaSweepLocalStepUm:0.####}");
            sb.AppendLine($"扫角细化={(p.ThetaSweepRefine ? "是" : "否")}");
            sb.AppendLine($"对齐后回最佳={(p.RestoreBest ? "是" : "否")}");
            sb.AppendLine();
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static void Apply(BeamSpotFindProfile p, string key, string value)
    {
        switch (key)
        {
            case "名称": p.Name = value; break;
            case "启用": p.Enabled = value is "是" or "true" or "True" or "1"; break;
            case "备注": p.Note = value; break;
            case "通道范围": p.Channels = SpotFindTexts.ParseChannels(value); break;
            case "端范围": p.Sides = SpotFindTexts.ParseSides(value); break;
            case "判据": p.Metric = SpotFindMetrics.Parse(value); break;
            case "功率传感器": p.PowerSensorName = value; break;
            case "防假光": p.RejectFakeLight = value is "是" or "true" or "True" or "1"; break;
            case "拟合度下限": if (double.TryParse(value, out var fp)) p.GaussMinFitPercent = fp; break;
            case "直径上限": if (double.TryParse(value, out var gd)) p.GaussMaxDiameterUm = gd; break;
            case "峰值下限": if (double.TryParse(value, out var gp)) p.GaussMinPeak = gp; break;
            case "拟合度刻度": p.GaussFitScale = value.StartsWith("×100") ? 1 : value.Contains("百分比") ? 2 : 0; break;
            case "X粗扫范围": if (double.TryParse(value, out var x1)) p.XScanRange = x1; break;
            case "X粗扫步距": if (double.TryParse(value, out var x2)) p.XScanStep = x2; break;
            case "X精扫范围": if (double.TryParse(value, out var x3)) p.XFineRange = x3; break;
            case "X精扫步距": if (double.TryParse(value, out var x4)) p.XFineStep = x4; break;
            case "Y粗扫范围": if (double.TryParse(value, out var y1)) p.YScanRange = y1; break;
            case "Y粗扫步距": if (double.TryParse(value, out var y2)) p.YScanStep = y2; break;
            case "Y精扫范围": if (double.TryParse(value, out var y3)) p.YFineRange = y3; break;
            case "Y精扫步距": if (double.TryParse(value, out var y4)) p.YFineStep = y4; break;
            case "输入X轴": p.InputXAxis = value; break;
            case "输入Y轴": p.InputYAxis = value; break;
            case "输入θZ轴": p.InputThetaZAxis = value; break;
            case "输出X轴": p.OutputXAxis = value; break;
            case "输出Y轴": p.OutputYAxis = value; break;
            case "输出θZ轴": p.OutputThetaZAxis = value; break;
            case "粗扫范围": if (double.TryParse(value, out var a)) p.ScanRange = a; break;
            case "粗扫步距": if (double.TryParse(value, out var b)) p.ScanStep = b; break;
            case "精扫范围": if (double.TryParse(value, out var c)) p.FineRange = c; break;
            case "精扫步距": if (double.TryParse(value, out var d)) p.FineStep = d; break;
            case "扫描速度": if (double.TryParse(value, out var e)) p.SpeedPps = e; break;
            case "扫描等待": if (int.TryParse(value, out var f)) p.SettleMs = f; break;
            case "再扫确认": p.ConfirmRescan = value is "是" or "true" or "True" or "1"; break;
            case "采样次数": if (int.TryParse(value, out var g)) p.Samples = g; break;
            case "粗扫最多点数": if (int.TryParse(value, out var mcp)) p.MaxCoarsePoints = mcp; break;
            case "预扫描": p.ProbeBeforeFind = value is "是" or "true" or "True" or "1"; break;
            case "预扫轴": p.ProbeAxisName = value; break;
            case "预扫范围": if (double.TryParse(value, out var pr)) p.ProbeRange = pr; break;
            case "预扫步距": if (double.TryParse(value, out var ps)) p.ProbeStep = ps; break;
            case "预扫速度": if (double.TryParse(value, out var pv)) p.ProbeSpeedPps = pv; break;
            case "预扫等待": if (int.TryParse(value, out var pw)) p.ProbeSettleMs = pw; break;
            case "预扫峰值下限": if (double.TryParse(value, out var pp)) p.ProbeMinPeak = pp; break;
            case "保存最好位置": p.SaveBestPositions = value is "是" or "true" or "True" or "1"; break;
            case "预扫后居中": p.CenterAfterProbe = value is "是" or "true" or "True" or "1"; break;
            case "直径早停": if (double.TryParse(value, out var sw)) p.StopWhenBelowUm = sw; break;
            case "扫描轴": p.ScanAxisMode = value.Contains("只扫 X") ? 1 : value.Contains("只扫 Y") ? 2 : 0; break;
            case "失败回原位": p.RestoreOnFail = value is "是" or "true" or "True" or "1"; break;
            case "三点精扫": p.FastFineSearch = value is "是" or "true" or "True" or "1"; break;
            case "精扫轮数": if (int.TryParse(value, out var fi)) p.FineIterations = fi; break;
            case "边缘扩展": p.EdgeExtend = value is "是" or "true" or "True" or "1"; break;
            case "边缘扩展次数": if (int.TryParse(value, out var eem)) p.EdgeExtendMax = eem; break;
            case "边缘扩展倍数": if (double.TryParse(value, out var eef)) p.EdgeExtendFactor = eef; break;
            case "扫完居中": p.CenterAfterScan = value is "是" or "true" or "True" or "1"; break;
            case "居中轴1": p.CenterAxis1 = value; break;
            case "居中轴2": p.CenterAxis2 = value; break;
            case "居中目标X": if (double.TryParse(value, out var h)) p.CenterTargetX = h; break;
            case "居中目标Y": if (double.TryParse(value, out var i2)) p.CenterTargetY = i2; break;
            case "居中公差": if (double.TryParse(value, out var j)) p.CenterToleranceUm = j; break;
            case "居中迭代": if (int.TryParse(value, out var k)) p.CenterMaxIterations = k; break;
            case "居中单步": if (double.TryParse(value, out var l)) p.CenterMaxStepUm = l; break;
            case "居中探测步": if (double.TryParse(value, out var m)) p.CenterProbeStepUm = m; break;
            case "用耦合位置": p.UseCouplingPosition = value is "是" or "true" or "True" or "1"; break;
            case "耦合位置名": p.CouplingPositionName = value; break;
            case "保存耦合位置": p.SaveCouplingPosition = value is "是" or "true" or "True" or "1"; break;
            case "首通道": if (int.TryParse(value, out var n)) p.FirstChannel = n; break;
            case "尾通道": if (int.TryParse(value, out var o)) p.LastChannel = o; break;
            case "用光开关": p.UseOpticalSwitch = value is "是" or "true" or "True" or "1"; break;
            case "切换等待": if (int.TryParse(value, out var q)) p.SwitchSettleMs = q; break;
            case "平移通道轴": p.MoveChannelAxis = value is "是" or "true" or "True" or "1"; break;
            case "通道轴": p.ChannelAxisName = value; break;
            case "通道间距": if (double.TryParse(value, out var r)) p.ChannelStepMicrons = r; break;
            case "首尾对齐": p.AlignChannels = value is "是" or "true" or "True" or "1"; break;
            case "对齐端": p.AlignSide = SpotFindTexts.ParseSides(value); break;
            case "对齐公差": if (double.TryParse(value, out var s)) p.AlignToleranceUm = s; break;
            case "对齐试探角": if (double.TryParse(value, out var t)) p.AlignProbeDeg = t; break;
            case "对齐最大角": if (double.TryParse(value, out var u)) p.AlignMaxStepDeg = u; break;
            case "对齐迭代": if (int.TryParse(value, out var v)) p.AlignMaxIterations = v; break;
            case "局部找峰范围": if (double.TryParse(value, out var lr)) p.InterpLocalRangeUm = lr; break;
            case "局部找峰步距": if (double.TryParse(value, out var ls)) p.InterpLocalStepUm = ls; break;
            case "对齐后补偿输入X": p.InterpCompensateX = value is "是" or "true" or "True" or "1"; break;
            case "θZ扫角": p.ThetaSweepEnabled = value is "是" or "true" or "True" or "1"; break;
            case "扫角轴": p.ThetaSweepAxisName = value; break;
            case "扫角范围": if (double.TryParse(value, out var swr)) p.ThetaSweepRangeDeg = swr; break;
            case "扫角步距": if (double.TryParse(value, out var sws)) p.ThetaSweepStepDeg = sws; break;
            case "扫角局部范围": if (double.TryParse(value, out var swlr)) p.ThetaSweepLocalRangeUm = swlr; break;
            case "扫角局部步距": if (double.TryParse(value, out var swls)) p.ThetaSweepLocalStepUm = swls; break;
            case "扫角细化": p.ThetaSweepRefine = value is "是" or "true" or "True" or "1"; break;
            case "对齐后回最佳": p.RestoreBest = value is "是" or "true" or "True" or "1"; break;
        }
    }
}

/// <summary>BeamSpotFind.ini 的进程内缓存。</summary>
public static class BeamSpotFindHub
{
    private static readonly object Gate = new();
    private static readonly BeamSpotFindStore Store = new();
    private static IReadOnlyList<BeamSpotFindProfile> _profiles = Load();

    public static string ConfigPath => Store.Path;

    public static IReadOnlyList<BeamSpotFindProfile> Profiles
    {
        get
        {
            lock (Gate)
                return _profiles;
        }
    }

    public static BeamSpotFindProfile? Find(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? null
            : Profiles.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static void Update(IEnumerable<BeamSpotFindProfile> profiles)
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

    private static IReadOnlyList<BeamSpotFindProfile> Load()
    {
        try
        {
            return Store.Load();
        }
        catch
        {
            return Array.Empty<BeamSpotFindProfile>();
        }
    }
}

/// <summary>一根轴的一趟扫描结果。</summary>
public sealed record SpotAxisScan(
    string AxisName,
    double StartPosition,
    double BestPosition,
    double BestValue,
    double EndPosition,
    int Points,
    bool AtEdge,
    bool Maximize)
{
    public string ValueText => Maximize ? $"{BestValue:0.###}（越大越好）" : $"{BestValue:0.###}（越小越好）";

    public string Summary => $"{AxisName}：{StartPosition:0.#} → {BestPosition:0.#}（{ValueText}，{Points} 点{(AtEdge ? "，注意在扫描边缘" : "")}）";
}

/// <summary>某一端（输入/输出）在某通道找出来的最佳位置。</summary>
public sealed record SideFindResult(
    string SideText,
    double? BestX,
    double? BestY,
    double BestValue,
    string Detail);

/// <summary>一个通道的找光斑结果。</summary>
public sealed record ChannelFindResult(
    int Channel,
    string ChannelText,
    IReadOnlyList<SideFindResult> Sides,
    bool Centered,
    bool CouplingPositionSaved,
    string Detail)
{
    public double? BestX(string side) => Sides.FirstOrDefault(s => s.SideText == side)?.BestX;

    public double? BestY(string side) => Sides.FirstOrDefault(s => s.SideText == side)?.BestY;
}

/// <summary>整次找光斑的结果。</summary>
public sealed record BeamSpotFindResult(
    bool Ok,
    string Message,
    IReadOnlyList<ChannelFindResult> Channels,
    double? AlignDeltaBefore,
    double? AlignDeltaAfter,
    double? ThetaZDeltaDeg)
{
    /// <summary>θZ 扫角过程点（按角度从负到正）。</summary>
    public IReadOnlyList<ThetaSweepPoint> ThetaSweepPoints { get; init; } = Array.Empty<ThetaSweepPoint>();

    public ChannelFindResult? First => Channels.Count > 0 ? Channels[0] : null;

    public ChannelFindResult? Last => Channels.Count > 1 ? Channels[^1] : null;

    public string Summary
    {
        get
        {
            var sb = new StringBuilder();
            sb.Append(Channels.Count == 0 ? Message : $"{Channels.Count} 个通道");
            foreach (var c in Channels)
            {
                sb.Append($"\n  {c.ChannelText}：");
                foreach (var s in c.Sides)
                    sb.Append($"{s.SideText} X={s.BestX:0.###} Y={s.BestY:0.###}；");
            }

            if (AlignDeltaBefore is not null)
                sb.Append($"\n  首尾对齐：ΔX {AlignDeltaBefore:0.###}μm → {AlignDeltaAfter:0.###}μm，θZ 调了 {ThetaZDeltaDeg:0.###}°");

            return sb.ToString();
        }
    }
}

/// <summary>找光斑日志（Logs\BeamSpotFind.log）。</summary>
public static class BeamSpotFindLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("BeamSpotFind");

    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "BeamSpotFind.log");

    public static void Write(string message) => Log.Info(message);
}
/// <summary>一个通道「最好位置」：输入XY/θZ、输出XYZ 的坐标 + 当时的光斑质量。</summary>
public sealed record SpotBestPosition(
    int Channel,
    DateTime Time,
    string Side,
    IReadOnlyDictionary<string, double> Targets,
    double Peak,
    double Diameter,
    double FitPercent)
{
    /// <summary>这个最好位置对应的光开关通道（切回去时先切光开关）。</summary>
    public int SwitchChannel { get; init; }

    /// <summary>切完光开关的等待（ms）。</summary>
    public int SwitchSettleMs { get; init; } = 300;

    public string ChannelText => $"CH{Channel}";

    public string Summary
    {
        get
        {
            var axes = string.Join("、", Targets.Select(t => $"{t.Key}={t.Value:0.###}"));
            var switchText = SwitchChannel > 0 ? $"光开关 CH{SwitchChannel}；" : "";
            return $"{ChannelText}（{Side}）：{switchText}{axes}｜峰值 {Peak:0.##}、直径 {Diameter:0.#}μm、拟合 {FitPercent:0.#}%";
        }
    }
}

/// <summary>
/// 首/尾通道最好位置的存取（Configuration\BeamSpotBest.ini）。
/// 找完一个通道就把输入XY/θZ、输出XYZ 的当前坐标记下来，方便一键回去。
/// </summary>
public static class SpotBestPositionHub
{
    private static readonly object Gate = new();
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public static string Path
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("BeamSpotBest.ini");

    /// 按枚举取对应的信息条目。
    public static SpotBestPosition? Get(int channel)
    {
        lock (Gate)
        {
            var all = LoadAll();
            return all.TryGetValue(channel, out var one) ? one : null;
        }
    }

    public static IReadOnlyDictionary<int, SpotBestPosition> LoadAll()
    {
        var result = new Dictionary<int, SpotBestPosition>();
        if (!File.Exists(Path))
            return result;

        try
        {
            var channel = 0;
            var time = DateTime.MinValue;
            var side = "";
            var targets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
            var peak = 0.0;
            var diameter = 0.0;
            var fit = 0.0;
            var switchChannel = 0;
            var switchSettle = 300;
            var inSection = false;

            void Flush()
            {
                if (inSection && channel > 0 && targets.Count > 0)
                    result[channel] = new SpotBestPosition(channel, time, side, new Dictionary<string, double>(targets), peak, diameter, fit)
                    {
                        SwitchChannel = switchChannel,
                        SwitchSettleMs = switchSettle
                    };
            }

            foreach (var raw in File.ReadAllLines(Path, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                    continue;

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    Flush();
                    inSection = int.TryParse(line[1..^1].Replace("通道", ""), out var ch);
                    channel = inSection ? ch : 0;
                    time = DateTime.MinValue;
                    side = "";
                    targets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
                    peak = diameter = fit = 0;
                    switchChannel = 0;
                    switchSettle = 300;
                    continue;
                }

                var index = line.IndexOf('=');
                if (index <= 0 || !inSection)
                    continue;

                var key = line[..index].Trim();
                var value = line[(index + 1)..].Trim();

                switch (key)
                {
                    case "时间": if (DateTime.TryParse(value, out var t)) time = t; break;
                    case "端": side = value; break;
                    case "峰值": if (double.TryParse(value, out var v1)) peak = v1; break;
                    case "直径": if (double.TryParse(value, out var v2)) diameter = v2; break;
                    case "拟合度": if (double.TryParse(value, out var v3)) fit = v3; break;
                    case "光开关": switchChannel = value.Contains("CH") ? int.TryParse(value.Replace("CH", "").Trim(), out var sc) ? sc : 0 : 0; break;
                    case "光开关等待": if (int.TryParse(value, out var sw)) switchSettle = sw; break;
                    default:
                        if (double.TryParse(value, out var axisValue))
                            targets[key] = axisValue;
                        break;
                }
            }

            Flush();
        }
        catch
        {
            // 读不出来当没有
        }

        return result;
    }

    public static void Save(SpotBestPosition position)
    {
        lock (Gate)
        {
            var all = new Dictionary<int, SpotBestPosition>(LoadAll())
            {
                [position.Channel] = position
            };

            var sb = new StringBuilder();
            sb.AppendLine("; AWG 耦合系统 - 首/尾通道最好位置（找最小光斑自动保存）");
            sb.AppendLine("; 每段 = 一个通道：时间/端/峰值/直径/拟合度 + 各轴坐标（输入XY/θZ、输出XYZ）");
            sb.AppendLine();

            foreach (var pair in all.OrderBy(p => p.Key))
            {
                var one = pair.Value;
                sb.AppendLine($"[通道{one.Channel}]");
                sb.AppendLine($"时间={one.Time:yyyy-MM-dd HH:mm:ss}");
                sb.AppendLine($"端={one.Side}");
                sb.AppendLine($"峰值={one.Peak:0.####}");
                sb.AppendLine($"直径={one.Diameter:0.####}");
                sb.AppendLine($"拟合度={one.FitPercent:0.####}");
                sb.AppendLine($"光开关={(one.SwitchChannel > 0 ? $"CH{one.SwitchChannel}" : "")}");
                sb.AppendLine($"光开关等待={one.SwitchSettleMs}");
                foreach (var target in one.Targets)
                    sb.AppendLine($"{target.Key}={target.Value:0.####}");
                sb.AppendLine();
            }

            var dir = System.IO.Path.GetDirectoryName(Path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
        }
    }
}

/// <summary>把轴移动到「最好位置」记录（用系统显示名找轴）。</summary>
public static class SpotBestPositionMover
{
    public static async Task<(bool Ok, string Message)> MoveToAsync(
        SpotBestPosition position, IProgress<string>? progress, CancellationToken ct)
    {
        if (position.Targets.Count == 0)
            return (false, "这个最好位置没记录任何轴");

        // 先切光开关到对应通道（首/尾最好位置各自对应自己的通道）
        var switchText = "";
        if (position.SwitchChannel > 0)
        {
            var opticalSwitch = AwgWpf.OpticalSwitch.OpticalSwitchHub.Service;
            if (opticalSwitch.IsConnected)
            {
                progress?.Report($"切光开关 CH{position.SwitchChannel}");
                try
                {
                    await opticalSwitch.SwitchChannelAsync(position.SwitchChannel, ct).ConfigureAwait(false);
                    if (position.SwitchSettleMs > 0)
                        await Task.Delay(position.SwitchSettleMs, ct).ConfigureAwait(false);

                    switchText = $"光开关 CH{position.SwitchChannel}、";
                    BeamSpotFindLog.Write($"   已切光开关 CH{position.SwitchChannel}（等待 {position.SwitchSettleMs}ms）");
                }
                catch (Exception ex)
                {
                    BeamSpotFindLog.Write($"   !!! 切光开关 CH{position.SwitchChannel} 失败：{ex.Message}");
                }
            }
            else
            {
                BeamSpotFindLog.Write("   !!! 光开关没连上，跳过切通道");
            }
        }

        var moved = new List<string>();
        var failed = new List<string>();

        foreach (var pair in position.Targets)
        {
            ct.ThrowIfCancellationRequested();

            var axis = MotionHub.Service.FindAxis(pair.Key);
            if (axis is null)
            {
                failed.Add($"{pair.Key}（系统里没有）");
                continue;
            }

            var (known, current) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
            if (known && Math.Abs(current - pair.Value) < 1)
            {
                BeamSpotFindLog.Write($"   {axis.DisplayName} 已在目标 {pair.Value:0.###}，跳过");
                continue;
            }

            progress?.Report($"回到 {axis.DisplayName} = {pair.Value:0.###}");
            var result = await MotionHub.Service.MoveToAsync(axis.Key, pair.Value,
                Math.Max(500, axis.DefaultSpeed), ct, blockOnLimit: false).ConfigureAwait(false);

            if (result.Success)
                moved.Add(axis.DisplayName);
            else
                failed.Add($"{axis.DisplayName}：{result.Message}");
        }

        var message = $"已回到 {position.ChannelText} 最好位置（{switchText}{string.Join("、", moved.Count > 0 ? moved : new List<string> { "轴都在目标位置" })}）";

        if (failed.Count > 0)
            message += $"\n失败：{string.Join("；", failed)}";

        BeamSpotFindLog.Write($"   {message.Replace("\n", " ")}");
        return (failed.Count == 0, message);
    }
}

/// <summary>θZ 扫角的一个角度点：该角度下首/尾通道各自的最佳 XY，以及两者的距离。</summary>
public sealed record ThetaSweepPoint(
    double ThetaDeg,
    double XFirst,
    double YFirst,
    double XLast,
    double YLast)
{
    public double Dx => XLast - XFirst;

    public double Dy => YLast - YFirst;

    /// <summary>两通道最佳 XY 的距离（μm）：越小说明首尾越“对齐”。</summary>
    public double Distance => Math.Sqrt(Dx * Dx + Dy * Dy);

    public string ThetaText => $"{ThetaDeg:+0.####;-0.####}°";

    public string FirstText => $"({XFirst:0.###}, {YFirst:0.###})";

    public string LastText => $"({XLast:0.###}, {YLast:0.###})";

    public string DeltaText => $"ΔX {Dx:+0.###;-0.###}、ΔY {Dy:+0.###;-0.###}";

    public string DistanceText => $"{Distance:0.###}";

    public string Summary => $"θZ {ThetaText}：首 {FirstText} 尾 {LastText}，{DeltaText}，距离 {Distance:0.###}μm";
}
