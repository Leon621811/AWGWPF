using System.Globalization;
using System.IO;
using System.Text;

namespace AwgWpf.Coupling;

/// <summary>闭环压合的控制方式：到底在“控制什么”。</summary>
public enum PressureControlMode
{
    /// <summary>压力闭环：压到目标压力（力）。适合“压紧/挤出多余胶”，对间隙精度要求不高。</summary>
    Pressure = 0,

    /// <summary>
    /// 间隙闭环：用间隙传感器（位移/电容/激光）直接量两个面的间隙，闭环到目标间隙（如 10 μm）。
    /// 压力只当“力上限保护”。这是控制“胶层厚度/平行面间隙”精度最高的做法。
    /// </summary>
    Gap = 1,

    /// <summary>
    /// 触零退距：用压力增量触零（两个面刚贴住 = 间隙 0），再按编码器精确退回“目标间隙 + 弹性补偿”。
    /// 不需要间隙传感器，适合“已经有压力传感器、想要 10 μm 级间隙”的场合。
    /// </summary>
    TouchRetract = 2
}

public static class PressureControlModes
{
    /// 「压力闭环（按压力）」的界面文本。
    public const string PressureText = "压力闭环（按压力）";
    /// 「间隙闭环（按间隙传感器）」的界面文本。
    public const string GapText = "间隙闭环（按间隙传感器）";
    /// 「触零退距（触零+退回）」的界面文本。
    public const string TouchRetractText = "触零退距（压力触零+退回）";

    public static IReadOnlyList<string> All { get; } = new[] { PressureText, GapText, TouchRetractText };

    /// 把枚举值转成界面显示文本。
    public static string ToText(PressureControlMode mode) => mode switch
    {
        PressureControlMode.Gap => GapText,
        PressureControlMode.TouchRetract => TouchRetractText,
        _ => PressureText
    };

    /// 从界面文本解析回枚举值（无法识别时用默认值）。
    public static PressureControlMode Parse(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.StartsWith("间隙", StringComparison.Ordinal) || value.Contains("gap", StringComparison.OrdinalIgnoreCase))
            return PressureControlMode.Gap;
        if (value.StartsWith("触零", StringComparison.Ordinal) || value.Contains("退距", StringComparison.Ordinal))
            return PressureControlMode.TouchRetract;
        return PressureControlMode.Pressure;
    }
}

/// <summary>
/// 一个「闭环压合方案」= 一次压合的全部参数：控制方式（压力/间隙/触零退距）、走哪个轴、
/// 上抬与接触探测、目标值、允差、速度、保压、保护、收尾。
/// <para>
/// 设计思路：流程步骤只有 3 个参数位，所以把调参全部收进这个可命名的方案里，
/// 流程里只写「闭环压合 方案A」——换参数只改方案，不用动流程；
/// 同一个方案可以被多个流程复用（和「移动到位置」引用位置名是一样的用法）。
/// </para>
/// </summary>
public sealed class PressureLoopProfile
{
    /// <summary>控制方式：压力 / 间隙 / 触零退距。</summary>
    public PressureControlMode ControlMode { get; set; } = PressureControlMode.Pressure;

    /// <summary>
    /// 间隙传感器名（Sensors.ini 里的「名称」，类型=距离/位移）。
    /// 只有「间隙闭环」用；「触零退距」可以留空（留空就只按编码器走）。
    /// </summary>
    public string GapSensorName { get; set; } = "";

    /// <summary>目标间隙（轴单位，一般是 μm），例如 10。</summary>
    public double TargetGap { get; set; } = 10;

    /// <summary>间隙允差 ±（同单位），例如 1。</summary>
    public double GapTolerance { get; set; } = 1;

    /// <summary>间隙闭环的步长增益：步长 = 间隙误差 × 本值（夹在 最小~最大步长）；建议 0.5~1，大了会来回过冲。</summary>
    public double GapStepGain { get; set; } = 0.7;

