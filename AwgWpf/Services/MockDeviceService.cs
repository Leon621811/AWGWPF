namespace AwgWpf.Services;

/// <summary>
/// 模拟设备服务：在没有真实硬件的情况下提供可运行的占位实现，
/// 后续替换为 MPC2810 / PCI-9016 / VISA 等真实驱动实现。
/// </summary>
public sealed class MockDeviceService : IDeviceService
{
    /// <summary>模拟设备固定显示名。</summary>
    public string Name => "模拟设备";

    /// <summary>模拟连接状态。</summary>
    public bool IsConnected { get; private set; }

    /// <summary>模拟 400ms 连接耗时（便于验证 UI 的忙碌态），随后总是返回成功。</summary>
    public async Task<bool> ConnectAsync(CancellationToken cancellationToken = default)
    {
        await Task.Delay(400, cancellationToken);
        IsConnected = true;
        return true;
    }

    /// <summary>把模拟连接状态复位为未连接。</summary>
    public Task DisconnectAsync()
    {
        IsConnected = false;
        return Task.CompletedTask;
    }
}
