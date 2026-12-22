namespace AwgWpf.Beam;

/// <summary>BP209 现场诊断日志（程序目录 Logs\BeamProfiler.log）。</summary>
internal static class BeamProfilerLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("BeamProfiler");

    /// 日志文件完整路径（供界面"打开日志"使用）。
    public static string LogPath
        => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "BeamProfiler.log");

    /// 写一行诊断日志（委托给统一 FileLog）。
    public static void Write(string message) => Log.Info(message);
}
