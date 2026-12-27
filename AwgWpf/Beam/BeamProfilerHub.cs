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

    /// 更新设置、持久化，并等待已连接设备完成参数下发。
    public static async Task UpdateSettingsAsync(BeamProfilerSettings settings)
    {
        var copy = settings.Clone();
        copy.Normalize();
        _store.Save(copy);
        _settings = copy;
        if (_service.IsConnected)
            await _service.ApplySettingsAsync(copy).ConfigureAwait(false);
    }

    /// 记住最近连接的设备资源串，供下次自动连接。
    public static void RememberResource(string resource)
    {
        var copy = _settings.Clone();
        copy.Resource = resource ?? "";
        copy.Normalize();
        _settings = copy;
        try
        {
            _store.Save(copy);
        }
        catch (Exception ex)
        {
            BeamProfilerLog.Write($"保存最近连接的 BP209 资源失败：{ex.GetType().Name} - {ex.Message}");
        }
    }
}