    /// <summary>
    /// 触零退距的弹性补偿（μm/度）：触零时机构/胶层被压缩，按编码器退回设定距离后，实际间隙会偏。
    /// 正 = 多退一点（间隙变大）；负 = 少退一点（间隙变小）。标定一次即可。
    /// 标定公式：新值 = 原值 + (目标间隙 − 实测间隙)。
    /// </summary>
    public double RetractCompensation { get; set; }

    public string ControlModeText
    {
        get => PressureControlModes.ToText(ControlMode);
        set => ControlMode = PressureControlModes.Parse(value);
    }

    /// 是否为压力闭环控制。
    public bool IsPressureControl => ControlMode == PressureControlMode.Pressure;

    /// 是否为间隙闭环控制。
    public bool IsGapControl => ControlMode == PressureControlMode.Gap;

    public bool IsTouchRetract => ControlMode == PressureControlMode.TouchRetract;

    /// <summary>需要间隙传感器（只有“间隙闭环”必须）。</summary>
    public bool NeedsGapSensor => ControlMode == PressureControlMode.Gap;

    /// <summary>方案名（流程里引用的就是它），必须唯一。</summary>
    public string Name { get; set; } = "";

    /// 是否启用。
    public bool Enabled { get; set; } = true;

    /// 备注说明。
    public string Note { get; set; } = "";

    /// <summary>压力传感器名（Sensors.ini 里的「名称」，建议 类型=压力）。</summary>
    public string SensorName { get; set; } = "";

    /// <summary>执行压胶的轴名（Motor.ini 里的轴名，一般是 Z 轴）。</summary>
    public string AxisName { get; set; } = "";

    /// <summary>true = 沿“正方向”压（界面方向，已按 Motor.ini 运动方向换算）。</summary>
    public bool PressPositive { get; set; } = true;

    // ---------- 速度 ----------

    /// <summary>快进速度（pps）：还没接触胶/工件时的逼近速度。</summary>
    public double ApproachSpeed { get; set; } = 5000;

    /// <summary>细压速度（pps）：已经接触、开始逼近目标压力时的速度。</summary>
    public double PressSpeed { get; set; } = 500;

    /// <summary>退让速度（pps）：压力超了往回退用的速度。</summary>
    public double BackoffSpeed { get; set; } = 3000;

    // ---------- 目标与判稳 ----------

    /// <summary>目标压力（传感器工程单位，如 kPa / N）。</summary>
    public double TargetPressure { get; set; } = 10;

    /// <summary>允差 ±（同单位）。</summary>
    public double Tolerance { get; set; } = 0.5;

    /// <summary>保压时间（秒）：到位后保持 N 秒再收尾。</summary>
    public double HoldSeconds { get; set; } = 2;

    /// <summary>连续落在允差带内多少毫秒算“到位”（防抖）。</summary>
    public int StabilityMs { get; set; } = 300;

    /// <summary>采样间隔（ms）。</summary>
    public int SampleIntervalMs { get; set; } = 100;

    /// <summary>接触判定阈值（同单位）：压力从基线上升超过这个值就算“已接触”，从快进切到细压。</summary>
    public double ContactDelta { get; set; } = 0.2;

    // ---------- 连续靠近（快） ----------

    /// <summary>
    /// true = 连续靠近：一边走一边读压力，增量到「触发比例×阈值」就缓停，再交给步进+精探找触零点。
    /// false = 纯步进（每走一步停下再看）。连续靠近只负责“把大部分行程快速走完”，精度仍由步进精探保证。
    /// </summary>
    public bool ContinuousApproach { get; set; }

    /// <summary>连续靠近的触发比例：压力增量达到「阈值 × 本值」就开始缓停（默认 0.2 = 20%）。</summary>
    public double ContinuousTriggerRatio { get; set; } = 0.2;

