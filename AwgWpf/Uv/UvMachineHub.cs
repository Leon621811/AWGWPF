namespace AwgWpf.Uv;

/// <summary>UV 机全局持有者：初始化窗口、主界面设置窗口共用同一串口服务。</summary>
public static class UvMachineHub
{
    private static readonly UvMachineSettingsStore Store = new();

    /// 当前 UV 机设置。
    public static UvMachineSettings Settings { get; private set; } = Load();

    /// UV 机服务单例。
    public static UvMachineService Service { get; } = new();

    /// 配置文件路径。
    public static string ConfigPath => Store.Path;

    private static UvMachineSettings Load()
    {
        try
        {
            return new UvMachineSettingsStore().Load();
        }
        catch
        {
            var fallback = new UvMachineSettings();
            fallback.Normalize();
            return fallback;
        }
    }

    /// 更新设置并写回配置文件。
    public static void UpdateSettings(UvMachineSettings settings)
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
