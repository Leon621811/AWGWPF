using System.IO;

namespace AwgWpf.Infrastructure.Storage;

/// <summary>
/// 运行期数据与只读模板路径。发布目录里的 Templates 不会被运行期改写，
/// 机台参数统一落在 Data\Configuration（或用 AWG_CONFIG_DIR 指定独立机台目录）。
/// 老版本在程序目录 Configuration 下的参数会在首次运行时自动迁移，且不覆盖已存在文件。
/// </summary>
public static class AppPaths
{
    private static readonly object Gate = new();
    private static bool _initialized;
    private static string _configurationDirectory = "";

    /// <summary>程序根目录（exe 所在目录）。所有相对路径的基准。</summary>
    public static string BaseDirectory => AppContext.BaseDirectory;

    /// <summary>只读模板目录：随程序发布，运行期绝不改写，仅用于首次运行时拷贝缺省 ini。</summary>
    public static string TemplatesConfigurationDirectory
        => Path.Combine(BaseDirectory, "Templates", "Configuration");

    /// <summary>旧版配置目录：老程序把参数直接放在 exe 旁的 Configuration\ 下，首次运行时从此处迁移。</summary>
    public static string LegacyConfigurationDirectory
        => Path.Combine(BaseDirectory, "Configuration");

    /// <summary>日志目录：各类 XxxLog / MotorSafety.log 的落盘位置。</summary>
    public static string LogsDirectory => Path.Combine(BaseDirectory, "Logs");

    /// <summary>
    /// 实际生效的运行配置目录。首次访问时惰性初始化：优先 AWG_CONFIG_DIR → Data\Configuration →
    /// LocalAppData\AwgSystem\Configuration（程序目录不可写时的兜底）。
    /// </summary>
    public static string ConfigurationDirectory
    {
        get
        {
            EnsureConfigurationInitialized();
            return _configurationDirectory;
        }
    }

    /// <summary>拼出运行配置目录下某个 ini 的完整路径（会触发目录惰性初始化）。</summary>
    /// <param name="fileName">ini 文件名，如 "Motor.ini"。</param>
    public static string ConfigPath(string fileName) => Path.Combine(ConfigurationDirectory, fileName);

    /// <summary>
    /// 确保配置目录已初始化（双重检查锁，线程安全且只迁移一次）。
    /// 显式 AWG_CONFIG_DIR 是完全隔离的机台目录，不从模板/旧目录拷贝；自动目录才会补迁移。
    /// </summary>
    public static void EnsureConfigurationInitialized()
    {
        if (_initialized)
            return;

        lock (Gate)
        {
            if (_initialized)
                return;

            var configuredRoot = Environment.GetEnvironmentVariable("AWG_CONFIG_DIR");
            string target;
            var useTemplates = true;

            if (!string.IsNullOrWhiteSpace(configuredRoot))
            {
                target = Path.GetFullPath(configuredRoot.Trim());
                useTemplates = false;
                Directory.CreateDirectory(target);
            }
            else
            {
                target = Path.Combine(BaseDirectory, "Data", "Configuration");
                try
                {
                    Directory.CreateDirectory(target);
                }
                catch (UnauthorizedAccessException)
                {
                    target = Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                        "AwgSystem", "Configuration");
                    Directory.CreateDirectory(target);
                }
            }

            // 自动目录：旧版现场参数优先迁移，模板只补缺；显式 AWG_CONFIG_DIR 是完全隔离的机台目录。
            if (useTemplates)
            {
                CopyMissingIniFiles(LegacyConfigurationDirectory, target);
                CopyMissingIniFiles(TemplatesConfigurationDirectory, target);
            }

            _configurationDirectory = target;
            _initialized = true;
        }
    }

    /// <summary>
    /// 从源目录拷贝缺失的 ini 到目标目录，绝不覆盖已存在文件——现场改过的参数优先于模板/旧版本。
    /// 拷贝失败（并发/权限）只忽略，让程序继续启动，读取端会按缺省值处理。
    /// </summary>
    private static void CopyMissingIniFiles(string sourceDirectory, string targetDirectory)
    {
        if (!Directory.Exists(sourceDirectory))
            return;

        foreach (var source in Directory.EnumerateFiles(sourceDirectory, "*.ini", SearchOption.TopDirectoryOnly))
        {
            var target = Path.Combine(targetDirectory, Path.GetFileName(source));
            if (File.Exists(target))
                continue;

            try
            {
                File.Copy(source, target, overwrite: false);
            }
            catch (IOException)
            {
                // 并发创建/权限问题不应阻止程序启动，后续读取会按缺省值处理。
            }
            catch (UnauthorizedAccessException)
            {
                // 同上。
            }
        }
    }
}
