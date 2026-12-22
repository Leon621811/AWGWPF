namespace AwgWpf.Motor;

public enum AxisKind { Linear, Rotary }

public enum AxisUnit { Micron, Degree }

/// <summary>轴类型的自由文本与内部直线/旋转语义之间的兼容解析。</summary>
public static class AxisKinds
{
    public static string DefaultText(AxisKind kind) => kind == AxisKind.Rotary ? "旋转" : "直线";

    public static string StoredText(string? text, AxisKind kind)
        => string.IsNullOrWhiteSpace(text) ? DefaultText(kind) : text.Trim();

    public static AxisKind Resolve(string? text, AxisKind fallback)
    {
        if (string.IsNullOrWhiteSpace(text))
            return fallback;

        var value = text.Trim();
        var lower = value.ToLowerInvariant();
        if (value.Contains('θ') || lower.Contains("theta")
            || value.Contains("旋转") || value.Contains("转动") || value.Contains("角度")
            || lower.Contains("rotary") || lower.Contains("rotation"))
            return AxisKind.Rotary;

        if (value.Contains("直线") || value.Contains("线性") || value.Contains("平移")
            || lower.Contains("linear") || lower.Contains("translation"))
            return AxisKind.Linear;

        return fallback;
    }
}

/// <summary>型号预设：步距角 + 默认细分 + 直线/旋转（+导程/减速比占位）。</summary>
public sealed record AxisModelPreset
{
    public string Model { get; init; } = "";
    public AxisKind Kind { get; init; } = AxisKind.Linear;
    /// <summary>现场自由填写的类型文本；空则按 Kind 写为「直线 / 旋转」。</summary>
    public string TypeText { get; init; } = "";
    public double StepAngleDeg { get; init; } = 1.8;
    public int Subdivision { get; init; } = 8;
    public double LeadMicron { get; init; }

    /// <summary>旋转轴减速比。0 = 未标定（必须现场填，不能默认 1，否则会误判为已标定）。</summary>
    public double GearRatio { get; init; }
    /// 备注说明。
    public string Note { get; init; } = "";

    /// <summary>
    /// 换算系数（脉冲/单位），直接取自原工程 MPC2810.ConPmove 的型号分支。
    /// 下发脉冲 = 界面值 × 本系数；1.0 表示 1 脉冲 = 1 单位（如 "2相"）。
    /// </summary>
    public double PulseFactor { get; init; } = 1.0;
}

/// <summary>
/// 内置型号预设表（原工程 MPC2810.ConPmove 的型号分支）。
/// 现场增删型号请到「马达设置 → 型号设置」，保存到 Configuration\AxisModels.ini；
/// 这里只作为“文件不存在 / 恢复默认”时的初始值。
/// </summary>
public static class AxisModelPresets
{
    public static IReadOnlyList<AxisModelPreset> BuiltIn { get; } = new[]
    {
        // 系数来源：MPC2810.ConPmove() 的型号分支（第 1745~1816 行），勿随意改动
        new AxisModelPreset { Model = "KXL",         Kind = AxisKind.Linear, PulseFactor = 5 },
        new AxisModelPreset { Model = "Suruga-0.36", Kind = AxisKind.Linear, PulseFactor = 20 },
        new AxisModelPreset { Model = "Suruga-0.72", Kind = AxisKind.Linear, PulseFactor = 10 },
        new AxisModelPreset { Model = "Suruga-θ",    Kind = AxisKind.Rotary, PulseFactor = 10000.0 / 3 },
        new AxisModelPreset { Model = "2相",          Kind = AxisKind.Linear, PulseFactor = 1 },
        new AxisModelPreset { Model = "KGW06075",    Kind = AxisKind.Rotary, PulseFactor = 100000.0 / 16 },
        new AxisModelPreset { Model = "KGW06100",    Kind = AxisKind.Rotary, PulseFactor = 1000000.0 / 2466 * 20 },
        new AxisModelPreset { Model = "KGW06075T",   Kind = AxisKind.Rotary, PulseFactor = 500 * 20 / 0.70303334 },
        new AxisModelPreset { Model = "KGW06075K",   Kind = AxisKind.Rotary, PulseFactor = 20 / 0.001416 },
        new AxisModelPreset { Model = "KGW06125",    Kind = AxisKind.Rotary, PulseFactor = 1000000000.0 / 871427 * 20 },
        new AxisModelPreset { Model = "KGW06050",    Kind = AxisKind.Rotary, PulseFactor = 1000000.0 / 225 },
        new AxisModelPreset { Model = "KGW04040",    Kind = AxisKind.Rotary, PulseFactor = 100000.0 / 15 },
        new AxisModelPreset { Model = "KGW06100T",   Kind = AxisKind.Rotary, PulseFactor = 500 * 20 / 0.53799645 },
        new AxisModelPreset { Model = "KGW06100K",   Kind = AxisKind.Rotary, PulseFactor = 20 / 0.001086 },
        new AxisModelPreset { Model = "KGW06125T",   Kind = AxisKind.Rotary, PulseFactor = 20 / 0.000871427 },
        new AxisModelPreset { Model = "KGW06125K",   Kind = AxisKind.Rotary, PulseFactor = 20 / 0.000894 },
        new AxisModelPreset { Model = "KRW06360",    Kind = AxisKind.Rotary, PulseFactor = 5000, Note = "取自 GetMovePos" },
    };

