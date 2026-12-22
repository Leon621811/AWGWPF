using System.IO;
using System.Reflection;

namespace AwgWpf;

/// <summary>
/// 程序版本信息：现场排查“这台机器跑的是不是最新版”用。
/// 取可执行文件/程序集的生成时间当作版本号，启动时写进日志。
/// </summary>
public static class AppInfo
{
    /// <summary>例如 "2026-12-02 09:31（x86）"。</summary>
    public static string Version
    {
        get
        {
            try
            {
                var path = Assembly.GetEntryAssembly()?.Location;
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                    path = typeof(AppInfo).Assembly.Location;

                if (!string.IsNullOrEmpty(path) && File.Exists(path))
                {
                    var stamp = File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm");
                    var arch = Environment.Is64BitProcess ? "x64" : "x86";
                    return $"{stamp}（{arch}）";
                }
            }
            catch
            {
                // 取不到就返回 unknown
            }

            return "unknown";
        }
    }

    /// <summary>启动横幅（写进日志）。</summary>
    public static string Banner => $"=== AwgSystem 启动：构建 {Version}，程序目录 {AppContext.BaseDirectory} ===";
}