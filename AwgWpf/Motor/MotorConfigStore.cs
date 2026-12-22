using System.IO;
using System.Text;

namespace AwgWpf.Motor;

/// <summary>
/// Motor.ini 读写（保持与原工程格式兼容，GBK 编码）。
/// 段名 = 轴 Key；是否轴段的判定依据：该段含 "通道设置" 键。
/// </summary>
public sealed class MotorConfigStore
{
    private static readonly Encoding IniEncoding = CreateEncoding();

    private static Encoding CreateEncoding()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(936); // GBK，与原工程一致
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    public MotorConfigStore(string path) => Path = path;

    /// 配置文件完整路径。
    public string Path { get; }

    /// <summary>
    /// 固定使用程序目录下的 Configuration\Motor.ini（配置跟程序走，现场只维护这一份）。
    /// 文件不存在时 Load 返回空轴表，保存马达设置时会自动创建。
    /// </summary>
    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("Motor.ini");

    /// <summary>已知轴的界面显示名（未收录的轴直接显示段名）。</summary>
    private static string DisplayNameOf(string key) => key switch
    {
        "Input X" => "输入X",
        "Input Y" => "输入Y",
        "Input Z" => "输入Z",
        "Input θX" => "输入θX",
        "Input θY" => "输入θY",
        "Input θZ" => "输入θZ",
        "Output X" => "输出X",
        "Output Y" => "输出Y",
        "Output Z" => "输出Z",
        "Output θX" => "输出θX",
        "Output θY" => "输出θY",
        "Output θZ" => "输出θZ",
        "Bar" => "Bar",
        "Camera" => "相机",
        _ => key
    };

    public List<AxisConfig> Load()
    {
        var result = new List<AxisConfig>();
        if (!File.Exists(Path))
            return result;

        foreach (var section in Parse(File.ReadAllBytes(Path)))
        {
            // 跳过空段名（否则会产生「轴名为空、轴号 0」的幽灵行）
            if (string.IsNullOrWhiteSpace(section.Name))
                continue;

            if (!section.Values.TryGetValue("通道设置", out var channelText))
                continue; // 非轴段

            var key = section.Name;
            var model = section.Get("型号");
            var preset = AxisModelPresets.Find(model);
            var typeText = section.Get("类型");

            var kind = AxisKinds.Resolve(
                typeText,
                preset?.Kind ?? (key.Contains('θ') ? AxisKind.Rotary : AxisKind.Linear));

            var stepAngle = section.GetDouble("步距角", preset?.StepAngleDeg ?? 1.8);
            var subdivision = (int)section.GetDouble("细分", preset?.Subdivision ?? 8);
            var lead = section.GetDouble("导程", preset?.LeadMicron ?? 0);
            var gear = section.GetDouble("减速比", preset?.GearRatio ?? 0);

            result.Add(new AxisConfig
            {
                Key = key,
                DisplayName = string.IsNullOrWhiteSpace(section.Get("显示名"))
                    ? DisplayNameOf(key)
                    : section.Get("显示名"),
                Group = section.Get("分组"),
                Channel = (int)section.GetDouble("通道设置", 0),
                InvertDirection = !section.GetBool("运动方向", true),
                Model = model,
                Kind = kind,
                TypeText = typeText,
                StepAngleDeg = stepAngle,
                Subdivision = subdivision <= 0 ? 8 : subdivision,
                LeadMicron = lead,
                GearRatio = gear,
                Speeds = new AxisSpeeds
                {
                    HomeHigh = section.GetDouble("复位速度_高速", 10000),
                    HomeLow = section.GetDouble("复位速度_低速", 2000),
                    ScanHigh = section.GetDouble("大范围扫光_高速", 20000),
                    ScanLow = section.GetDouble("大范围扫光_低速", 2000),
                    ClimbHigh = section.GetDouble("爬山_高速", 2000),
                    ClimbLow = section.GetDouble("爬山_低速", 500),
                    StepHigh = section.GetDouble("步进_高速", 10000),
                    StepLow = section.GetDouble("步进_低速", 1000),
                    MoveHigh = section.GetDouble("定点运动_高速", 20000),
                    MoveLow = section.GetDouble("定点运动_低速", 2000)
                },
                HomeMethod = HomeMethods.Parse(section.Get("回零方式")),
                HomeDirection = HomeMethods.DirectionFromText(section.Get("回零方向")),
            HomeDirectionInvert = section.Get("回零方向反向") is "是" or "true" or "True" or "1",
            HomeMaxTravel = section.GetDouble("回零行程保护", 0),
            HomeZeroOnLimit = section.Get("已压限位直接清零") is "是" or "true" or "True" or "1",
                HomeMode = (int)section.GetDouble("回原点模式", 0),
                HomeOffset = section.GetDouble("找到Home后相对位移", 0),
                HomeOrder = (int)section.GetDouble("回零顺序", 0),
                DisplayOrder = (int)section.GetDouble("主界面序号", 0),
                DefaultStep = section.GetDouble("主界面默认步距", 0),
                DefaultSpeed = section.GetDouble("主界面默认速度", 0),
                Limit = new AxisSoftLimit
                {
                    Enabled = section.Has("正限位") || section.Has("负限位"),
                    Min = section.GetDouble("负限位", 0),
                    Max = section.GetDouble("正限位", 0)
                }
            });
        }

        return result;
    }

