using AwgWpf.Motor;

namespace AwgWpf.Motion;

/// <summary>
/// 全局运动服务持有者（最小改动接入）：初始化界面完成卡初始化后设置 Ready，
/// 并加载 Motor.ini 轴配置。轴控 ViewModel 通过它下发真实运动指令。
/// </summary>
public static class MotionHub
{
    private static readonly AxisMotionService _service = new(() => Ready);

    /// 全局唯一的轴运动服务实例。
    public static AxisMotionService Service => _service;

    // volatile：急停由 UI 线程写入、运动/回零线程高频轮询读取，
    // 必须保证跨线程立即可见，否则可能漏判急停（尤其长时间运行的回零循环）。
    private static volatile bool _ready;
    private static volatile bool _cardReady;
    private static volatile bool _isEmergencyStop;

    /// 轴配置是否已加载完成、可执行运动。
    public static bool Ready { get => _ready; private set => _ready = value; }

    /// <summary>控制卡本身是否初始化成功；与配置是否通过校验分开保存。</summary>
    public static bool CardReady { get => _cardReady; private set => _cardReady = value; }

    /// <summary>软件急停是否生效：生效时拒绝所有点动/回零/定位，直到「急停复位」。</summary>
    public static bool IsEmergencyStop { get => _isEmergencyStop; private set => _isEmergencyStop = value; }

    public static void SetEmergencyStop(bool active) => _isEmergencyStop = active;

    /// 最近一次初始化/运动的错误说明。
    public static string LastError { get; private set; } = "";

    /// 当前轴列表（透传自 Service）。
    public static IReadOnlyList<AxisConfig> Axes => _service.Axes;

    /// <summary>轴配置重新载入完成后触发（例如马达设置保存），主界面据此重建电动控制区。</summary>
    public static event Action? AxesChanged;

    /// <summary>由初始化流程调用：标记卡是否就绪并载入轴配置。</summary>
    public static void Initialize(bool cardReady)
    {
        CardReady = cardReady;
        Ready = false;
        LastError = "";
        try
        {
            var path = MotorConfigStore.DefaultPath;
            var axes = new MotorConfigStore(path).Load();
            _service.LoadAxes(axes);
            var report = MotorConfigValidator.Validate(axes);
            if (axes.Count == 0)
                LastError = "未读取到轴配置";
            else if (report.HasError)
                LastError = "轴配置存在错误：" + string.Join("；", report.Errors);

            Ready = cardReady && axes.Count > 0 && !report.HasError;

            // 启动时把「显示名 → 段名 → 通道」打出来，现场一眼能核对有没有把轴配错（例如 输入Z 和 输入θZ 通道对调）
            try
            {
                var mapping = string.Join("，", axes.Select(a => $"{a.DisplayName}({a.Key})=#{a.Channel}"));
                MotorSafetyHub.WriteLog($"[初始化] 已载入轴配置 {path}（{axes.Count} 轴）：{mapping}");

                var stray = System.IO.Path.Combine(AppContext.BaseDirectory, "Motor.ini");
                if (System.IO.File.Exists(stray))
                    MotorSafetyHub.WriteLog($"[初始化] 注意：程序根目录还有一个 Motor.ini，但程序实际只读 {path}；根目录那个不会生效，请勿放错位置");

                foreach (var warning in report.Warnings)
                    MotorSafetyHub.WriteLog("[初始化][警告] " + warning);
                foreach (var error in report.Errors)
                    MotorSafetyHub.WriteLog("!!! [初始化][错误] " + error);

                // 名称和型号明显矛盾的，直接告警（例如「输入Z」配成旋转型号、或「输入θZ」配成直线型号）
                foreach (var a in axes)
                {
                    var nameIsRotary = a.DisplayName.Contains("θ");
                    if (nameIsRotary != (a.Kind == Motor.AxisKind.Rotary))
                    {
                        MotorSafetyHub.WriteLog($"[初始化] ！警告：轴「{a.DisplayName}」类型是 {a.Kind}，" +
                                                $"但名字{(nameIsRotary ? "带 θ" : "不带 θ")}，型号 {a.Model}；请核对 Motor.ini 的通道设置/显示名/型号是否配错");
                    }
                }
            }
            catch
            {
                // 日志失败不影响初始化
            }
        }
        catch (Exception ex)
        {
            Ready = false;
            LastError = $"{ex.GetType().Name}: {ex.Message}";
        }
        finally
        {
            AxesChanged?.Invoke();
        }
    }

    /// <summary>按轴 Key 取配置（界面显示用）。</summary>
    public static AxisConfig? Get(string key) => _service.Get(key);

    /// 按物理通道号取轴配置。
    public static AxisConfig? AxisAt(int channel) => _service.AxisAt(channel);
}