    /// <summary>兼容旧调用：等于当前生效的型号库（可能来自 AxisModels.ini）。</summary>
    public static IReadOnlyList<AxisModelPreset> All => AxisModelCatalog.All;

    public static AxisModelPreset? Find(string? model) => AxisModelCatalog.Find(model);
}

/// <summary>五组速度（原 Motor.ini 的 5 类 × 高低速）。</summary>
public sealed record AxisSpeeds
{
    public double HomeHigh { get; init; } = 10000;
    public double HomeLow { get; init; } = 2000;
    public double ScanHigh { get; init; } = 20000;
    public double ScanLow { get; init; } = 2000;
    public double ClimbHigh { get; init; } = 2000;
    public double ClimbLow { get; init; } = 500;
    public double StepHigh { get; init; } = 10000;
    public double StepLow { get; init; } = 1000;
    public double MoveHigh { get; init; } = 20000;
    public double MoveLow { get; init; } = 2000;
}

/// <summary>软限位（工程单位）。</summary>
public sealed record AxisSoftLimit
{
    public double Min { get; init; }
    public double Max { get; init; }
    /// 是否启用。
    public bool Enabled { get; init; }
}

/// <summary>回零方式：走原点开关 / 回负限位 / 回正限位。</summary>
public enum HomeMethod
{
    /// <summary>走原点开关（ORG），用卡的回原点模式。</summary>
    Origin = 0,

    /// <summary>朝负限位走，压到负限位后停止并清零。</summary>
    NegativeLimit = 1,

    /// <summary>朝正限位走，压到正限位后停止并清零。</summary>
    PositiveLimit = 2
}

/// <summary>回零方式的中文显示与 ini 互转。</summary>
public static class HomeMethods
{
    public const string OriginText = "原点";
    public const string NegativeLimitText = "负限位";
    public const string PositiveLimitText = "正限位";

    public static string ToText(HomeMethod method) => method switch
    {
        HomeMethod.NegativeLimit => NegativeLimitText,
        HomeMethod.PositiveLimit => PositiveLimitText,
        _ => OriginText
    };

    /// <summary>兼容 ini 里的中文或数字（0 原点 / 1 负限位 / 2 正限位）。</summary>
    public static HomeMethod Parse(string? text)
    {
        var value = (text ?? "").Trim().ToLowerInvariant();
        return value switch
        {
            "负限位" or "负" or "1" or "-1" or "negativelimit" => HomeMethod.NegativeLimit,
            "正限位" or "正" or "2" or "positivelimit" => HomeMethod.PositiveLimit,
            _ => HomeMethod.Origin
        };
    }

