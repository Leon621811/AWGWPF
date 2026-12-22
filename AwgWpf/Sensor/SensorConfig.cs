using System.Globalization;
using System.IO;
using System.Text;

namespace AwgWpf.Sensor;

/// <summary>传感器接口类型。</summary>
public enum SensorInterface
{
    /// <summary>运动卡的模拟量输入（checkin_ai，12 位 ±10.24 V）。</summary>
    Analog = 0,

    /// <summary>运动卡的通用数字输入（IO 功能表里的输入点，读到 0/1）。</summary>
    DigitalInput = 1,

    /// <summary>虚拟传感器：不接硬件，只占位（后续流程用，读数显示“—”）。</summary>
    Virtual = 2
}

/// <summary>常用传感器类型（下拉可改，改成别的名字也能存，方便以后接新传感器）。</summary>
public static class SensorKinds
{
    /// 距离传感器（默认单位 μm）。
    public const string Distance = "距离";
    /// 位移传感器。
    public const string Displacement = "位移";
    /// 压力传感器。
    public const string Pressure = "压力";
    /// 力传感器。
    public const string Force = "力";
    /// 温度传感器。
    public const string Temperature = "温度";
    /// 功率传感器（默认单位 mW）。
    public const string Power = "功率";
    /// 电压传感器。
    public const string Voltage = "电压";
    /// 电流传感器。
    public const string Current = "电流";
    /// 流量传感器。
    public const string Flow = "流量";
    /// 通用模拟量（无预设单位）。
    public const string Generic = "通用模拟量";

    /// 所有预设传感器类型列表。
    public static IReadOnlyList<string> All { get; } = new[]
    {
        Distance, Displacement, Pressure, Force, Temperature, Power, Voltage, Current, Flow, Generic
    };

    /// <summary>新建某种类型传感器时的默认单位。</summary>
    public static string DefaultUnit(string? kind) => kind switch
    {
        Distance or Displacement => "μm",
        Pressure => "kPa",
        Force => "N",
        Temperature => "°C",
        Power => "mW",
        Voltage => "V",
        Current => "mA",
        Flow => "L/min",
        _ => ""
    };
}

/// <summary>
/// 一个传感器：类型 + 接口 + 卡号/通道 + 电压↔工程值线性换算 + 读数显示设置。
/// <para>
/// 换算：电压 V → 按“电压下限~上限”对应“量程下限~上限”线性映射，再加零点修正。
/// 量程下限大于上限即为“反向传感器”（电压越高读数越小），不用另设开关。
/// </para>
/// </summary>
public sealed class SensorConfig
{
    /// <summary>默认读数刷新间隔（ms）。</summary>
    public const int DefaultRefreshIntervalMs = 500;

    /// <summary>刷新间隔下限（ms）：再快控制卡/界面也来不及，且模拟量本身变化没那么快。</summary>
    public const int MinRefreshIntervalMs = 100;

    /// <summary>刷新间隔上限（ms）。</summary>
    public const int MaxRefreshIntervalMs = 5000;

    /// <summary>把刷新间隔夹到合法范围。</summary>
    public static int ClampRefreshInterval(int intervalMs)
        => Math.Clamp(intervalMs <= 0 ? DefaultRefreshIntervalMs : intervalMs,
            MinRefreshIntervalMs, MaxRefreshIntervalMs);

    /// <summary>稳定键（ini 段名），如 "Sensor1"。</summary>
    public string Key { get; set; } = "";

    /// <summary>显示名，如 "输入端距离传感器"。</summary>
    public string Name { get; set; } = "";

    /// <summary>传感器类型（距离/压力/温度…，可自定义）。</summary>
    public string Kind { get; set; } = SensorKinds.Distance;

    /// 接口类型：模拟量/数字量。
    public SensorInterface Interface { get; set; } = SensorInterface.Analog;

    /// <summary>模拟量输入：第几张卡（1~4）。</summary>
    public int Card { get; set; } = 1;

