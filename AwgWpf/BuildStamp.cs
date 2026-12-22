using System.Globalization;
using System.IO;
using System.Reflection;

namespace AwgWpf;

/// <summary>
/// 程序构建时间（写进窗口标题区，用来确认现场跑的是不是最新编译的版本）。
/// 取程序集文件（AwgSystem.dll）的写入时间——每次 build 都会更新。
/// </summary>
public static class BuildStamp
{
    // 构建时间只算一次并缓存：窗口标题会反复取，避免每次都读磁盘。
    private static string? _cached;

    /// <summary>返回窗口标题用的构建标记（如 "构建：2026-12-20 18:30"）。</summary>
    /// <returns>构建时间字符串；读不到文件时回退到程序集版本号，异常时返回"构建：未知"。</returns>
    public static string Describe()
    {
        if (_cached is not null)
            return _cached;

        try
        {
            var path = Assembly.GetExecutingAssembly().Location;
            if (string.IsNullOrEmpty(path))
                path = System.IO.Path.Combine(AppContext.BaseDirectory, "AwgSystem.dll");

            _cached = File.Exists(path)
                ? $"构建：{File.GetLastWriteTime(path).ToString("yyyy-MM-dd HH:mm", CultureInfo.CurrentCulture)}"
                : $"构建：{Assembly.GetExecutingAssembly().GetName().Version}";
        }
        catch
        {
            _cached = "构建：未知";
        }

        return _cached;
    }
}
