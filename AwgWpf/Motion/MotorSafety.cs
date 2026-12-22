using System.IO;
using System.Text;

namespace AwgWpf.Motion;

/// <summary>一根要抬起的 Z 轴：轴名（系统显示名）+ 顶到哪一侧限位。</summary>
public sealed class ZLiftAxisSetting
{
    /// <summary>系统配置的轴显示名（输入Z / 输出Z …）。</summary>
    public string AxisName { get; set; } = "";

    /// <summary>+1 = 顶到正限位；-1 = 顶到负限位。</summary>
    public int Direction { get; set; } = 1;

    /// <summary>是否启用这根轴。</summary>
    public bool Enabled { get; set; } = true;

    public string DirectionText => Direction >= 0 ? "正限位" : "负限位";

    public string Describe() => $"{AxisName}→{(Enabled ? DirectionText : "停用")}";

    public ZLiftAxisSetting Clone() => new() { AxisName = AxisName, Direction = Direction, Enabled = Enabled };

    public static ZLiftAxisSetting Create(string name, int direction = 1) => new() { AxisName = name, Direction = direction };
}

/// <summary>
/// 马达安全设置：**移动到指定的耦合位置之前，先把指定的 Z 轴顶到限位**
/// （每根轴单独设正/负限位方向；可以按位置名单控制哪些位置需要）。
/// </summary>
public sealed class MotorSafetyConfig
{
    /// <summary>启用 Z 轴抬升。</summary>
    public bool ZLiftEnabled { get; set; } = true;

    /// <summary>
    /// 作用范围：
    ///   0 = 所有耦合位置；
    ///   1 = 只在下面列出的位置；
    ///   2 = 除了下面列出的位置（默认：排除光斑仪耦合位这类不需要的位置）。
    /// </summary>
    public int PositionScope { get; set; } = 2;

    /// <summary>位置名单（分号/逗号分隔，按位置名匹配）。</summary>
    public string PositionsText { get; set; } = "光斑仪耦合位";

    /// <summary>要抬升的 Z 轴清单（每根轴单独设方向）。</summary>
    public List<ZLiftAxisSetting> LiftAxes { get; set; } = new()
    {
        ZLiftAxisSetting.Create("输入Z", 1),
        ZLiftAxisSetting.Create("输出Z", 1)
    };

    /// <summary>抬升速度（pps）；0 = 用轴默认点动速度。</summary>
    public double LiftSpeedPps { get; set; } = 3000;

    /// <summary>点动到限位的最长等待（ms）：超时没触发就报错，不会无限顶。</summary>
    public int LiftTimeoutMs { get; set; } = 15000;

    /// <summary>
    /// （兼容保留）耦合位置里没配 Z 时走完是否放回原处。
    /// </summary>
    public bool RestoreZAfter { get; set; } = true;

    /// 把作用范围编码转成中文说明。
    public static string PositionScopeTextOf(int scope) => scope switch
    {
        1 => "只在下列位置生效",
        2 => "除了下列位置都生效",
        _ => "所有耦合位置都生效"
    };

    /// 作用范围的中文说明。
    public string PositionScopeText => PositionScopeTextOf(PositionScope);

    /// 安全配置的摘要文本（供界面显示当前设置）。
    public string Summary
    {
        get
        {
            if (!ZLiftEnabled)
                return "未启用";

            var axes = string.Join("、", LiftAxes.Where(a => a.Enabled && a.AxisName.Length > 0).Select(a => a.Describe()));
            var scope = PositionScope switch
            {
                1 => $"只在「{PositionsText}」生效",
                2 => $"除「{PositionsText}」外都生效",
                _ => "所有耦合位置生效"
            };

            return $"已启用：{scope}，执行前把 {axes}";
        }
    }

    /// 深拷贝配置（含抬升轴清单）。
    public MotorSafetyConfig Clone()
    {
        var copy = (MotorSafetyConfig)MemberwiseClone();
        copy.LiftAxes = LiftAxes.Select(a => a.Clone()).ToList();
        return copy;
    }

