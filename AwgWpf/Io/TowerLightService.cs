using AwgWpf.Motion;

namespace AwgWpf.Io;

/// <summary>三色灯状态：红=报警、黄=待机、绿=加工/运行（乐创手册 6.2 的官方定义）。</summary>
public enum TowerLightState
{
    Off = 0,
    Standby = 1,
    Running = 2,
    Alarm = 3
}

/// <summary>
/// 三色灯 + 蜂鸣器控制：按 IO 功能表里固定的 Key（灯-红 / 灯-黄 / 灯-绿 / 灯-蜂鸣）找到输出点，
/// 每次状态切换把所有灯和蜂鸣器一起刷新（亮对应颜色，其余熄灭；报警/急停时蜂鸣器随红灯响）。
/// </summary>
public sealed class TowerLightService
{
    private readonly IIoService _io;
    private readonly Func<IReadOnlyList<IoFunctionConfig>> _configProvider;

    /// 构造三色灯服务：io 为实际 IO 服务，configProvider 提供最新的 IO 功能配置。
    public TowerLightService(IIoService io, Func<IReadOnlyList<IoFunctionConfig>> configProvider)
    {
        _io = io;
        _configProvider = configProvider;
    }

    /// 最近一次设置的三色灯状态。
    public TowerLightState LastState { get; private set; } = TowerLightState.Off;

    /// 把灯状态翻译成中文描述。
    public static string Describe(TowerLightState state) => state switch
    {
        TowerLightState.Standby => "黄灯（待机）",
        TowerLightState.Running => "绿灯（运行）",
        TowerLightState.Alarm => "红灯（报警）",
        _ => "三色灯关闭"
    };

    /// <summary>切换三色灯/蜂鸣器状态；未配置任何灯和蜂鸣器时返回失败，不写输出。</summary>
    public async Task<IoResult> SetStateAsync(TowerLightState state)
    {
        var configs = _configProvider();
        var red = Find(configs, "灯-红", "红灯");
        var yellow = Find(configs, "灯-黄", "黄灯");
        var green = Find(configs, "灯-绿", "绿灯");
        var buzzer = FindBuzzer(configs);

        if (!IsConfigured(red) && !IsConfigured(yellow) && !IsConfigured(green) && !IsConfigured(buzzer))
            return IoResult.Fail("三色灯/蜂鸣器未配置：请在「IO 设置 → IO 功能配置」里给红灯/黄灯/绿灯/蜂鸣器设置卡号/位号");

        if (!_io.IsReady)
            return IoResult.Fail("运动控制卡未就绪，无法控制三色灯");

        var errors = new List<string>();
        await ApplyAsync(red, state == TowerLightState.Alarm, errors);
        await ApplyAsync(yellow, state == TowerLightState.Standby, errors);
        await ApplyAsync(green, state == TowerLightState.Running, errors);

        // 蜂鸣器：报警/急停时与红灯同步（主界面按红灯闪烁节奏调用 Off/Alarm，所以是“闪一下、响一下”）；
        // 待机/运行/关闭时一律停响。
        await ApplyAsync(buzzer, state == TowerLightState.Alarm, errors);

        LastState = state;

        var message = $"三色灯：{Describe(state)}";
        if (IsConfigured(buzzer) && state == TowerLightState.Alarm)
            message += " + 蜂鸣器";
        return errors.Count == 0
            ? IoResult.Ok(message)
            : IoResult.Fail(message + "；" + string.Join("；", errors));
    }

    private async Task ApplyAsync(IoFunctionConfig? config, bool on, List<string> errors)
    {
        if (!IsConfigured(config))
            return;

        // 有效电平：低电平有效 → on 时写低（IIoService 的 on 就是“低/导通”）；高有效则取反
        var effective = config!.ActiveLow ? on : !on;
        var result = await _io.SetOutputAsync(config.Channel, effective);
        if (!result.Success)
            errors.Add($"{config.Name}：{result.Message}");
    }

