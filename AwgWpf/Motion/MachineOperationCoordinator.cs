namespace AwgWpf.Motion;

/// 全局操作类型：区分占用机构的是自动流程、回零还是其他操作。
public enum MachineOperationKind
{
    Automation,
    Homing,
    Manual,
    Configuration
}

/// 全局操作状态：是否忙碌、占用者名称、操作类型。
public sealed record MachineOperationStatus(bool Busy, string Owner, MachineOperationKind Kind)
{
    /// 空闲状态单例（Busy=false）。
    public static MachineOperationStatus Idle { get; } = new(false, "", MachineOperationKind.Automation);
}

/// <summary>
/// 进程级设备操作租约：同一时刻只允许一个顶层流程拥有机构。
/// 使用 AsyncLocal 允许同一流程内部嵌套调用（例如流程调用压胶/扫光），
/// 同时阻止其他窗口的手动点动、回零或第二条流程插入。
/// </summary>
public sealed class MachineOperationLease : IDisposable
{
    private readonly Guid _id;
    private readonly bool _root;
    private int _disposed;

    /// 构造操作租约（内部使用）。
    internal MachineOperationLease(string owner, MachineOperationKind kind, Guid id, bool root)
    {
        Owner = owner;
        Kind = kind;
        _id = id;
        _root = root;
    }

    /// 该租约的占用者名称（用于提示谁在占用设备）。
    public string Owner { get; }

    /// 该租约的操作类型（自动化流程/回零/手动等）。
    public MachineOperationKind Kind { get; }

    internal Guid Id => _id;

    /// 释放租约，允许下一个顶层操作进入。
    public void Dispose()
    {
        if (!_root || Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        MachineOperationCoordinator.Release(_id);
    }
}

/// 全局操作租约协调器：同一时刻只允许一个顶层流程/回零占用机构，手动点动在自动流程期间被拒绝。
public static class MachineOperationCoordinator
{
    private static readonly object Gate = new();
    private static readonly AsyncLocal<Guid?> AmbientLease = new();
    private static MachineOperationLease? _active;

    /// 操作状态变化时触发（UI 据此禁用/启用按钮）。
    public static event Action? Changed;

    /// 当前操作状态。
    public static MachineOperationStatus Status
    {
        get
        {
            lock (Gate)
                return _active is null
                    ? MachineOperationStatus.Idle
                    : new MachineOperationStatus(true, _active.Owner, _active.Kind);
        }
    }

    /// 当前是否有顶层操作占用机构。
    public static bool IsBusy => Status.Busy;

    /// <summary>当前异步调用链是否已持有有效的顶层租约。</summary>
    public static bool HasLease => AmbientLease.Value is { } id && IsActive(id);

    /// <summary>普通运动指令是否允许下发。没有自动流程占用时允许手动操作。</summary>
    public static bool IsMotionAllowed(out string reason)
    {
        lock (Gate)
        {
            if (_active is null || AmbientLease.Value == _active.Id)
            {
                reason = "";
                return true;
            }

            reason = $"设备正在执行「{_active.Owner}」，请先停止或等待结束";
            return false;
        }
    }

    /// 尝试获取顶层操作租约；被占用时返回 false 并说明原因。
    public static bool TryAcquire(
        string owner,
        MachineOperationKind kind,
        out MachineOperationLease? lease,
        out string error)
    {
        lock (Gate)
        {
            if (_active is not null)
            {
                if (AmbientLease.Value == _active.Id)
                {
                    lease = new MachineOperationLease(owner, kind, _active.Id, root: false);
                    error = "";
                    return true;
                }

                lease = null;
                error = $"设备正在执行「{_active.Owner}」，请先停止或等待结束";
                return false;
            }

            var id = Guid.NewGuid();
            _active = new MachineOperationLease(owner, kind, id, root: true);
            AmbientLease.Value = id;
            lease = _active;
            error = "";
        }

        Changed?.Invoke();
        return true;
    }

    /// 按租约 ID 释放租约（内部使用）。
    internal static void Release(Guid id)
    {
        var released = false;
        lock (Gate)
        {
            if (_active is not null && _active.Id == id)
            {
                _active = null;
                AmbientLease.Value = null;
                released = true;
            }
        }

        if (released)
            Changed?.Invoke();
    }

    private static bool IsActive(Guid id)
    {
        lock (Gate)
            return _active is not null && _active.Id == id;
    }
}
