namespace AwgWpf.Io;

/// <summary>IO 方向：输入 / 输出。</summary>
public enum IoDirection
{
    Input = 0,
    Output = 1
}

/// <summary>
/// 一个 IO 功能点（一行 = 一个功能），由现场在「IO 设置」里自由配置。
/// 卡号 1~4、位号 1~12（MPC1400 每卡 12 路），旧工程的数字编码为 卡*100+位（1~12=卡1，101~112=卡2…）。
/// </summary>
public sealed record IoFunctionConfig
{
    /// <summary>稳定键（IO.ini 的段名），如 "输出9"；界面改功能名不影响它。</summary>
    public string Key { get; init; } = "";

    /// <summary>界面/流程里用的功能名，如 "点胶气缸上"。</summary>
    public string Name { get; init; } = "";

    /// 输入/输出方向。
    public IoDirection Direction { get; init; } = IoDirection.Output;

    /// <summary>卡号 1~4；0 表示未配置。</summary>
    public int Card { get; init; }

    /// <summary>位号 1~12；0 表示未配置。</summary>
    public int Bit { get; init; }

    /// <summary>低电平有效（默认，MPC1400 的通用 IO 为低电平动作）。</summary>
    public bool ActiveLow { get; init; } = true;

    /// 备注（现场说明该 IO 点的用途）。
    public string Note { get; init; } = "";

    /// 是否启用该 IO 功能点。
    public bool Enabled { get; init; } = true;

    /// 是否为输出点。
    public bool IsOutput => Direction == IoDirection.Output;

    /// 卡号/位号是否在合法范围（卡 1~4、位 1~12）内，即是否已正确配置。
    public bool IsConfigured => Card is >= 1 and <= IoDefaults.MaxCard && Bit is >= 1 and <= IoDefaults.PointsPerCard;

    /// <summary>全局通道号（IIoService 用）：卡号/位号 → 1~48。</summary>
    public int Channel => IsConfigured ? (Card - 1) * IoDefaults.PointsPerCard + Bit : 0;

    /// 方向文本：输出/输入。
    public string DirectionText => IsOutput ? "输出" : "输入";

    /// 有效电平文本：低/高。
    public string LevelText => ActiveLow ? "低" : "高";
}

/// <summary>IO 功能的默认列表（沿用原工程 IO 窗口的 16 路输出 / 10 路输入标签）。</summary>
public static class IoDefaults
{
    /// 每张 IO 卡的通道数（MPC1400 为 12 路）。
    public const int PointsPerCard = 12;
    /// 最大 IO 卡数。
    public const int MaxCard = 4;

    /// <summary>三色灯的固定功能 Key / 默认名称（红=报警、黄=待机、绿=加工）。</summary>
    public static readonly (string Key, string Name)[] TowerLights =
    {
        ("灯-红", "红灯"),
        ("灯-黄", "黄灯"),
        ("灯-绿", "绿灯")
    };

    /// <summary>三色灯自带的蜂鸣器（固定功能 Key / 默认名称）。报警/急停时随红灯一起响。</summary>
    public static readonly (string Key, string Name) Buzzer = ("灯-蜂鸣", "蜂鸣器");

    /// <summary>判断一个功能名是否像蜂鸣器（现场可能自己命名为“蜂鸣器/报警器/Buzzer/BZ”等）。</summary>
    public static bool IsBuzzerName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return false;

        var text = name.Trim();
        return text.Contains("蜂鸣", StringComparison.OrdinalIgnoreCase)
               || text.Contains("报警器", StringComparison.OrdinalIgnoreCase)
               || text.Contains("Buzzer", StringComparison.OrdinalIgnoreCase)
               || text.Contains("BEEP", StringComparison.OrdinalIgnoreCase)
               || text.Equals("BZ", StringComparison.OrdinalIgnoreCase);
    }

    /// 创建默认 IO 功能列表：三色灯/蜂鸣器 + 16 路输出 + 10 路输入，顺序与原工程 IO 窗口一致。
    public static List<IoFunctionConfig> Create()
    {
        var list = new List<IoFunctionConfig>();

        // 三色灯：红=报警、黄=待机、绿=加工/运行（乐创手册 6.2 的官方用法：三个通用输出口）
        // 默认不绑定卡号/位号，请在「IO 设置 → IO 功能配置」里填实际输出点并点「测试」验证。
        Add(list, "灯-红", "红灯");
        Add(list, "灯-黄", "黄灯");
        Add(list, "灯-绿", "绿灯");
        Add(list, Buzzer.Key, Buzzer.Name);

        // 输出：顺序与原工程 IO 窗口一致（1~16）
        Add(list, "输出1", "电爪步1");
        Add(list, "输出2", "电爪步2");
        Add(list, "输出3", "电爪回零");
        Add(list, "输出4", "电爪运行");
        Add(list, "输出5", "电爪复位");
        Add(list, "输出6", "电爪使能");
        Add(list, "输出7", "lens真空1");
        Add(list, "输出8", "FA真空2");
        Add(list, "输出9", "点胶气缸上");
        Add(list, "输出10", "点胶气缸下");
        Add(list, "输出11", "点胶");
        Add(list, "输出12", "点胶气管切换");
        Add(list, "输出13", "下点胶气缸前");
        Add(list, "输出14", "下点胶气缸后");
        Add(list, "输出15", "UV灯气缸下");
        Add(list, "输出16", "右侧真空开关");

        // 输入：顺序与原工程 IO 窗口一致（1~10）
        Add(list, "输入1", "电爪运行", IoDirection.Input);
        Add(list, "输入2", "电爪复位信号", IoDirection.Input);
        Add(list, "输入3", "电爪到位信号", IoDirection.Input);
        Add(list, "输入4", "电爪使能", IoDirection.Input);
        Add(list, "输入5", "电爪不报警", IoDirection.Input);
        Add(list, "输入6", "真空信号", IoDirection.Input);
        Add(list, "输入7", "点胶上信号", IoDirection.Input);
        Add(list, "输入8", "点胶下信号", IoDirection.Input);
        Add(list, "输入9", "下点胶伸出信号", IoDirection.Input);
        Add(list, "输入10", "下点胶缩回信号", IoDirection.Input);

        return list;

        static void Add(List<IoFunctionConfig> target, string key, string name,
            IoDirection direction = IoDirection.Output)
            => target.Add(new IoFunctionConfig
            {
                Key = key,
                Name = name,
                Direction = direction,
                Note = "待配置卡号/位号"
            });
    }
}