    /// <summary>模拟量输入：卡内第几路（1~12）。</summary>
    public int Channel { get; set; } = 1;

    /// <summary>电压下限（V），对应量程下限。</summary>
    public double VoltMin { get; set; }

    /// <summary>电压上限（V），对应量程上限。</summary>
    public double VoltMax { get; set; } = 10;

    /// <summary>量程下限（工程单位）。</summary>
    public double ValueMin { get; set; }

    /// <summary>量程上限（工程单位）。</summary>
    public double ValueMax { get; set; } = 1000;

    /// 工程值单位（如 μm / mW）。
    public string Unit { get; set; } = "μm";

    /// <summary>读数显示小数位 0~6。</summary>
    public int Decimals { get; set; } = 3;

    /// <summary>零点修正（工程单位，加在换算结果上）。</summary>
    public double ZeroOffset { get; set; }

    /// <summary>接口=数字输入时，IO 功能表里的输入功能名。</summary>
    public string DigitalFunction { get; set; } = "";

    /// 是否启用。
    public bool Enabled { get; set; } = true;

    /// 备注说明。
    public string Note { get; set; } = "";

    /// 接口类型文本。
    public string InterfaceText => Interface switch
    {
        SensorInterface.DigitalInput => "IO 输入",
        SensorInterface.Virtual => "虚拟",
        _ => "模拟量输入"
    };

    /// <summary>电压 → 工程值；电压量程非法的返回 NaN。</summary>
    public double Convert(double voltage)
    {
        var span = VoltMax - VoltMin;
        if (Math.Abs(span) < 1e-9)
            return double.NaN;

        var ratio = (voltage - VoltMin) / span;
        return ValueMin + ratio * (ValueMax - ValueMin) + ZeroOffset;
    }

    /// 按小数位与单位格式化工程值。
    public string FormatValue(double value)
        => double.IsNaN(value) ? "—" : value.ToString($"F{Math.Clamp(Decimals, 0, 6)}", CultureInfo.CurrentCulture);

    /// 深拷贝配置。
    public SensorConfig Clone()
    {
        var clone = (SensorConfig)MemberwiseClone();
        return clone;
    }

    /// 创建一个默认传感器配置（序号 1 基）。
    public static SensorConfig CreateDefault(int index)
        => new()
        {
            Key = $"Sensor{index}",
            Name = $"传感器{index}",
            Kind = SensorKinds.Distance,
            Unit = SensorKinds.DefaultUnit(SensorKinds.Distance),
            Decimals = 3
        };
}

