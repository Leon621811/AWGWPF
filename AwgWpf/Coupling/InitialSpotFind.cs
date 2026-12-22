using System.IO;
using System.Text;

namespace AwgWpf.Coupling;

/// <summary>
/// 「寻找初始光斑」方案：光斑仪定位在初始光位置（正负 4500 视场内，中心对着棱镜中间），
/// 不居中、不平移通道，只切光开关，用**输入 X/Y 轴**分别给首通道和尾通道找一个有效光斑，
/// 记录光斑数据与 XY 坐标，供以后调 θZ 平衡首尾通道用。
/// </summary>
public sealed class InitialSpotProfile
{
    /// 名称。
    public string Name { get; set; } = "初始光斑方案1";
    /// 是否启用。
    public bool Enabled { get; set; } = true;
    /// 备注说明。
    public string Note { get; set; } = "";

    // ---------------- 位置 ----------------

    /// <summary>
    /// 找光前怎么定位光斑仪：
    /// 0 = 移到行程中点（推荐，按软限位算中点 + 位置回读验证，能保证在中间）；
    /// 1 = 回「初始光位置」（CouplingPositions.ini 里的命名位置）；
    /// 2 = 不动（用当前位置）。
    /// </summary>
    public int StageCenterMode { get; set; }

    /// <summary>模式=1 时用的初始光位置名。</summary>
    public string StartPositionName { get; set; } = "光斑仪耦合位";

    /// <summary>模式=1 时是否回初始光位置（兼容旧配置）。</summary>
    public bool UseStartPosition
    {
        get => StageCenterMode == 1;
        set
        {
            if (value)
                StageCenterMode = 1;
            else if (StageCenterMode == 1)
                StageCenterMode = 2;
        }
    }

    // ---------------- 移到行程中点（保证在中间） ----------------

    /// <summary>光斑仪横向轴1（控制光斑 X，现场 输出y）。</summary>
    public string StageAxis1 { get; set; } = "输出y";

    /// <summary>光斑仪横向轴2（控制光斑 Y，现场 输出Z）。</summary>
    public string StageAxis2 { get; set; } = "输出Z";

    /// <summary>是否也把光斑仪 Z（对焦/远近）轴移到中点。</summary>
    public bool CenterStageZ { get; set; }

    /// <summary>光斑仪 Z 轴（对焦/远近；CenterStageZ 打开时用）。</summary>
    public string StageAxis3 { get; set; } = "输出X";

    /// <summary>到达中点后的验证公差（μm）：位置回读与中点差超这个值就报错。</summary>
    public double StageCenterToleranceUm { get; set; } = 20;

    /// <summary>移到中点后再检查光斑是否在视场中间区域（只提示不中止）。</summary>
    public bool VerifySpotInView { get; set; } = true;

    /// <summary>视场中心窗口（±μm）：质心在这个范围内就认为光斑在视场中间。</summary>
    public double SpotViewWindowUm { get; set; } = 3000;

    // ---------------- 智能判定 / 自动对中 ----------------

    /// <summary>光斑仪量程半宽（μm）：BP209 一般 ±4500，用来判断光斑有没有被边缘裁掉。</summary>
    public double SensorHalfWidthUm { get; set; } = 4500;

    /// <summary>离边缘小于这个距离（μm）就算「光斑被裁」：此时高斯直径/拟合度不可信，要先对中再测。</summary>
    public double EdgeMarginUm { get; set; } = 400;

    /// <summary>
    /// 自动对中（推荐）：识别到「像光斑」的点后，先用分析仪归中轴把光斑挪到光斑仪中心，
    /// 再测完整的高斯直径/拟合度 —— 边缘被裁的光斑测不出真实直径，必须先对中。
    /// </summary>
    public bool AutoCenterSpot { get; set; } = true;

    /// <summary>对中目标（光斑仪坐标 μm，中心 = 0）。</summary>
    public double CenterTargetX { get; set; }

    /// 居中的目标 Y 坐标（μm）。
    public double CenterTargetY { get; set; }

    /// <summary>对中公差（μm）。</summary>
    public double CenterSpotToleranceUm { get; set; } = 30;

    /// <summary>对中最多迭代次数。</summary>
    public int CenterSpotMaxIterations { get; set; } = 8;

    /// <summary>对中单步最大行程（μm）。</summary>
    public double CenterSpotMaxStepUm { get; set; } = 600;

