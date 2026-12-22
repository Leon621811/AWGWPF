namespace AwgWpf.Infrastructure.Logging;

/// <summary>
/// 统一日志接口。固定行为：Logs\&lt;category&gt;.log、时间戳行首、UTF8-BOM、2MB 轮转、per-file 锁。
/// 具体类别通过 <see cref="Log.For"/> 获取，不要自行 new。
/// </summary>
public interface ILog
{
    /// <summary>写一条普通信息（行首仅时间戳）。</summary>
    void Info(string message);

    /// <summary>写一条警告（行首时间戳后带 "! " 前缀）。</summary>
    void Warn(string message);

    /// <summary>
    /// 写一条错误（行首时间戳后带 "!!! " 前缀）；提供 <paramref name="ex"/> 时会追加异常类型与消息。
    /// </summary>
    void Error(string message, Exception? ex = null);
}