    /// <summary>
    /// 慢爬速度（pps）：连续靠近到触发点后，用这个速度再爬到最后阈值（0 = 不慢爬，直接一次到阈值）。
    /// 快进速度 5000 pps + 50 ms 采样时一个周期就走 ~16μm，接触刚度 1kPa/μm 时会一次预压到 15kPa 以上；
    /// 慢爬到 300 pps 后每周期只走 ~1μm，预压就只剩阈值附近。
    /// </summary>
    public double CreepSpeed { get; set; } = 300;

    /// <summary>缓停后停留（ms）：等机构/传感器稳下来再读数、再切步进。</summary>
    public int StopSettleMs { get; set; } = 200;

    /// <summary>
    /// 连续靠近过冲后，“退回阈值以下”的步长（μm/度）；0 = 用「探测步长」。
    /// </summary>
    public double ClearBackoffStep { get; set; }

    // ---------- 接触探测（抬升 → 下降 → 回退） ----------

    /// <summary>下压前先上抬再下降探测接触点（推荐开：能给每次压胶一个一致的起点）。</summary>
    public bool ProbeEnabled { get; set; } = true;

    /// <summary>上抬距离（μm/度）：先离开工件这么远，把残余应力和回程间隙清掉。</summary>
    public double LiftDistance { get; set; } = 200;

    /// <summary>上抬/探测量程内的快走速度（pps）。</summary>
    public double LiftSpeed { get; set; } = 2000;

    /// <summary>上抬后停留（ms）：让胶回流、压力读数回零，再采基线。</summary>
    public int LiftSettleMs { get; set; } = 200;

    /// <summary>接触判定后连续确认时间（ms）：防止单点噪声尖峰被当成接触。</summary>
    public int ContactConfirmMs { get; set; } = 200;

    /// <summary>探测步长（μm/度）：探测阶段每走一步就停下来看压力；0 = 用「粗步长」。</summary>
    public double ProbeStep { get; set; } = 50;

    /// <summary>探测最大行程（μm/度）：走这么远还没接触到就判失败（防压空/撞件）。</summary>
    public double ProbeMaxTravel { get; set; } = 3000;

    /// <summary>接触后回退距离（μm/度）：确认接触后退开这么远，再从这个小间隙开始精压。</summary>
    public double BackoffAfterContact { get; set; } = 50;

    /// <summary>
    /// 读数滤波样本数（中值滤波，1 = 不滤波）：压力传感器末几位跳动大时，多取几个样本取中值。
    /// </summary>
    public int FilterSamples { get; set; } = 3;

    /// <summary>
    /// 噪声倍数：接触阈值至少取「噪声 × 这个倍数」（0 = 不做自适应）。
    /// 例如噪声 σ=0.05 、倍数 6 → 阈值不会小于 0.3，避免噪声自己触发“接触”。
    /// </summary>
    public double NoiseMultiplier { get; set; } = 6;

    // ---------- 步长（比例逼近） ----------

    /// <summary>粗逼近步长（μm/度）：未接触时的每步距离。</summary>
    public double CoarseStep { get; set; } = 50;

    /// <summary>单步上限（μm/度）。</summary>
    public double MaxStep { get; set; } = 100;

    /// <summary>单步下限（μm/度）：太小的步长发不下脉冲。</summary>
    public double MinStep { get; set; } = 1;

    /// <summary>步长增益（μm/度 每单位压力）：步长 = 压力误差 × 增益，再夹到 [MinStep, MaxStep]。</summary>
    public double StepGain { get; set; } = 5;

    // ---------- 保护 ----------

    /// <summary>从起点算的最大行程（μm/度），超过即判失败并停下。</summary>
    public double MaxTravel { get; set; } = 3000;

    /// <summary>超压保护阈值（同单位，0 = 不启用）：压力达到该值立即停轴。</summary>
    public double OverPressure { get; set; }

    /// <summary>总超时（秒）。</summary>
    public double TimeoutSeconds { get; set; } = 120;