    /// <summary>对中标定试探步（μm）：先各挪一小步看光斑往哪走，自动解方向/交叉。</summary>
    public double CenterSpotProbeUm { get; set; } = 200;

    /// <summary>
    /// 判定「像光斑」时的宽松系数：边缘被裁时直径/拟合度都不可信，
    /// 用 峰值 ≥ MinPeak×这个系数 且 有质心 就当中候选，对中后再严格判定。
    /// </summary>
    public double SpotLikePeakFactor { get; set; } = 0.3;

    // ---------------- 轴 ----------------

    /// <summary>输入端 X 轴（找光用）。</summary>
    public string InputXAxis { get; set; } = "输入X";

    /// <summary>输入端 Y 轴（找光用）。</summary>
    public string InputYAxis { get; set; } = "输入Y";

    /// <summary>输入端 θZ 轴（只记录，不参与找光；以后调首尾平衡用）。</summary>
    public string InputThetaZAxis { get; set; } = "输入θZ";

    /// <summary>首通道 / 尾通道。</summary>
    public int FirstChannel { get; set; } = 1;

    /// 上次使用的通道（下次启动恢复）。
    public int LastChannel { get; set; } = 2;

    /// 是否使用光开关切换通道。
    public bool UseOpticalSwitch { get; set; } = true;

    /// 切通道后等待稳定的时间（ms）。
    public int SwitchSettleMs { get; set; } = 250;

    // ---------------- 找光（效率优先） ----------------

    /// <summary>X 扫描范围（±μm）。</summary>
    public double XRange { get; set; } = 600;

    /// <summary>X 扫描步距（μm）。</summary>
    public double XStep { get; set; } = 100;

    /// <summary>Y 扫描范围（±μm）。</summary>
    public double YRange { get; set; } = 600;

    /// <summary>Y 扫描步距（μm）。</summary>
    public double YStep { get; set; } = 100;

    /// <summary>整次找光最多采多少个点（效率上限，默认 40）。</summary>
    public int MaxSearchPoints { get; set; } = 40;

    /// <summary>
    /// 某通道在设定范围里没找到时，自动把范围放大再找几轮（默认 2）。
    /// 首尾两个通道在输入轴上的坐标差可能远大于初始范围，不扩展就永远找不到尾通道。
    /// </summary>
    public int MaxExpandRounds { get; set; } = 2;

    /// <summary>每轮扩展的倍数（默认 2）。</summary>
    public double ExpandFactor { get; set; } = 3.0;

    /// <summary>找到第一个有效点后，就地精扫收敛（三点迭代轮数，0 = 不精扫）。</summary>
    public int RefineIterations { get; set; } = 3;

    /// <summary>
    /// 先收集几个有效候选点（默认 3）再挑最好的精扫：第一个「勉强合格」的点往往不在峰上，
    /// 直接拿它精扫容易收敛到边角。填 1 = 命中即停（最快）。
    /// </summary>
    public int MaxCandidates { get; set; } = 3;

    /// <summary>扫描速度（pps）。</summary>
    public double SpeedPps { get; set; } = 4000;

    /// <summary>每点等待（ms）。</summary>
    public int SettleMs { get; set; } = 60;

    /// <summary>采样次数（每点读几次取中值）。</summary>
    public int Samples { get; set; } = 1;

    // ---------------- 有效光斑判定（高斯强度 + 高斯直径） ----------------

    /// <summary>峰值强度下限（0 = 不判）。</summary>
    public double MinPeak { get; set; } = 1;

    /// <summary>高斯拟合度下限（%）。</summary>
    public double MinFitPercent { get; set; } = 60;

    /// <summary>
    /// 拟合度刻度：0 自动（驱动返回 ≤1 的小数自动 ×100），1 强制 ×100，2 就是百分比。
    /// </summary>
    public int FitScale { get; set; }

    /// <summary>高斯直径下限（μm）：太小可能是噪声点（0 = 不判）。</summary>
    public double MinDiameterUm { get; set; } = 30;

    /// <summary>高斯直径上限（μm）：太大就不是有效光斑（默认 800）。</summary>
    public double MaxDiameterUm { get; set; } = 800;

    /// <summary>是否要求拟合度合格（关掉就只看直径和峰值）。</summary>
    public bool RequireGaussFit { get; set; } = true;

