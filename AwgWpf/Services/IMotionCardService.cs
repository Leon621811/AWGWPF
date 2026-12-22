namespace AwgWpf.Services;

/// <summary>
/// 运动控制卡服务抽象。
/// </summary>
public interface IMotionCardService
{
    /// <summary>设备显示名称。</summary>
    string DisplayName { get; }

    /// <summary>是否初始化成功、可直接驱动轴运动。</summary>
    bool IsReady { get; }

    /// <summary>最近一次初始化结果（含板卡型号、轴数、错误码与过程日志）；未初始化时为 null。</summary>
    MotionCardInitResult? Result { get; }

    /// <summary>执行初始化。</summary>
    Task<MotionCardInitResult> InitializeAsync(CancellationToken cancellationToken = default);

    /// <summary>释放/关闭板卡。</summary>
    Task ShutdownAsync();
}