    /// <summary>压力传感器读不到时最多重试几次（每次间隔采样周期）。</summary>
    public int ReadRetries { get; set; } = 3;

    // ---------- 收尾 ----------

    /// <summary>保压结束后回退到本次开始的坐标。</summary>
    public bool ReturnToStart { get; set; } = true;

    /// <summary>回退后再多走的偏移（μm/度，正负=方向；用于释放胶层应力）。</summary>
    public double ReturnOffset { get; set; }

    /// <summary>到位后打开（保压结束再关掉）的 IO 输出功能名，可空（例如 UV 快门 / 气缸）。</summary>
    public string OnTargetIo { get; set; } = "";

    /// <summary>到位后点 UV 机，保压结束熄灭。</summary>
    public bool OnTargetUv { get; set; }

    // ---------- 派生 ----------

    /// <summary>压向符号（+1 / -1）。</summary>
    public int PressSign => PressPositive ? 1 : -1;

    /// 方向文本。
    public string DirectionText => PressPositive ? "正方向" : "负方向";

    /// <summary>一句可读摘要（界面/日志用）。</summary>
    public string Describe()
    {
        if (string.IsNullOrWhiteSpace(Name))
            return "（未命名压胶方案）";

        var sensor = string.IsNullOrWhiteSpace(SensorName) ? "未选压力传感器" : SensorName;
        var axis = string.IsNullOrWhiteSpace(AxisName) ? "未选轴" : AxisName;
        var probe = ProbeEnabled
            ? $"，上抬 {LiftDistance:0.###} 探测接触（阈值 {ContactDelta:0.###}" +
              (ContinuousApproach ? "，连续靠近" : "，步进靠近") + "）"
            : "，不探测";

        var goal = ControlMode switch
        {
            PressureControlMode.Gap =>
                $"间隙 {TargetGap:0.###}±{GapTolerance:0.###}（{(string.IsNullOrWhiteSpace(GapSensorName) ? "未选间隙传感器" : GapSensorName)}，" +
                $"力上限 {(OverPressure > 0 ? OverPressure.ToString("0.###") : "未设")} {sensor}）",
            PressureControlMode.TouchRetract =>
                $"触零后退 {TargetGap:0.###}±{RetractCompensation:0.###}（压力触零：{sensor}）",
            _ => $"压力 {TargetPressure:0.###}±{Tolerance:0.###}（{sensor}）"
        };

        return $"{axis} {DirectionText}压合{goal}，快进 {ApproachSpeed:0}/细压 {PressSpeed:0} pps，" +
               $"保压 {HoldSeconds:0.##}s{probe}";
    }

    /// <summary>
    /// 流程步骤「闭环压合」的参数2/参数3 覆盖：
    /// 参数2 = 目标值（压力闭环=目标压力；间隙闭环/触零退距=目标间隙），参数3 = 保压秒。
    /// 留空或非法值则保持方案里的原值。
    /// </summary>
    public void ApplyOverrides(string? param2, string? param3)
    {
        if (TryParseNumber(param2, out var target) && target > 0)
        {
            if (IsPressureControl)
                TargetPressure = target;
            else
                TargetGap = target;
        }

        if (!string.IsNullOrWhiteSpace(param3)
            && TryParseNumber(param3, out var hold) && hold >= 0)
            HoldSeconds = hold;
    }

    private static bool TryParseNumber(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text))
            return false;

        return double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value)
               || double.TryParse(text.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }

    /// 深拷贝。
    public PressureLoopProfile Clone() => (PressureLoopProfile)MemberwiseClone();

    public static PressureLoopProfile CreateDefault(int index) => new()
    {
        Name = $"压胶方案{Math.Max(1, index)}",
        Note = "",
        Enabled = true
    };
}

