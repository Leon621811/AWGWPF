namespace AwgWpf.Services;

/// <summary>
/// 乐创 P1 系列运动控制卡错误码翻译表。
/// 数据来源：《编程手册-P1系列运动控制卡V1.3》14.4.3.1 get_err 一节。
/// </summary>
public static class MotionCardErrorCodes
{
    private static readonly Dictionary<uint, string> Table = new()
    {
        // ---- 初始化错误 ----
        [0x00000004] = "初始化顺序错误：未调用 auto_set()",
        [0x00000006] = "与底层通信失败：未安装驱动，或驱动未正确加载",
        [0x00000007] = "检测不到板卡：请检查板卡是否插好、供电是否正常",
        [0x00000008] = "板卡上检测不到轴",
        [0x00000009] = "未进行初始化，或初始化未成功",
        [0x0000000a] = "检测到的板卡数目超过允许的卡数（P1 系列默认最多 5 卡共用）",
        [0x0000000b] = "板卡上的轴数超过该型号设计轴数（MPC1400/3400 每卡 4 轴；MPC1800/3800 每卡 8 轴）",
        [0x0000000c] = "错误的板卡 ID 号",
        [0x00000012] = "驱动程序版本错误",
        [0x00000013] = "板卡类型出错",
        [0x00000019] = "加载配置出错",

        // ---- API 参数错误 ----
        [0x02000019] = "参数设置错误",
        [0x0200001e] = "指令冲突，或该功能不被当前板卡支持",
    };

    /// <summary>把错误码翻译成中文说明；未收录的返回带原始码的提示。</summary>
    public static string Describe(uint code)
        => Table.TryGetValue(code, out var text)
            ? text
            : $"未收录的错误码 0x{code:X8}（请对照手册 14.4.3.1）";

    /// <summary>带错误码前缀的完整描述，便于直接写日志。</summary>
    public static string DescribeWithCode(uint code)
        => $"0x{code:X8} — {Describe(code)}";
}
