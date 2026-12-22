namespace AwgWpf.OpticalSwitch;

/// <summary>光开关全局持有者：初始化窗口、主界面设置窗口和快捷键共用同一串口服务。</summary>
public static class OpticalSwitchHub
{
    private static readonly OpticalSwitchSettingsStore Store = new();

    /// 当前光开关设置。
    public static OpticalSwitchSettings Settings { get; private set; } = Load();

    /// 光开关服务单例。
    public static OpticalSwitchService Service { get; } = new();

    /// 配置文件路径。
    public static string ConfigPath => Store.Path;

    private static OpticalSwitchSettings Load()
    {
        try
        {
            return new OpticalSwitchSettingsStore().Load();
        }
        catch
        {
            var fallback = new OpticalSwitchSettings();
            fallback.Normalize();
            return fallback;
        }
    }

    /// 更新设置并写回配置文件。
    public static void UpdateSettings(OpticalSwitchSettings settings)
    {
        settings.Normalize();
        Settings = settings;
        Store.Save(settings);
    }

    /// 把当前设置持久化到配置文件。
    public static void Save()
    {
        Settings.Normalize();
        Store.Save(Settings);
    }
}