    /// 载物台居中模式的中文文本。
    public static string StageModeText(int mode) => mode switch
    {
        1 => "回初始光位置",
        2 => "不动（用当前位置）",
        _ => "移到行程中点（推荐）"
    };

    /// 当前载物台模式的中文文本。
    public string StageModeTextValue => StageModeText(StageCenterMode);

    /// 拟合缩放系数的中文文本。
    public string FitScaleText => FitScale switch
    {
        1 => "×100（小数→%）",
        2 => "就是百分比",
        _ => "自动"
    };

    /// 生成可读的描述文本。
    public string Describe()
        => $"{DescribeChannel(FirstChannel)} → {DescribeChannel(LastChannel)}，" +
           $"光斑仪定位：{StageModeTextValue}；" +
           (StageCenterMode == 0
               ? $"轴 {StageAxis1}/{StageAxis2}{(CenterStageZ ? "/" + StageAxis3 : "")} 归中并回读验证 ±{StageCenterToleranceUm:0.#}μm；"
               : "不居中、不平移；") +
           $"输入 X/Y 找光（X ±{XRange:0.#}/{XStep:0.#}，Y ±{YRange:0.#}/{YStep:0.#}，最多 {MaxSearchPoints} 点" +
           (MaxExpandRounds > 0 ? $"，找不到自动扩 {MaxExpandRounds} 轮×{ExpandFactor:0.#}" : "") +
           (AutoCenterSpot ? "，识别到光斑先自动对中再测" : "") + "）；" +
           $"判定：峰值≥{MinPeak:0.##}、直径 {MinDiameterUm:0.#}~{MaxDiameterUm:0.#}μm" +
           (RequireGaussFit ? $"、拟合度≥{MinFitPercent:0.#}%（{FitScaleText}）" : "");

    private static string DescribeChannel(int channel) => channel <= 0 ? "当前通道" : $"CH{channel}";

    /// 界面提示文本（方案摘要）。
    public string Tooltip => $"{Name}\n{Describe()}" + (string.IsNullOrWhiteSpace(Note) ? "" : $"\n{Note}");

    /// 启用状态的中文文本。
    public string StateText => Enabled ? "启用" : "停用";

    /// 深拷贝。
    public InitialSpotProfile Clone() => (InitialSpotProfile)MemberwiseClone();

    public static InitialSpotProfile CreateDefault(int index) => new()
    {
        Name = $"初始光斑方案{Math.Max(1, index)}"
    };
}

/// <summary>一个通道找到的有效光斑记录。</summary>
public sealed record InitialSpotData(
    int Channel,
    double InputX,
    double InputY,
    double CentroidX,
    double CentroidY,
    double Peak,
    double GaussDiameter,
    double GaussFitPercent,
    double WidthX,
    double WidthY)
{
    public string ChannelText => Channel <= 0 ? "当前" : $"CH{Channel}";

    public string Summary
        => $"质心 ({CentroidX:0.#}, {CentroidY:0.#})μm，高斯直径 {GaussDiameter:0.#}μm，" +
           $"峰值 {Peak:0.###}，拟合度 {GaussFitPercent:0.#}%，输入X={InputX:0.###} Y={InputY:0.###}";
}

/// <summary>一次「寻找初始光斑」的结果（含首尾坐标差，供调 θZ 平衡）。</summary>
public sealed record InitialSpotResult(
    bool Ok,
    string Message,
    InitialSpotData? First,
    InitialSpotData? Last,
    string Detail);

public sealed class InitialSpotResultData
{
    public double? DeltaX => First is null || Last is null ? null : Last.InputX - First.InputX;

    public double? DeltaY => First is null || Last is null ? null : Last.InputY - First.InputY;

    public InitialSpotData? First { get; init; }

    public InitialSpotData? Last { get; init; }
}

