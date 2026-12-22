namespace AwgWpf.Services;

/// <summary>
/// 设备服务抽象。后续将分别实现运动控制卡、光功率计、相机、IO 等具体设备。
/// </summary>
public interface IDeviceService
{
    /// <summary>设备显示名称（用于日志与界面）。</summary>
    string Name { get; }

    /// <summary>当前是否已连接。</summary>
    bool IsConnected { get; }

    /// <summary>
    /// 异步连接设备。
    /// <returns>连接是否成功。</returns>
    /// <param name="cancellationToken">取消令牌，取消时应尽快中止连接。</param>
    /// </summary>
    Task<bool> ConnectAsync(CancellationToken cancellationToken = default);

    /// <summary>断开连接并释放该设备的资源。</summary>
    Task DisconnectAsync();
}
