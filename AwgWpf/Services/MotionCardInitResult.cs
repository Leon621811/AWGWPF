namespace AwgWpf.Services;

/// <summary>
/// 运动控制卡初始化结果。
/// </summary>
public sealed class MotionCardInitResult
{
    /// <summary>初始化是否成功。</summary>
    public bool Success { get; init; }

    /// <summary>是否以模拟模式运行（未检测到硬件）。</summary>
    public bool Simulated { get; init; }

    /// <summary>板卡数量。</summary>
    public int BoardCount { get; init; }

    /// <summary>轴数量。</summary>
    public int AxisCount { get; init; }

    /// <summary>驱动库版本。</summary>
    public string LibraryVersion { get; init; } = string.Empty;

    /// <summary>控制卡型号描述（由每卡轴数推断）。</summary>
    public string CardModel { get; init; } = string.Empty;

    /// <summary>控制卡类型代码（get_card_ver 的 type 输出）。</summary>
    public int CardType { get; init; } = -1;

    /// <summary>控制卡固件版本（get_card_ver）。</summary>
    public string FirmwareVersion { get; init; } = string.Empty;

    /// <summary>每张卡的轴数（get_axe）。</summary>
    public int AxesPerCard { get; init; }

    /// <summary>控制卡错误码（get_last_err / get_err），0 表示无错误记录。</summary>
    public uint ErrorCode { get; init; }

    /// <summary>错误码对应的中文说明。</summary>
    public string ErrorText { get; init; } = string.Empty;

    /// <summary>结果说明。</summary>
    public string Message { get; init; } = string.Empty;

    /// <summary>初始化过程日志。</summary>
    public IReadOnlyList<string> Log { get; init; } = Array.Empty<string>();
}