/// <summary>InitialSpotFind.ini（方案 + 最近一次记录）。</summary>
public sealed class InitialSpotStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public InitialSpotStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("InitialSpotFind.ini");

    public List<InitialSpotProfile> Load()
    {
        var list = new List<InitialSpotProfile>();
        if (!File.Exists(Path))
            return list;

        InitialSpotProfile? current = null;
        try
        {
            foreach (var raw in File.ReadAllLines(Path, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                    continue;

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    var section = line[1..^1];
                    if (section.StartsWith("记录", StringComparison.Ordinal))
                    {
                        current = null;
                        continue;
                    }

                    current = new InitialSpotProfile();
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

    public void Save(IEnumerable<InitialSpotProfile> profiles, InitialSpotData? first = null, InitialSpotData? last = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 寻找初始光斑（耦合设置 → 寻找初始光斑...）");
        sb.AppendLine("; 光斑仪在初始光位置（中心对着棱镜中间，±4500 视场内），不居中、不平移，只切光开关；");
        sb.AppendLine("; 用输入 X/Y 轴分别给首/尾通道找有效光斑（高斯强度 + 高斯直径判定），记录坐标供调 θZ 平衡。");
        sb.AppendLine();

        var i = 0;
        foreach (var p in profiles)
        {
            i++;
            sb.AppendLine($"[初始光斑{i}]");
            sb.AppendLine($"名称={p.Name}");
            sb.AppendLine($"启用={(p.Enabled ? "是" : "否")}");
            sb.AppendLine($"备注={p.Note}");
            sb.AppendLine($"定位方式={InitialSpotProfile.StageModeText(p.StageCenterMode)}");
            sb.AppendLine($"回初始位置={(p.StageCenterMode == 1 ? "是" : "否")}");
            sb.AppendLine($"初始位置名={p.StartPositionName}");
            sb.AppendLine($"中点轴1={p.StageAxis1}");
            sb.AppendLine($"中点轴2={p.StageAxis2}");
            sb.AppendLine($"Z也归中={(p.CenterStageZ ? "是" : "否")}");
            sb.AppendLine($"中点轴3={p.StageAxis3}");
            sb.AppendLine($"中点公差={p.StageCenterToleranceUm:0.####}");
            sb.AppendLine($"验证光斑在视场={(p.VerifySpotInView ? "是" : "否")}");
            sb.AppendLine($"视场窗口={p.SpotViewWindowUm:0.####}");
            sb.AppendLine($"量程半宽={p.SensorHalfWidthUm:0.####}");
            sb.AppendLine($"边缘阈值={p.EdgeMarginUm:0.####}");
            sb.AppendLine($"自动对中={(p.AutoCenterSpot ? "是" : "否")}");
            sb.AppendLine($"对中目标X={p.CenterTargetX:0.####}");
            sb.AppendLine($"对中目标Y={p.CenterTargetY:0.####}");
            sb.AppendLine($"对中公差={p.CenterSpotToleranceUm:0.####}");
            sb.AppendLine($"对中迭代={p.CenterSpotMaxIterations}");
            sb.AppendLine($"对中单步={p.CenterSpotMaxStepUm:0.####}");
            sb.AppendLine($"对中试探={p.CenterSpotProbeUm:0.####}");
            sb.AppendLine($"像光斑系数={p.SpotLikePeakFactor:0.####}");
            sb.AppendLine($"输入X轴={p.InputXAxis}");
            sb.AppendLine($"输入Y轴={p.InputYAxis}");
            sb.AppendLine($"输入θZ轴={p.InputThetaZAxis}");
            sb.AppendLine($"首通道={p.FirstChannel}");
            sb.AppendLine($"尾通道={p.LastChannel}");
            sb.AppendLine($"用光开关={(p.UseOpticalSwitch ? "是" : "否")}");
            sb.AppendLine($"切换等待={p.SwitchSettleMs}");
            sb.AppendLine($"X范围={p.XRange:0.####}");
            sb.AppendLine($"X步距={p.XStep:0.####}");
            sb.AppendLine($"Y范围={p.YRange:0.####}");
            sb.AppendLine($"Y步距={p.YStep:0.####}");
            sb.AppendLine($"最多点数={p.MaxSearchPoints}");
            sb.AppendLine($"扩展轮数={p.MaxExpandRounds}");
            sb.AppendLine($"扩展倍数={p.ExpandFactor:0.####}");
            sb.AppendLine($"精扫轮数={p.RefineIterations}");
            sb.AppendLine($"候选点数={p.MaxCandidates}");
            sb.AppendLine($"速度={p.SpeedPps:0.####}");
            sb.AppendLine($"每点等待={p.SettleMs}");
            sb.AppendLine($"采样次数={p.Samples}");
            sb.AppendLine($"峰值下限={p.MinPeak:0.####}");
            sb.AppendLine($"拟合度下限={p.MinFitPercent:0.####}");
            sb.AppendLine($"拟合度刻度={p.FitScaleText}");
            sb.AppendLine($"直径下限={p.MinDiameterUm:0.####}");
            sb.AppendLine($"直径上限={p.MaxDiameterUm:0.####}");
            sb.AppendLine($"要求拟合度={(p.RequireGaussFit ? "是" : "否")}");
            sb.AppendLine();
        }

        if (first is not null || last is not null)
        {
            sb.AppendLine("[记录]");
            sb.AppendLine($"; 记录时间 {DateTime.Now:yyyy-MM-dd HH:mm:ss}");
            if (first is not null)
            {
                sb.AppendLine($"首通道={first.Channel}");
                sb.AppendLine($"首_输入X={first.InputX:0.####}");
                sb.AppendLine($"首_输入Y={first.InputY:0.####}");
                sb.AppendLine($"首_质心X={first.CentroidX:0.####}");
                sb.AppendLine($"首_质心Y={first.CentroidY:0.####}");
                sb.AppendLine($"首_峰值={first.Peak:0.####}");
                sb.AppendLine($"首_高斯直径={first.GaussDiameter:0.####}");
                sb.AppendLine($"首_拟合度={first.GaussFitPercent:0.####}");
            }

            if (last is not null)
            {
                sb.AppendLine($"尾通道={last.Channel}");
                sb.AppendLine($"尾_输入X={last.InputX:0.####}");
                sb.AppendLine($"尾_输入Y={last.InputY:0.####}");
                sb.AppendLine($"尾_质心X={last.CentroidX:0.####}");
                sb.AppendLine($"尾_质心Y={last.CentroidY:0.####}");
                sb.AppendLine($"尾_峰值={last.Peak:0.####}");
                sb.AppendLine($"尾_高斯直径={last.GaussDiameter:0.####}");
                sb.AppendLine($"尾_拟合度={last.GaussFitPercent:0.####}");
            }

            if (first is not null && last is not null)
            {
                sb.AppendLine($"首尾ΔX={last.InputX - first.InputX:0.####}");
                sb.AppendLine($"首尾ΔY={last.InputY - first.InputY:0.####}");
            }

            sb.AppendLine();
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static void Apply(InitialSpotProfile p, string key, string value)
    {
        switch (key)
        {
            case "名称": p.Name = value; break;
            case "启用": p.Enabled = value is "是" or "true" or "True" or "1"; break;
            case "备注": p.Note = value; break;
            case "定位方式": p.StageCenterMode = value.StartsWith("移") ? 0 : value.Contains("初始") ? 1 : 2; break;
            case "回初始位置": p.UseStartPosition = value is "是" or "true" or "True" or "1"; break;
            case "中点轴1": p.StageAxis1 = value; break;
            case "中点轴2": p.StageAxis2 = value; break;
            case "Z也归中": p.CenterStageZ = value is "是" or "true" or "True" or "1"; break;
            case "中点轴3": p.StageAxis3 = value; break;
            case "中点公差": if (double.TryParse(value, out var sct)) p.StageCenterToleranceUm = sct; break;
            case "验证光斑在视场": p.VerifySpotInView = value is "是" or "true" or "True" or "1"; break;
            case "视场窗口": if (double.TryParse(value, out var svw)) p.SpotViewWindowUm = svw; break;
            case "量程半宽": if (double.TryParse(value, out var shw)) p.SensorHalfWidthUm = shw; break;
            case "边缘阈值": if (double.TryParse(value, out var em)) p.EdgeMarginUm = em; break;
            case "自动对中": p.AutoCenterSpot = value is "是" or "true" or "True" or "1"; break;
            case "对中目标X": if (double.TryParse(value, out var ctx)) p.CenterTargetX = ctx; break;
            case "对中目标Y": if (double.TryParse(value, out var cty)) p.CenterTargetY = cty; break;
            case "对中公差": if (double.TryParse(value, out var cst)) p.CenterSpotToleranceUm = cst; break;
            case "对中迭代": if (int.TryParse(value, out var cmi)) p.CenterSpotMaxIterations = cmi; break;
            case "对中单步": if (double.TryParse(value, out var cms)) p.CenterSpotMaxStepUm = cms; break;
            case "对中试探": if (double.TryParse(value, out var csp)) p.CenterSpotProbeUm = csp; break;
            case "像光斑系数": if (double.TryParse(value, out var slp)) p.SpotLikePeakFactor = slp; break;
            case "初始位置名": p.StartPositionName = value; break;
            case "输入X轴": p.InputXAxis = value; break;
            case "输入Y轴": p.InputYAxis = value; break;
            case "输入θZ轴": p.InputThetaZAxis = value; break;
            case "首通道": if (int.TryParse(value, out var c1)) p.FirstChannel = c1; break;
            case "尾通道": if (int.TryParse(value, out var c2)) p.LastChannel = c2; break;
            case "用光开关": p.UseOpticalSwitch = value is "是" or "true" or "True" or "1"; break;
            case "切换等待": if (int.TryParse(value, out var sw)) p.SwitchSettleMs = sw; break;
            case "X范围": if (double.TryParse(value, out var xr)) p.XRange = xr; break;
            case "X步距": if (double.TryParse(value, out var xs)) p.XStep = xs; break;
            case "Y范围": if (double.TryParse(value, out var yr)) p.YRange = yr; break;
            case "Y步距": if (double.TryParse(value, out var ys)) p.YStep = ys; break;
            case "最多点数": if (int.TryParse(value, out var mp)) p.MaxSearchPoints = mp; break;
            case "扩展轮数": if (int.TryParse(value, out var er)) p.MaxExpandRounds = er; break;
            case "扩展倍数": if (double.TryParse(value, out var ef)) p.ExpandFactor = ef; break;
            case "精扫轮数": if (int.TryParse(value, out var ri)) p.RefineIterations = ri; break;
            case "候选点数": if (int.TryParse(value, out var mc)) p.MaxCandidates = mc; break;
            case "速度": if (double.TryParse(value, out var sp)) p.SpeedPps = sp; break;
            case "每点等待": if (int.TryParse(value, out var sm)) p.SettleMs = sm; break;
            case "采样次数": if (int.TryParse(value, out var sa)) p.Samples = sa; break;
            case "峰值下限": if (double.TryParse(value, out var pk)) p.MinPeak = pk; break;
            case "拟合度下限": if (double.TryParse(value, out var fp)) p.MinFitPercent = fp; break;
            case "拟合度刻度": p.FitScale = value.StartsWith("×100") ? 1 : value.Contains("百分比") ? 2 : 0; break;
            case "直径下限": if (double.TryParse(value, out var md)) p.MinDiameterUm = md; break;
            case "直径上限": if (double.TryParse(value, out var xd)) p.MaxDiameterUm = xd; break;
            case "要求拟合度": p.RequireGaussFit = value is "是" or "true" or "True" or "1"; break;
        }
    }
}

/// <summary>InitialSpotFind.ini 的进程内缓存。</summary>
public static class InitialSpotHub
{
    private static readonly object Gate = new();
    private static readonly InitialSpotStore Store = new();
    private static IReadOnlyList<InitialSpotProfile> _profiles = Load();
    private static InitialSpotResult? _lastResult;

    public static string ConfigPath => Store.Path;

    public static IReadOnlyList<InitialSpotProfile> Profiles
    {
        get
        {
            lock (Gate)
                return _profiles;
        }
    }

    /// <summary>最近一次「寻找初始光斑」的结果（调 θZ 平衡时用）。</summary>
    public static InitialSpotResult? LastResult
    {
        get
        {
            lock (Gate)
                return _lastResult;
        }
    }

    public static InitialSpotProfile? Find(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? null
            : Profiles.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static void Update(IEnumerable<InitialSpotProfile> profiles)
    {
        lock (Gate)
        {
            var list = profiles.Select(p => p.Clone()).ToList();
            Store.Save(list, _lastResult?.First, _lastResult?.Last);
            _profiles = list;
        }
    }

    public static void SaveResult(InitialSpotResult result)
    {
        lock (Gate)
        {
            _lastResult = result;
            Store.Save(_profiles, result.First, result.Last);
        }
    }

    public static void Reload()
    {
        lock (Gate)
            _profiles = Load();
    }

    private static IReadOnlyList<InitialSpotProfile> Load()
    {
        try
        {
            return Store.Load();
        }
        catch
        {
            return Array.Empty<InitialSpotProfile>();
        }
    }
}

/// <summary>寻找初始光斑的日志（Logs\InitialSpot.log）。</summary>
public static class InitialSpotLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("InitialSpot");

    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "InitialSpot.log");

    public static void Write(string message) => Log.Info(message);
}