    /// <summary>这个位置名是否需要先抬 Z。</summary>
    public bool ShouldLiftForPosition(string? positionName)
    {
        if (!ZLiftEnabled)
            return false;

        var name = (positionName ?? "").Trim();
        var listed = PositionsText?
            .Split(new[] { ';', ',', '，', '|' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(s => s.Trim())
            .Where(s => s.Length > 0)
            .ToList() ?? new List<string>();

        var match = listed.Any(s => string.Equals(s, name, StringComparison.OrdinalIgnoreCase));

        return PositionScope switch
        {
            1 => match,
            2 => !match,
            _ => true
        };
    }
}

/// <summary>Configuration\MotorSafety.ini 读写。</summary>
public sealed class MotorSafetyStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    /// 构造安全配置存储。
    public MotorSafetyStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("MotorSafety.ini");

    /// 加载安全配置；损坏时返回默认值。
    public MotorSafetyConfig Load()
    {
        var config = new MotorSafetyConfig();
        if (!File.Exists(Path))
            return config;

        var legacyAxisText = "";
        var legacyToward = "";

        try
        {
            foreach (var raw in File.ReadAllLines(Path, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                    continue;

                var index = line.IndexOf('=');
                if (index <= 0)
                    continue;

                var key = line[..index].Trim();
                var value = line[(index + 1)..].Trim();

                // 轴清单：轴1=输入Z|正限位 / 轴2=输出Z|负限位
                if (key.StartsWith("轴") && int.TryParse(key[1..], out var axisIndex) && axisIndex >= 1)
                {
                    var parts = value.Split('|');
                    var setting = ZLiftAxisSetting.Create(parts[0].Trim());
                    if (parts.Length >= 2)
                        setting.Direction = parts[1].Contains("负") ? -1 : 1;
                    if (parts.Length >= 3)
                        setting.Enabled = parts[2] != "停用";

                    while (config.LiftAxes.Count < axisIndex)
                        config.LiftAxes.Add(new ZLiftAxisSetting());

                    config.LiftAxes[axisIndex - 1] = setting;
                    continue;
                }

                switch (key)
                {
                    case "启用Z抬升":
                        config.ZLiftEnabled = value is "是" or "true" or "True" or "1";
                        break;
                    case "作用范围":
                        config.PositionScope = value.Contains("只在") ? 1 : value.Contains("除了") ? 2 : 0;
                        break;
                    case "位置名单":
                        config.PositionsText = value;
                        break;
                    case "抬升速度":
                        if (double.TryParse(value, out var s))
                            config.LiftSpeedPps = s;
                        break;
                    case "限位超时":
                        if (int.TryParse(value, out var t) && t > 0)
                            config.LiftTimeoutMs = t;
                        break;
                    case "位置无Z时回位":
                        config.RestoreZAfter = value is "是" or "true" or "True" or "1";
                        break;

                    // ---- 旧版兼容 ----
                    case "Z轴":
                        legacyAxisText = value;
                        break;
                    case "顶向":
                        legacyToward = value;
                        break;
                }
            }
        }
        catch
        {
            // 读不出来用默认
        }

        // 旧版：只有一条「Z轴=…」「顶向=…」，且没有新的 轴N 键 → 展开成多根
        if (legacyAxisText.Length > 0 && !File.ReadAllText(Path).Contains("轴1="))
        {
            var direction = legacyToward.Contains("负") ? -1 : 1;
            var names = legacyAxisText
                .Split(new[] { ';', ',', '，', '|' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(x => x.Trim())
                .Where(x => x.Length > 0)
                .ToList();

            if (names.Count > 0)
                config.LiftAxes = names.Select(n => ZLiftAxisSetting.Create(n, direction)).ToList();
        }

        return Sanitize(config);
    }

    /// 保存安全配置（原子写）。
    public void Save(MotorSafetyConfig config)
    {
        var fixedConfig = Sanitize(config);

        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 马达安全设置（马达设置 → 安全设置）");
        sb.AppendLine("; 移动到指定耦合位置之前，先把下面的 Z 轴顶到各自的限位（每根轴可单独设正/负限位）");
        sb.AppendLine();
        sb.AppendLine("[Z轴抬升]");
        sb.AppendLine($"启用Z抬升={(fixedConfig.ZLiftEnabled ? "是" : "否")}");
        sb.AppendLine($"作用范围={fixedConfig.PositionScopeText}");
        sb.AppendLine($"位置名单={fixedConfig.PositionsText}");

        for (var i = 0; i < fixedConfig.LiftAxes.Count; i++)
        {
            var axis = fixedConfig.LiftAxes[i];
            sb.AppendLine($"轴{i + 1}={axis.AxisName}|{axis.DirectionText}" + (axis.Enabled ? "" : "|停用"));
        }

        sb.AppendLine($"抬升速度={fixedConfig.LiftSpeedPps.ToString("0.####")}");
        sb.AppendLine($"限位超时={fixedConfig.LiftTimeoutMs}");
        sb.AppendLine($"位置无Z时回位={(fixedConfig.RestoreZAfter ? "是" : "否")}");

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static MotorSafetyConfig Sanitize(MotorSafetyConfig config)
    {
        config.PositionScope = config.PositionScope is < 0 or > 2 ? 0 : config.PositionScope;

        if (config.LiftSpeedPps < 0)
            config.LiftSpeedPps = 0;

        if (config.LiftTimeoutMs < 1000)
            config.LiftTimeoutMs = 15000;

        config.LiftAxes = config.LiftAxes
            .Where(a => a is not null)
            .Select(a => a.Clone())
            .ToList();

        if (config.LiftAxes.Count == 0)
        {
            config.LiftAxes.Add(ZLiftAxisSetting.Create("输入Z", 1));
            config.LiftAxes.Add(ZLiftAxisSetting.Create("输出Z", 1));
        }

        // 清掉空行（轴名没填的）
        config.LiftAxes.RemoveAll(a => string.IsNullOrWhiteSpace(a.AxisName));

        return config;
    }
}

/// <summary>MotorSafety.ini 的进程内缓存 + 日志。</summary>
public static class MotorSafetyHub
{
    private static readonly object Gate = new();
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("MotorSafety");
    private static readonly MotorSafetyStore Store = new();
    private static MotorSafetyConfig _config = Store.Load();

    /// 配置文件路径。
    public static string ConfigPath => Store.Path;

    /// 当前全局安全配置。
    public static MotorSafetyConfig Config
    {
        get
        {
            lock (Gate)
                return _config;
        }
    }

    /// 更新并持久化全局安全配置。
    public static void Update(MotorSafetyConfig config)
    {
        lock (Gate)
        {
            var copy = config.Clone();
            Store.Save(copy);
            _config = Store.Load();
        }
    }

    /// 从磁盘重新加载安全配置。
    public static void Reload()
    {
        lock (Gate)
            _config = Store.Load();
    }

    /// <summary>把旧段名换成系统显示名（输入Z / 输出Z …）。</summary>
    public static string NormalizeAxisName(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return "";

        var service = MotionHub.Service;
        return service.FindAxis(text)?.DisplayName ?? text.Trim();
    }

    /// <summary>指定位置是否需要先抬 Z。</summary>
    public static bool ShouldLiftForPosition(string? positionName)
        => Config.ShouldLiftForPosition(positionName);

    /// 写马达安全日志（委托给统一 FileLog）。
    public static void WriteLog(string message) => Log.Info(message);
}