/// <summary>Sensors.ini 读写（[通用] 段 = 全局设置，[传感器N] 段 = 一个传感器）。</summary>
public sealed class SensorConfigStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    /// <summary>全局设置段名（刷新频率等，不是传感器）。</summary>
    public const string GeneralSection = "通用";

    private const string RefreshKey = "刷新间隔毫秒";

    /// 构造配置存储。
    public SensorConfigStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    /// <summary>最近一次 Load 读到的刷新间隔（ms）。</summary>
    public int RefreshIntervalMs { get; private set; } = SensorConfig.DefaultRefreshIntervalMs;

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("Sensors.ini");

    /// 加载全部传感器配置；损坏时用默认值。
    public List<SensorConfig> Load()
    {
        var list = new List<SensorConfig>();
        RefreshIntervalMs = SensorConfig.DefaultRefreshIntervalMs;

        if (!File.Exists(Path))
            return list;

        string[] lines;
        try
        {
            lines = File.ReadAllLines(Path, Encoding.UTF8);
        }
        catch
        {
            return list;
        }

        var inGeneral = false;
        SensorConfig? current = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var section = line[1..^1].Trim();
                if (string.Equals(section, GeneralSection, StringComparison.OrdinalIgnoreCase))
                {
                    current = null;
                    inGeneral = true;
                    continue;
                }

                inGeneral = false;
                current = new SensorConfig();
                list.Add(current);
                continue;
            }

            var index = line.IndexOf('=');
            if (index <= 0)
                continue;

            var key = line[..index].Trim();
            var value = line[(index + 1)..].Trim();

            if (inGeneral)
            {
                if (key == RefreshKey && int.TryParse(value, out var interval))
                    RefreshIntervalMs = SensorConfig.ClampRefreshInterval(interval);
                continue;
            }

            if (current is null)
                continue;

            Apply(current, key, value);
        }

        list.RemoveAll(s => string.IsNullOrWhiteSpace(s.Name) && string.IsNullOrWhiteSpace(s.Key));
        return list;
    }

    /// 保存全部传感器配置与刷新间隔。
    public void Save(IEnumerable<SensorConfig> sensors, int refreshIntervalMs = SensorConfig.DefaultRefreshIntervalMs)
    {
        var interval = SensorConfig.ClampRefreshInterval(refreshIntervalMs);

        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 传感器设置（参数设置 → 传感器设置）");
        sb.AppendLine("; 接口=模拟量输入：卡号 1~4、通道 1~12，运动卡 12 位 ADC 量程 ±10.24 V");
        sb.AppendLine("; 换算：电压 下限~上限 对应 量程 下限~上限（量程下限>上限 = 反向传感器），再加零点修正");
        sb.AppendLine();
        sb.AppendLine($"[{GeneralSection}]");
        sb.AppendLine($"; 自动读数的刷新间隔（ms），{SensorConfig.MinRefreshIntervalMs}~{SensorConfig.MaxRefreshIntervalMs}");
        sb.AppendLine($"{RefreshKey}={interval}");
        sb.AppendLine();

        var index = 0;
        foreach (var sensor in sensors)
        {
            index++;
            var key = string.IsNullOrWhiteSpace(sensor.Key) ? $"Sensor{index}" : sensor.Key;
            sb.AppendLine($"[传感器{index}]");
            sb.AppendLine($"键={key}");
            sb.AppendLine($"名称={sensor.Name}");
            sb.AppendLine($"类型={sensor.Kind}");
            sb.AppendLine($"接口={sensor.InterfaceText}");
            sb.AppendLine($"卡号={sensor.Card}");
            sb.AppendLine($"通道={sensor.Channel}");
            sb.AppendLine($"电压下限={Format(sensor.VoltMin)}");
            sb.AppendLine($"电压上限={Format(sensor.VoltMax)}");
            sb.AppendLine($"量程下限={Format(sensor.ValueMin)}");
            sb.AppendLine($"量程上限={Format(sensor.ValueMax)}");
            sb.AppendLine($"单位={sensor.Unit}");
            sb.AppendLine($"小数位={sensor.Decimals}");
            sb.AppendLine($"零点修正={Format(sensor.ZeroOffset)}");
            sb.AppendLine($"IO功能={sensor.DigitalFunction}");
            sb.AppendLine($"启用={(sensor.Enabled ? "是" : "否")}");
            sb.AppendLine($"备注={sensor.Note}");
            sb.AppendLine();
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static void Apply(SensorConfig sensor, string key, string value)
    {
        switch (key)
        {
            case "键":
                sensor.Key = value;
                break;
            case "名称":
                sensor.Name = value;
                break;
            case "类型":
                sensor.Kind = value;
                break;
            case "接口":
                sensor.Interface = value switch
                {
                    "IO 输入" or "IO输入" or "数字输入" => SensorInterface.DigitalInput,
                    "虚拟" or "Virtual" => SensorInterface.Virtual,
                    _ => SensorInterface.Analog
                };
                break;
            case "卡号":
                if (int.TryParse(value, out var card))
                    sensor.Card = card;
                break;
            case "通道":
                if (int.TryParse(value, out var channel))
                    sensor.Channel = channel;
                break;
            case "电压下限":
                if (TryParse(value, out var vmin))
                    sensor.VoltMin = vmin;
                break;
            case "电压上限":
                if (TryParse(value, out var vmax))
                    sensor.VoltMax = vmax;
                break;
            case "量程下限":
                if (TryParse(value, out var v))
                    sensor.ValueMin = v;
                break;
            case "量程上限":
                if (TryParse(value, out var v2))
                    sensor.ValueMax = v2;
                break;
            case "单位":
                sensor.Unit = value;
                break;
            case "小数位":
                if (int.TryParse(value, out var decimals))
                    sensor.Decimals = decimals;
                break;
            case "零点修正":
                if (TryParse(value, out var zero))
                    sensor.ZeroOffset = zero;
                break;
            case "IO功能":
                sensor.DigitalFunction = value;
                break;
            case "启用":
                sensor.Enabled = value is "是" or "true" or "True" or "1";
                break;
            case "备注":
                sensor.Note = value;
                break;
        }
    }

    private static string Format(double value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static bool TryParse(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
           || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
}

/// <summary>传感器全局持有者：设置窗口、后续流程共用。</summary>
public static class SensorHub
{
    private static readonly object Gate = new();
    private static readonly SensorConfigStore Store = new();
    private static IReadOnlyList<SensorConfig> _sensors = Array.Empty<SensorConfig>();
    private static int _refreshIntervalMs = SensorConfig.DefaultRefreshIntervalMs;

    /// <summary>刷新间隔保存或重新载入后触发，参数为新的毫秒间隔。</summary>
    public static event Action<int>? RefreshIntervalChanged;

    static SensorHub()
    {
        try
        {
            var store = new SensorConfigStore();
            _sensors = store.Load();
            _refreshIntervalMs = store.RefreshIntervalMs;
        }
        catch
        {
            _sensors = Array.Empty<SensorConfig>();
            _refreshIntervalMs = SensorConfig.DefaultRefreshIntervalMs;
        }
    }

    public static string ConfigPath => Store.Path;

    /// <summary>自动读数的刷新间隔（ms），100~5000，默认 500。</summary>
    public static int RefreshIntervalMs
    {
        get
        {
            lock (Gate)
                return _refreshIntervalMs;
        }
    }

    public static IReadOnlyList<SensorConfig> Sensors
    {
        get
        {
            lock (Gate)
                return _sensors;
        }
    }

    public static IReadOnlyList<SensorConfig> EnabledSensors
        => Sensors.Where(s => s.Enabled).ToList();

    public static SensorConfig? Find(string? nameOrKey)
    {
        if (string.IsNullOrWhiteSpace(nameOrKey))
            return null;

        var text = nameOrKey.Trim();
        return Sensors.FirstOrDefault(s =>
            string.Equals(s.Key, text, StringComparison.OrdinalIgnoreCase)
            || string.Equals(s.Name, text, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>保存传感器表（同时写入刷新间隔）。</summary>
    public static void Update(IEnumerable<SensorConfig> sensors, int? refreshIntervalMs = null)
    {
        int previousInterval;
        int interval;
        lock (Gate)
        {
            previousInterval = _refreshIntervalMs;
            var list = sensors.Select(s => s.Clone()).ToList();
            interval = SensorConfig.ClampRefreshInterval(refreshIntervalMs ?? _refreshIntervalMs);
            Store.Save(list, interval);
            _sensors = list;
            _refreshIntervalMs = interval;
        }

        if (previousInterval != interval)
            RefreshIntervalChanged?.Invoke(interval);
    }

    /// <summary>只改刷新间隔并写回文件（传感器表用当前值）。</summary>
    public static void UpdateRefreshInterval(int refreshIntervalMs)
        => Update(Sensors, refreshIntervalMs);

    public static void Reload()
    {
        int previousInterval;
        int interval;
        lock (Gate)
        {
            previousInterval = _refreshIntervalMs;
            var store = new SensorConfigStore();
            _sensors = store.Load();
            _refreshIntervalMs = store.RefreshIntervalMs;
            interval = _refreshIntervalMs;
        }

        if (previousInterval != interval)
            RefreshIntervalChanged?.Invoke(interval);
    }
}