    public static int DirectionFromText(string? text)
        => (text ?? "").Trim().ToLowerInvariant() is "正向" or "正" or "1" or "+1" or "true"
            ? 1
            : -1;

    public static string DirectionToText(int direction) => direction >= 0 ? "正向" : "负向";
}

/// <summary>
/// 单个轴配置。轴号(Channel)由现场在马达设置里自由映射，1~16（4 卡 × 4 轴）。
/// 精度由 型号(步距角) + 细分 + 导程/减速比 推导，不再手填一个数字。
/// </summary>
public sealed record AxisConfig
{
    /// <summary>稳定键，同时也是 Motor.ini 的段名，如 "Input X"。</summary>
    public string Key { get; init; } = "";

    /// <summary>界面显示名，如 "输入X"。</summary>
    public string DisplayName { get; init; } = "";

    /// <summary>
    /// 主界面「电动控制」区的分组名（对应 Motor.ini 的“分组”）。
    /// 留空时按 直线轴 / 旋转轴 自动分组。
    /// </summary>
    public string Group { get; init; } = "";

    /// <summary>全局轴号 1~16。</summary>
    public int Channel { get; init; }

    /// <summary>是否反向（对应 ini 的运动方向 False）。</summary>
    public bool InvertDirection { get; init; }

    /// <summary>
    /// 主界面「电动控制」区的**显示序号**：小的排前面。
    /// 0 = 未设置，按轴号排（老配置都落在这里，顺序和以前一致）。
    /// </summary>
    public int DisplayOrder { get; init; }

    /// <summary>
    /// 主界面点动的**默认步距**（工程单位 μm / 度），打开程序时填进「步距」框。
    /// 0 = 未设置，按「步进_低速 ÷ 1000」推导（老行为）。
    /// </summary>
    public double DefaultStep { get; init; }

    /// <summary>
    /// 主界面点动的**默认速度**（pps），打开程序时填进「速度」框。
    /// 0 = 未设置，用「步进_高速」（老行为）。
    /// </summary>
    public double DefaultSpeed { get; init; }

    /// <summary>主界面排序键：填了显示序号就按它，没填按轴号排在后面。</summary>
    public int SortOrder => DisplayOrder > 0 ? DisplayOrder : 1000 + Channel;

    public string Model { get; init; } = "";

    public AxisKind Kind { get; init; } = AxisKind.Linear;

    /// <summary>现场自由填写的类型文本；空则按 Kind 显示/保存默认文本。</summary>
    public string TypeText { get; init; } = "";

    public double StepAngleDeg { get; init; } = 1.8;

    public int Subdivision { get; init; } = 8;

    /// <summary>直线轴：丝杆导程 μm。0 表示未标定。</summary>
    public double LeadMicron { get; init; }

    /// <summary>旋转轴：减速比。0 表示未标定。</summary>
    public double GearRatio { get; init; }

    public AxisSpeeds Speeds { get; init; } = new();

    /// <summary>回零方式：原点 / 负限位 / 正限位（每个轴可不同）。</summary>
    public HomeMethod HomeMethod { get; init; } = HomeMethod.Origin;

    /// <summary>原点回零方向：+1 正向 / -1 负向；回限位方式按限位侧自动，不用本字段。</summary>
    public int HomeDirection { get; init; } = -1;

    /// <summary>
    /// 回零方向再反一次（只影响回零时的走向，不影响点动/定位/找光斑）。
    /// <para>
    /// 用途：电机“运动方向”和限位开关接线对不上时，点动是对的但回零往反方向走；
    /// 这里勾上就能只把回零方向反过来，不用改全局方向（改全局会让所有坐标全反）。
    /// </para>
    /// </summary>
    public bool HomeDirectionInvert { get; init; }

    /// <summary>卡的回原点模式 0~3（仅原点回零用）。</summary>
    public int HomeMode { get; init; }

    /// <summary>找到 Home 后相对位移（工程单位，正负号=方向）；移动完把该位置设为 0。</summary>
    public double HomeOffset { get; init; }

