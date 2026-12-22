using System.IO;
using System.Text;

namespace AwgWpf.Uv;

/// <summary>UV 机现场日志（Logs\UvMachine.log）。</summary>
public static class UvMachineLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("UvMachine");

    /// 日志文件完整路径（供界面"打开日志"使用）。
    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "UvMachine.log");

    /// 写一行诊断日志（委托给统一 FileLog）。
    public static void Write(string message) => Log.Info(message);
}
