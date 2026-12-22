namespace AwgWpf.Motion;

/// <summary>
/// 乐创厂商库不是线程安全库。运动、IO、模拟量读取以及诊断读统一经过这一把进程级信号量。
/// 急停专用通道保留为独立的高优先级 best-effort 停轴入口。
/// </summary>
internal static class NativeCardGate
{
    /// 保护所有原生调用的信号量（初始计数 1）。
    internal static readonly SemaphoreSlim Semaphore = new(1, 1);

    /// 在信号量保护下同步执行原生调用，超时返回默认值或抛异常。
    public static T RunSync<T>(Func<T> body, int timeoutMs = 5000)
    {
        if (!Semaphore.Wait(timeoutMs))
            throw new TimeoutException($"等待运动控制卡访问通道超时（{timeoutMs} ms）");

        try
        {
            return body();
        }
        finally
        {
            Semaphore.Release();
        }
    }

    /// RunSync<T> 的无返回值版本。
    public static void RunSync(Action body, int timeoutMs = 5000)
        => RunSync(() =>
        {
            body();
            return true;
        }, timeoutMs);

    /// 在信号量保护下异步执行原生调用（不阻塞 UI 线程）。
    public static Task<T> RunAsync<T>(Func<T> body, CancellationToken ct = default, int timeoutMs = 5000)
        => Task.Run(() =>
        {
            if (!Semaphore.Wait(timeoutMs, ct))
                throw new TimeoutException($"等待运动控制卡访问通道超时（{timeoutMs} ms）");

            try
            {
                return body();
            }
            finally
            {
                Semaphore.Release();
            }
        }, ct);
}