    /// <summary>
    /// 本轴回零的**行程保护**（工程单位 μm / 度）。0 = 用默认值（直线 60000μm、旋转 720°）。
    /// <para>
    /// 每根轴的可用行程不一样，统一一个数要么误中止、要么撞机；所以按轴单独设置。
    /// 回零时累计位移超过这个值还没碰到限位/原点 → 立刻停止并报错。
    /// </para>
    /// </summary>
    public double HomeMaxTravel { get; init; }

    /// <summary>实际使用的回零行程保护值（0 时按轴类型给默认）。</summary>
    public double EffectiveHomeMaxTravel => HomeMaxTravel > 0
        ? HomeMaxTravel
        : (Kind == AxisKind.Rotary ? 720.0 : 60000.0);

    /// <summary>
    /// 回限位时如果已经压在该侧限位上：true = 直接清零作为零点（不再运动）；false（默认）= 仍然朝该侧走，
    /// 走到限位/被挡住再清零（现场要求：回负限位就直接往负方向走，不要先做别的）。
    /// <para>
    /// 现场「取料位置」常常就压在负限位上，回零时先往反方向退会让人以为方向反了/要撞东西，
    /// 所以默认直接清零。
    /// </para>
    /// </summary>
    public bool HomeZeroOnLimit { get; init; }

    /// <summary>
    /// 「马达复位 / 全部回零」的执行顺序：**小的先回零**，0 = 未设置（按轴号排）。
    /// <para>
    /// 用途：避免回零时撞机。典型做法是把 Z 填 1（先抬起来/先回零），把 X/Y 填 2、3，
    /// 这样 XY 动的时候 Z 已经不在工件高度上。
    /// </para>
    /// </summary>
    public int HomeOrder { get; init; }

    /// <summary>回零排序键：填了顺序就按它，没填的按轴号排在后面。</summary>
    public int HomeSortOrder => HomeOrder > 0 ? HomeOrder : 1000 + Channel;

    public string HomeMethodText => HomeMethods.ToText(HomeMethod);

    public string HomeDirectionText => HomeMethods.DirectionToText(HomeDirection);

    public AxisSoftLimit Limit { get; init; } = new();

    /// 是否启用。
    public bool Enabled { get; init; } = true;

    // ---------- 派生量 ----------

    /// <summary>每转脉冲数（仅供参考，不参与换算）。</summary>
    public double PulsesPerRev
        => StepAngleDeg > 0 ? 360.0 / StepAngleDeg * Math.Max(1, Subdivision) : 0;

    /// <summary>显示单位：直线轴 μm，旋转轴 度。</summary>
    public AxisUnit Unit => Kind == AxisKind.Rotary ? AxisUnit.Degree : AxisUnit.Micron;

    public string UnitText => Unit == AxisUnit.Degree ? "度" : "μm";

    /// <summary>该型号的换算系数（脉冲/单位）；未收录或非法型号返回 0（未标定）。</summary>
    public double ModelFactor => AxisModelPresets.Find(Model)?.PulseFactor ?? 0;

    /// <summary>单位/脉冲（= 1/系数）；未标定时为 0。</summary>
    public double PulsePerUnit => ModelFactor > 0 ? 1.0 / ModelFactor : 0;

    /// <summary>型号已收录且换算系数有效才允许运动。</summary>
    public bool IsCalibrated => ModelFactor > 0;

    /// <summary>卡号 = (通道-1)/4 + 1。</summary>
    public int CardNo => Channel is >= 1 and <= 16 ? (Channel - 1) / 4 + 1 : 0;

    /// <summary>卡内轴号 = (通道-1)%4 + 1。</summary>
    public int AxisInCard => Channel is >= 1 and <= 16 ? (Channel - 1) % 4 + 1 : 0;

    /// <summary>工程单位 → 脉冲。</summary>
    public int ToPulses(double value)
        => ModelFactor > 0 && double.IsFinite(value)
            ? (int)Math.Round(value * ModelFactor)
            : 0;

    /// <summary>脉冲 → 工程单位（get_abs_pos 返回的是 double 脉冲数）。</summary>
    public double ToUnits(double pulses) => pulses * PulsePerUnit;
}
