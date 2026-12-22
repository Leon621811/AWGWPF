namespace AwgWpf.Beam;

/// <summary>
/// BP209 全局持有者：初始化窗口、主界面光束分析页、设备选择窗口共用同一个
/// 服务实例和 Configuration\BeamProfiler.ini。
/// </summary>
public static class BeamProfilerHub
{
    private static readonly BeamProfilerSettingsStore _store = new(BeamProfilerSettingsStore.DefaultPath);
    private static BeamProfilerSettings _settings = _store.Load();
    private static readonly BeamProfilerService _service = new(() => _settings);

    /// 光束分析仪服务单例。
    public static BeamProfilerService Service => _service;

    /// 配置文件路径。
    public static string ConfigPath => _store.Path;

    /// <summary>返回设置副本，避免界面直接改到采集线程正在读的对象。</summary>
    public static BeamProfilerSettings Settings => _settings.Clone();

    /// 配置存储实例。
    public static BeamProfilerSettingsStore Store => _store;

    /// 更新设置并写回配置文件。
    public static void UpdateSettings(BeamProfilerSettings settings)
    {
        var copy = settings.Clone();
        copy.Normalize();
        _settings = copy;
        try
        {
            _store.Save(copy);
        }
        catch
        {
            // 保存失败不阻断本次使用；界面会显示当前设置
        }

        if (_service.IsConnected)
            _ = ApplyToDeviceAsync(copy);
    }

    /// 记住最近连接的设备资源串，供下次自动连接。
    public static void RememberResource(string resource)
    {
        var copy = _settings.Clone();
        copy.Resource = resource ?? "";
        UpdateSettings(copy);
    }

    private static async Task ApplyToDeviceAsync(BeamProfilerSettings settings)
    {
        try
        {
            await _service.ApplySettingsAsync(settings).ConfigureAwait(false);
        }
        catch
        {
            // 设备可能刚好断开；状态由主界面下一次刷新提示
        }
    }
}
