using System.IO;
using System.Text;

namespace AwgWpf.Infrastructure.Logging;

/// <summary>
/// ILog 的单文件实现。行为与现场既有日志一致：
/// Logs\&lt;category&gt;.log、[yyyy-MM-dd HH:mm:ss.fff] 消息 + 换行、UTF8-BOM、
/// 超过 2MB 轮转到 &lt;name&gt;.1（File.Move，与 BeamProfilerLog 一致）、每个文件一把锁。
/// </summary>
internal sealed class FileLog : ILog
{
    // 2MB 轮转阈值：沿用现场 BeamProfilerLog 的经验值。
    private const long MaxFileBytes = 2 * 1024 * 1024;
    // 复用同一个 BOM 编码对象，避免每条日志都 new 一个 UTF8Encoding（原实现每次都新建）。
    private static readonly Encoding Utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    // 每实例（每类别）一把锁：回零线程/UI 线程/急停流程可能同时写同一文件，
    // 无锁时 AppendAllText 会交错或抛 IOException（被 catch 吞掉后直接丢日志）。
    private readonly object _gate = new();
    private readonly string _path;

    /// <summary>内部构造，仅由 <see cref="Log.For"/> 调用。</summary>
    /// <param name="category">日志类别名（不含 .log 后缀）。</param>
    internal FileLog(string category)
    {
        if (string.IsNullOrWhiteSpace(category))
            throw new ArgumentException("日志类别不能为空", nameof(category));

        _path = Path.Combine(AppContext.BaseDirectory, "Logs", category + ".log");
    }

    /// <summary>写普通信息。</summary>
    public void Info(string message) => Write(message);

    /// <summary>写警告（"! " 前缀）。</summary>
    public void Warn(string message) => Write("! " + message);

    /// <summary>写错误（"!!! " 前缀，可带异常）。</summary>
    public void Error(string message, Exception? ex = null)
        => Write(ex is null ? "!!! " + message : $"!!! {message}：{ex.GetType().Name} - {ex.Message}");

    /// <summary>
    /// 加锁写文件：先按需轮转，再追加一行。所有异常都被吞掉——记日志失败绝不能影响主流程。
    /// </summary>
    private void Write(string message)
    {
        try
        {
            lock (_gate)
            {
                var dir = Path.GetDirectoryName(_path);
                if (!string.IsNullOrEmpty(dir))
                    Directory.CreateDirectory(dir);

                // 轮转只保留一份 .1（overwrite），与 BeamProfilerLog 的历史行为一致。
                var file = new FileInfo(_path);
                if (file.Exists && file.Length > MaxFileBytes)
                    File.Move(_path, _path + ".1", overwrite: true);

                File.AppendAllText(_path,
                    $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}{Environment.NewLine}",
                    Utf8Bom);
            }
        }
        catch
        {
            // 记日志失败不影响主流程（与既有各 XxxLog 的约定一致）
        }
    }
}