    /// <summary>把轴配置写回 ini（保留文件里其它非轴段）。</summary>
    public void Save(IEnumerable<AxisConfig> axes)
    {
        var doc = File.Exists(Path) ? Parse(File.ReadAllBytes(Path)) : new List<IniSection>();

        foreach (var axis in axes)
        {
            var section = doc.FirstOrDefault(s => s.Name == axis.Key);
            if (section is null)
            {
                section = new IniSection(axis.Key);
                doc.Add(section);
            }

            section.Set("通道设置", axis.Channel.ToString());
            section.Set("运动方向", axis.InvertDirection ? "False" : "True");
            section.Set("显示名", axis.DisplayName ?? "");
            section.Set("分组", axis.Group ?? "");
            section.Set("型号", axis.Model);
            section.Set("类型", AxisKinds.StoredText(axis.TypeText, axis.Kind));
            section.Set("步距角", axis.StepAngleDeg.ToString("0.####"));
            section.Set("细分", axis.Subdivision.ToString());
            section.Set("导程", axis.LeadMicron.ToString("0.####"));
            section.Set("减速比", axis.GearRatio.ToString("0.####"));
            section.Set("复位速度_高速", axis.Speeds.HomeHigh.ToString("0.####"));
            section.Set("复位速度_低速", axis.Speeds.HomeLow.ToString("0.####"));
            section.Set("大范围扫光_高速", axis.Speeds.ScanHigh.ToString("0.####"));
            section.Set("大范围扫光_低速", axis.Speeds.ScanLow.ToString("0.####"));
            section.Set("爬山_高速", axis.Speeds.ClimbHigh.ToString("0.####"));
            section.Set("爬山_低速", axis.Speeds.ClimbLow.ToString("0.####"));
            section.Set("步进_高速", axis.Speeds.StepHigh.ToString("0.####"));
            section.Set("步进_低速", axis.Speeds.StepLow.ToString("0.####"));
            section.Set("定点运动_高速", axis.Speeds.MoveHigh.ToString("0.####"));
            section.Set("定点运动_低速", axis.Speeds.MoveLow.ToString("0.####"));
            section.Set("回零方式", HomeMethods.ToText(axis.HomeMethod));
            section.Set("回零方向", HomeMethods.DirectionToText(axis.HomeDirection));
            section.Set("回零方向反向", axis.HomeDirectionInvert ? "是" : "否");
            section.Set("回零行程保护", axis.HomeMaxTravel.ToString("0.####"));
            section.Set("已压限位直接清零", axis.HomeZeroOnLimit ? "是" : "否");
            section.Set("回原点模式", axis.HomeMode.ToString());
            section.Set("找到Home后相对位移", axis.HomeOffset.ToString("0.####"));
            section.Set("回零顺序", axis.HomeOrder.ToString());
            section.Set("主界面序号", axis.DisplayOrder.ToString());
            section.Set("主界面默认步距", axis.DefaultStep.ToString("0.####"));
            section.Set("主界面默认速度", axis.DefaultSpeed.ToString("0.####"));
            if (axis.Limit.Enabled)
            {
                section.Set("负限位", axis.Limit.Min.ToString("0.####"));
                section.Set("正限位", axis.Limit.Max.ToString("0.####"));
            }
        }

        var sb = new StringBuilder();
        foreach (var s in doc)
        {
            sb.Append('[').Append(s.Name).Append(']').Append("\r\n");
            foreach (var kv in s.Values)
                sb.Append(kv.Key).Append('=').Append(kv.Value).Append("\r\n");
            sb.Append("\r\n");
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllBytes(Path, IniEncoding.GetBytes(sb.ToString()));
    }

    // ---------------- 解析 ----------------

    private static List<IniSection> Parse(byte[] bytes)
    {
        var text = IniEncoding.GetString(bytes);
        var list = new List<IniSection>();
        IniSection? current = null;

        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                current = new IniSection(line[1..^1].Trim());
                list.Add(current);
                continue;
            }

            var idx = line.IndexOf('=');
            if (current is not null && idx > 0)
                current.Values[line[..idx].Trim()] = line[(idx + 1)..].Trim();
        }

        return list;
    }

    private sealed class IniSection
    {
        public IniSection(string name) => Name = name;

        /// 名称。
        public string Name { get; }

        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string Get(string key) => Values.TryGetValue(key, out var v) ? v : string.Empty;

        public bool Has(string key) => Values.ContainsKey(key);

        public void Set(string key, string value) => Values[key] = value;

        public double GetDouble(string key, double fallback)
            => double.TryParse(Get(key), out var v) ? v : fallback;

        public bool GetBool(string key, bool fallback)
            => Get(key).ToLowerInvariant() switch
            {
                "true" or "1" or "是" => true,
                "false" or "0" or "否" => false,
                _ => fallback
            };
    }
}