/// <summary>
/// PressureLoops.ini 读写：一个 [方案N] 段 = 一个压胶方案。
/// </summary>
public sealed class PressureLoopStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public PressureLoopStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("PressureLoops.ini");

    private const string IntKeySample = "采样间隔";
    private const string IntKeyStability = "判稳毫秒";
    private const string IntKeyRetries = "读取重试";

    public List<PressureLoopProfile> Load()
    {
        var list = new List<PressureLoopProfile>();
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

        PressureLoopProfile? current = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                current = new PressureLoopProfile();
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

    public void Save(IEnumerable<PressureLoopProfile> profiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 压胶方案（压力闭环）设置（耦合设置 → 压胶方案设置）");
        sb.AppendLine("; 一个 [方案N] 段 = 一个压胶方案；流程里用「压力闭环」动作 + 方案名引用");
        sb.AppendLine("; 压力单位 = 传感器设置里该传感器的工程单位（如 kPa / N），行程/间隙单位 = 轴单位（μm / 度）");
        sb.AppendLine("; 控制方式：压力闭环=压到目标压力；间隙闭环=用间隙传感器闭环到目标间隙；触零退距=压力触零后按编码器退回目标间隙");
        sb.AppendLine("; 压向=正/负：正 = 沿该轴界面方向“正”压（已按 Motor.ini 运动方向换算）");
        sb.AppendLine();

        var index = 0;
        foreach (var p in profiles)
        {
            index++;
            sb.AppendLine($"[方案{index}]");
            sb.AppendLine($"名称={p.Name}");
            sb.AppendLine($"启用={(p.Enabled ? "是" : "否")}");
            sb.AppendLine($"备注={p.Note}");
            sb.AppendLine($"控制方式={p.ControlModeText}");
            sb.AppendLine($"间隙传感器={p.GapSensorName}");
            sb.AppendLine($"目标间隙={F(p.TargetGap)}");
            sb.AppendLine($"间隙允差={F(p.GapTolerance)}");
            sb.AppendLine($"间隙步长增益={F(p.GapStepGain)}");
            sb.AppendLine($"弹性补偿={F(p.RetractCompensation)}");
            sb.AppendLine($"传感器={p.SensorName}");
            sb.AppendLine($"轴={p.AxisName}");
            sb.AppendLine($"压向={(p.PressPositive ? "正" : "负")}");
            sb.AppendLine($"快进速度={F(p.ApproachSpeed)}");
            sb.AppendLine($"细压速度={F(p.PressSpeed)}");
            sb.AppendLine($"退让速度={F(p.BackoffSpeed)}");
            sb.AppendLine($"目标压力={F(p.TargetPressure)}");
            sb.AppendLine($"允差={F(p.Tolerance)}");
            sb.AppendLine($"保压秒={F(p.HoldSeconds)}");
            sb.AppendLine($"{IntKeyStability}={p.StabilityMs}");
            sb.AppendLine($"{IntKeySample}={p.SampleIntervalMs}");
            sb.AppendLine($"接触阈值={F(p.ContactDelta)}");
            sb.AppendLine($"连续靠近={(p.ContinuousApproach ? "是" : "否")}");
            sb.AppendLine($"连续靠近触发比例={F(p.ContinuousTriggerRatio)}");
            sb.AppendLine($"慢爬速度={F(p.CreepSpeed)}");
            sb.AppendLine($"缓停后停留毫秒={p.StopSettleMs}");
            sb.AppendLine($"脱离后退步长={F(p.ClearBackoffStep)}");
            sb.AppendLine($"启用接触探测={(p.ProbeEnabled ? "是" : "否")}");
            sb.AppendLine($"上抬距离={F(p.LiftDistance)}");
            sb.AppendLine($"上抬速度={F(p.LiftSpeed)}");
            sb.AppendLine($"上抬停留毫秒={p.LiftSettleMs}");
            sb.AppendLine($"接触确认毫秒={p.ContactConfirmMs}");
            sb.AppendLine($"探测步长={F(p.ProbeStep)}");
            sb.AppendLine($"探测最大行程={F(p.ProbeMaxTravel)}");
            sb.AppendLine($"接触后回退={F(p.BackoffAfterContact)}");
            sb.AppendLine($"滤波样本={p.FilterSamples}");
            sb.AppendLine($"噪声倍数={F(p.NoiseMultiplier)}");
            sb.AppendLine($"粗步长={F(p.CoarseStep)}");
            sb.AppendLine($"最大步长={F(p.MaxStep)}");
            sb.AppendLine($"最小步长={F(p.MinStep)}");
            sb.AppendLine($"步长增益={F(p.StepGain)}");
            sb.AppendLine($"最大行程={F(p.MaxTravel)}");
            sb.AppendLine($"超压保护={F(p.OverPressure)}");
            sb.AppendLine($"超时秒={F(p.TimeoutSeconds)}");
            sb.AppendLine($"{IntKeyRetries}={p.ReadRetries}");
            sb.AppendLine($"保压后回退={(p.ReturnToStart ? "是" : "否")}");
            sb.AppendLine($"回退偏移={F(p.ReturnOffset)}");
            sb.AppendLine($"到位IO={p.OnTargetIo}");
            sb.AppendLine($"到位UV={(p.OnTargetUv ? "是" : "否")}");
            sb.AppendLine();
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static void Apply(PressureLoopProfile p, string key, string value)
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
            case "控制方式":
                p.ControlMode = PressureControlModes.Parse(value);
                break;
            case "间隙传感器":
                p.GapSensorName = value;
                break;
            case "目标间隙":
                if (TryParse(value, out var vGap)) p.TargetGap = vGap;
                break;
            case "间隙允差":
                if (TryParse(value, out var vGapTol)) p.GapTolerance = vGapTol;
                break;
            case "间隙步长增益":
                if (TryParse(value, out var vGapGain)) p.GapStepGain = vGapGain;
                break;
            case "弹性补偿":
                if (TryParse(value, out var vComp)) p.RetractCompensation = vComp;
                break;
            case "传感器":
                p.SensorName = value;
                break;
            case "轴":
                p.AxisName = value;
                break;
            case "压向":
                p.PressPositive = value is "正" or "正向" or "+" or "1" or "true" or "True"
                                  || value.StartsWith("正", StringComparison.Ordinal);
                break;
            case "快进速度":
                if (TryParse(value, out var v1)) p.ApproachSpeed = v1;
                break;
            case "细压速度":
                if (TryParse(value, out var v2)) p.PressSpeed = v2;
                break;
            case "退让速度":
                if (TryParse(value, out var v3)) p.BackoffSpeed = v3;
                break;
            case "目标压力":
                if (TryParse(value, out var v4)) p.TargetPressure = v4;
                break;
            case "允差":
                if (TryParse(value, out var v5)) p.Tolerance = v5;
                break;
            case "保压秒":
                if (TryParse(value, out var v6)) p.HoldSeconds = v6;
                break;
            case IntKeyStability:
                if (int.TryParse(value, out var v7)) p.StabilityMs = v7;
                break;
            case IntKeySample:
                if (int.TryParse(value, out var v8)) p.SampleIntervalMs = v8;
                break;
            case "接触阈值":
                if (TryParse(value, out var v9)) p.ContactDelta = v9;
                break;
            case "连续靠近":
                p.ContinuousApproach = value is "是" or "true" or "True" or "1";
                break;
            case "慢爬速度":
                if (TryParse(value, out var vCreep)) p.CreepSpeed = vCreep;
                break;
            case "连续靠近触发比例":
                if (TryParse(value, out var vRatio)) p.ContinuousTriggerRatio = vRatio;
                break;
            case "缓停后停留毫秒":
                if (int.TryParse(value, out var vStopSettle)) p.StopSettleMs = vStopSettle;
                break;
            case "脱离后退步长":
                if (TryParse(value, out var vClear)) p.ClearBackoffStep = vClear;
                break;
            case "启用接触探测":
                p.ProbeEnabled = value is "是" or "true" or "True" or "1";
                break;
            case "上抬距离":
                if (TryParse(value, out var vLift)) p.LiftDistance = vLift;
                break;
            case "上抬速度":
                if (TryParse(value, out var vLiftSpeed)) p.LiftSpeed = vLiftSpeed;
                break;
            case "上抬停留毫秒":
                if (int.TryParse(value, out var vLiftSettle)) p.LiftSettleMs = vLiftSettle;
                break;
            case "接触确认毫秒":
                if (int.TryParse(value, out var vConfirm)) p.ContactConfirmMs = vConfirm;
                break;
            case "探测步长":
                if (TryParse(value, out var vProbeStep)) p.ProbeStep = vProbeStep;
                break;
            case "探测最大行程":
                if (TryParse(value, out var vProbeTravel)) p.ProbeMaxTravel = vProbeTravel;
                break;
            case "接触后回退":
                if (TryParse(value, out var vBackoffContact)) p.BackoffAfterContact = vBackoffContact;
                break;
            case "滤波样本":
                if (int.TryParse(value, out var vFilter)) p.FilterSamples = vFilter;
                break;
            case "噪声倍数":
                if (TryParse(value, out var vNoise)) p.NoiseMultiplier = vNoise;
                break;
            case "粗步长":
                if (TryParse(value, out var v10)) p.CoarseStep = v10;
                break;
            case "最大步长":
                if (TryParse(value, out var v11)) p.MaxStep = v11;
                break;
            case "最小步长":
                if (TryParse(value, out var v12)) p.MinStep = v12;
                break;
            case "步长增益":
                if (TryParse(value, out var v13)) p.StepGain = v13;
                break;
            case "最大行程":
                if (TryParse(value, out var v14)) p.MaxTravel = v14;
                break;
            case "超压保护":
                if (TryParse(value, out var v15)) p.OverPressure = v15;
                break;
            case "超时秒":
                if (TryParse(value, out var v16)) p.TimeoutSeconds = v16;
                break;
            case IntKeyRetries:
                if (int.TryParse(value, out var v17)) p.ReadRetries = v17;
                break;
            case "保压后回退":
                p.ReturnToStart = value is "是" or "true" or "True" or "1";
                break;
            case "回退偏移":
                if (TryParse(value, out var v18)) p.ReturnOffset = v18;
                break;
            case "到位IO":
                p.OnTargetIo = value;
                break;
            case "到位UV":
                p.OnTargetUv = value is "是" or "true" or "True" or "1";
                break;
        }
    }

    private static string F(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static bool TryParse(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
           || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
}

/// <summary>压胶方案全局持有者（设置窗口 / 流程执行共用）。</summary>
public static class PressureLoopHub
{
    private static readonly object Gate = new();
    private static readonly PressureLoopStore Store = new();
    private static IReadOnlyList<PressureLoopProfile> _profiles = Load();

    public static string ConfigPath => Store.Path;

    public static IReadOnlyList<PressureLoopProfile> Profiles
    {
        get
        {
            lock (Gate)
                return _profiles;
        }
    }

    /// <summary>流程里「压力闭环」动作的候选方案名。</summary>
    public static IReadOnlyList<string> Names()
        => Profiles.Where(p => p.Enabled).Select(p => p.Name).ToArray();

    public static PressureLoopProfile? Find(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? null
            : Profiles.FirstOrDefault(p =>
                string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static void Update(IEnumerable<PressureLoopProfile> profiles)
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

    private static IReadOnlyList<PressureLoopProfile> Load()
    {
        try
        {
            return new PressureLoopStore().Load();
        }
        catch
        {
            return Array.Empty<PressureLoopProfile>();
        }
    }
}