    private static bool IsConfigured(IoFunctionConfig? config) => config is { IsConfigured: true };

    /// <summary>
    /// 查找功能行：优先用已配置卡号/位号的固定 Key，其次用“功能名包含”匹配已配置的行
    /// （兼容现场手工新建的“红灯/蜂鸣器”等功能行），最后才回退到未配置的默认行。
    /// </summary>
    private static IoFunctionConfig? Find(IReadOnlyList<IoFunctionConfig> configs, string key, params string[] names)
    {
        var byKey = configs.Where(c => string.Equals(c.Key, key, StringComparison.Ordinal)).ToList();
        var configuredKey = byKey.FirstOrDefault(c => c.IsConfigured);
        if (configuredKey is not null)
            return configuredKey;

        var byName = configs
            .Where(c => c.IsOutput && names.Any(n => c.Name.Contains(n, StringComparison.OrdinalIgnoreCase)))
            .ToList();
        var configuredName = byName.FirstOrDefault(c => c.IsConfigured);
        if (configuredName is not null)
            return configuredName;

        return byKey.FirstOrDefault() ?? byName.FirstOrDefault();
    }

    private static IoFunctionConfig? FindBuzzer(IReadOnlyList<IoFunctionConfig> configs)
    {
        var exact = configs.FirstOrDefault(c => c.IsConfigured
            && string.Equals(c.Key, IoDefaults.Buzzer.Key, StringComparison.Ordinal));
        if (exact is not null)
            return exact;

        var byName = configs.FirstOrDefault(c => c.IsOutput && c.IsConfigured && IoDefaults.IsBuzzerName(c.Name));
        if (byName is not null)
            return byName;

        return configs.FirstOrDefault(c => string.Equals(c.Key, IoDefaults.Buzzer.Key, StringComparison.Ordinal))
               ?? configs.FirstOrDefault(c => c.IsOutput && IoDefaults.IsBuzzerName(c.Name));
    }
}

/// <summary>
/// IO 全局持有者：IO 设置窗口、三色灯、后续流程共用同一个 IIoService 和 IO.ini。
/// </summary>
public static class IoHub
{
    private static readonly MotionIoService _service = new(() => MotionHub.Ready);
    private static readonly IoConfigStore _store = new(IoConfigStore.DefaultPath);
    private static readonly TowerLightService _towerLight = new(_service, () => _store.Load());

    /// 当前 IO 服务实例。
    public static IIoService Service => _service;

    /// IO 配置存储实例。
    public static IoConfigStore Store => _store;

    /// 三色灯服务实例。
    public static TowerLightService TowerLight => _towerLight;

    /// <summary>
    /// 按功能名操作输出（流程用）：**打开前会检查逻辑限位**，关闭不检查（便于随时退回安全状态）。
    /// </summary>
    public static async Task<IoResult> SetFunctionAsync(string functionName, bool on)
    {
        var config = _store.Load().FirstOrDefault(f =>
            f.IsOutput &&
            (string.Equals(f.Name, functionName, StringComparison.OrdinalIgnoreCase)
             || string.Equals(f.Key, functionName, StringComparison.OrdinalIgnoreCase)));

        if (config is null)
            return IoResult.Fail($"未找到输出功能「{functionName}」（请到 IO 设置里配置）");
        if (!config.IsConfigured)
            return IoResult.Fail($"输出功能「{config.Name}」未配置卡号/位号");

        if (on)
        {
            var interlock = await Motor.AxisInterlockGuard.CheckIoOutputAsync(config.Name);
            if (!interlock.Allowed)
                return IoResult.Fail(interlock.Reason);
        }

        // IIoService 的 on = 输出低电平（导通）；高电平有效的点要取反
        var effective = config.ActiveLow ? on : !on;
        return await _service.SetOutputAsync(config.Channel, effective);
    }
}
