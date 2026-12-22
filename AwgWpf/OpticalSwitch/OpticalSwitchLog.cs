using System.IO;
using System.Text;

namespace AwgWpf.OpticalSwitch;

/// <summary>光开关现场日志（程序目录 Logs\OpticalSwitch.log）。</summary>
public static class OpticalSwitchLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("OpticalSwitch");

    /// 日志文件完整路径（供界面"打开日志"使用）。
    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "OpticalSwitch.log");

    /// 写一行诊断日志（委托给统一 FileLog）。
    public static void Write(string message) => Log.Info(message);
}
