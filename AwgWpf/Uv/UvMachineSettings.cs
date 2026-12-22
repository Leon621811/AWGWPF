using System.Globalization;
using System.IO;
using System.Text;

namespace AwgWpf.Uv;

/// <summary>UV 灯协议（命令与旧工程 RyPublic.UVStart/UVStop 一致）。</summary>
public static class UvProtocols
{
    public const string DuSha = "杜莎科技";
    public const string UvLed = "UVLED";
    public const string Ftx = "FTX";
    public const string Generic = "通用";
    public const string UsbGeneric = "USB通用";
    public const string UvAta = "UVATA";

    public static IReadOnlyList<string> All { get; } = new[]
    {
        DuSha,
        UvLed,
        Ftx,
        UvAta,
        Generic,
        UsbGeneric
    };

    public static bool IsSupported(string? protocol)
        => !string.IsNullOrWhiteSpace(protocol) && All.Contains(protocol, StringComparer.OrdinalIgnoreCase);

    public static string Normalize(string? protocol)
        => IsSupported(protocol) ? All.First(p => string.Equals(p, protocol, StringComparison.OrdinalIgnoreCase)) : DuSha;
}

/// <summary>UV 机连接与参数（Configuration\UvMachine.ini）。</summary>
public sealed class UvMachineSettings
{
    /// 串口号（COM 口名）。
    public string PortName { get; set; } = "";

    /// 设备协议名称（见对应 XxxProtocols 常量表）。
    public string Protocol { get; set; } = UvProtocols.DuSha;

    /// 程序启动时是否自动连接设备。
    public bool AutoConnect { get; set; } = true;

    /// <summary>UV 通道，1~8。</summary>
    public int Channel { get; set; } = 1;

    /// <summary>原工程“UV灯点亮功率”，当前协议命令不直接携带，仅保存给流程使用。</summary>
    public double Power { get; set; }

    /// <summary>UV 点亮时间（秒）。</summary>
    public int TimeSeconds { get; set; } = 3;

    public UvMachineSettings Clone() => (UvMachineSettings)MemberwiseClone();

    public void Normalize()
    {
        PortName = PortName?.Trim() ?? "";
        Protocol = UvProtocols.Normalize(Protocol);
        Channel = Math.Clamp(Channel, 1, 8);
        if (!double.IsFinite(Power) || Power < 0 || Power > 100)
            Power = 0;
        TimeSeconds = Math.Clamp(TimeSeconds, 1, 3600);
    }
}

/// <summary>UV 机设置持久化。</summary>
public sealed class UvMachineSettingsStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public UvMachineSettingsStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("UvMachine.ini");

    public UvMachineSettings Load()
    {
        var settings = new UvMachineSettings();
        if (!File.Exists(Path))
        {
            settings.Normalize();
            return settings;
        }

        try
        {
            foreach (var raw in File.ReadAllLines(Path, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#') || line.StartsWith('['))
                    continue;
                var idx = line.IndexOf('=');
                if (idx <= 0)
                    continue;
                Apply(settings, line[..idx].Trim(), line[(idx + 1)..].Trim());
            }
        }
        catch
        {
            // 配置损坏时使用默认值
        }

        settings.Normalize();
        return settings;
    }

    public void Save(UvMachineSettings settings)
    {
        settings.Normalize();
        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - UV 机设置");
        sb.AppendLine("; 串口参数：9600-8-N-1");
        sb.AppendLine();
        sb.AppendLine($"串口={settings.PortName}");
        sb.AppendLine($"协议={settings.Protocol}");
        sb.AppendLine($"自动连接={(settings.AutoConnect ? "是" : "否")}");
        sb.AppendLine($"通道={settings.Channel}");
        sb.AppendLine($"功率={settings.Power.ToString("0.###", CultureInfo.InvariantCulture)}");
        sb.AppendLine($"时间秒={settings.TimeSeconds}");

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static void Apply(UvMachineSettings s, string key, string value)
    {
        switch (key)
        {
            case "串口":
                s.PortName = value;
                break;
            case "协议":
                s.Protocol = value;
                break;
            case "自动连接":
                s.AutoConnect = value is "是" or "true" or "True" or "1";
                break;
            case "通道":
                if (int.TryParse(value, out var channel))
                    s.Channel = channel;
                break;
            case "功率":
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var power)
                    || double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out power))
                    s.Power = power;
                break;
            case "时间秒":
                if (int.TryParse(value, out var seconds))
                    s.TimeSeconds = seconds;
                break;
        }
    }
}
