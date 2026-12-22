using System.Collections.Generic;

namespace AwgWpf.Infrastructure.Logging;

/// <summary>
/// 日志入口：Log.For("PressureLoop") 返回该类别的单例 ILog。
/// category 直接沿用现场既有的日志文件名（不含 .log 后缀），保证收敛后文件名不变。
/// </summary>
public static class Log
{
    // 类别名大小写不敏感，避免 "PressureLoop" / "pressureloop" 生成两个文件。
    private static readonly Dictionary<string, ILog> Cache = new(StringComparer.OrdinalIgnoreCase);
    // 保护 Cache 的并发访问：多个 Runner 线程首次取日志时可能同时进入。
    private static readonly object Gate = new();

    /// <summary>
    /// 取（或首次创建）指定类别的日志单例。
    /// <para>每个类别只创建一个 FileLog，因此同一文件的写入锁也是共享的，并发安全。</para>
    /// </summary>
    /// <param name="category">日志类别名，等于现场日志文件名去掉 .log 后缀。</param>
    public static ILog For(string category)
    {
        lock (Gate)
        {
            if (!Cache.TryGetValue(category, out var log))
            {
                log = new FileLog(category);
                Cache[category] = log;
            }
            return log;
        }
    }

    /// <summary>程序退出时调用（当前实现无后台队列，仅保留接口供后续扩展）。</summary>
    public static void Shutdown()
    {
        lock (Gate)
            Cache.Clear();
    }
}
