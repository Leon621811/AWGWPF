using System.Globalization;
using System.IO;
using System.Text;

namespace AwgWpf.Beam;

/// <summary>BP209 采集/显示设置（Configuration\BeamProfiler.ini）。</summary>
public sealed class BeamProfilerSettings
{
    /// 设备资源字符串（VISA / 驱动标识）。
    public string Resource { get; set; } = "";

    /// 程序启动时是否自动连接设备。
    public bool AutoConnect { get; set; } = true;

    /// <summary>鼓轮转速，2~20 rps。</summary>
    public double DrumSpeedRps { get; set; } = 10.0;

    /// <summary>
    /// 显示/计算用的狭缝宽度：5 或 25 µm。
    /// 现场统一使用 25 µm；5 µm 仍保留用于小光斑/高分辨率对比。
    /// </summary>
    public int SlitWidthMicrons { get; set; } = 25;

    /// <summary>平均扫描数，1=不平均。</summary>
    public int AverageCount { get; set; } = 1;

    /// <summary>0=滚动平均，1=浮动平均。</summary>
    public int AverageMode { get; set; }

    /// 是否自动增益。
    public bool AutoGain { get; set; } = true;

    /// 是否使用 ROI（感兴趣区域）。
    public bool UseRoi { get; set; }

    /// <summary>0=使用设备当前波长；否则 200~2000 nm。</summary>
    public double WavelengthNm { get; set; }

    /// 轮询间隔（毫秒）。
    public int PollMs { get; set; } = 120;

    /// 连接后是否自动开始采集。
    public bool AutoStart { get; set; } = true;

    /// <summary>
    /// 2D/3D 显示半宽（µm）：0=自动按当前曲线范围；建议 4500（BP209 9mm 孔径）。
    /// </summary>
    public double DisplayRangeMicrons { get; set; } = 4500;

    /// <summary>Rainbow / Gray。</summary>
    public string ColorMap { get; set; } = "Rainbow";

    public BeamProfilerSettings Clone() => (BeamProfilerSettings)MemberwiseClone();

    public void Normalize()
    {
        if (!double.IsFinite(DrumSpeedRps))
            DrumSpeedRps = 10.0;
        DrumSpeedRps = Math.Clamp(DrumSpeedRps, 2.0, 20.0);
        if (SlitWidthMicrons is not (5 or 25))
            SlitWidthMicrons = 25;
        AverageCount = Math.Clamp(AverageCount, 1, 100);
        AverageMode = AverageMode == 1 ? 1 : 0;
        PollMs = Math.Clamp(PollMs, 50, 1000);
        if (!double.IsFinite(WavelengthNm))
            WavelengthNm = 0;
        if (WavelengthNm is < 0 or > 2000)
            WavelengthNm = 0;
        if (WavelengthNm is > 0 and < 200)
            WavelengthNm = 200;
        if (ColorMap is not ("Rainbow" or "Gray"))
            ColorMap = "Rainbow";
        if (!double.IsFinite(DisplayRangeMicrons) || DisplayRangeMicrons < 0)
            DisplayRangeMicrons = 4500;
        if (DisplayRangeMicrons > 0)
            DisplayRangeMicrons = Math.Clamp(DisplayRangeMicrons, 500, 10000);
    }
}

/// <summary>
/// 用程序目录 Configuration\BeamProfiler.ini 保存 BP209 选择与采集设置。
/// 配置文件跟程序走；现场只维护程序目录这一份。
/// </summary>
public sealed class BeamProfilerSettingsStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public BeamProfilerSettingsStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("BeamProfiler.ini");

    public BeamProfilerSettings Load()
    {
        var settings = new BeamProfilerSettings();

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

                var key = line[..idx].Trim();
                var value = line[(idx + 1)..].Trim();
                Apply(settings, key, value);
            }
        }
        catch
        {
            // 配置损坏时使用默认值，保证程序能启动
        }

        settings.Normalize();
        return settings;
    }

    public void Save(BeamProfilerSettings settings)
    {
        settings.Normalize();

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 索雷博 BP209 光束分析仪设置");
        sb.AppendLine("; 运行配置：Data\\Configuration\\BeamProfiler.ini（可由 AWG_CONFIG_DIR 覆盖）");
        sb.AppendLine("; 需要先安装 Thorlabs Beam / TLBP2 驱动；连接前关闭 Thorlabs Beam 软件，避免设备被占用。");
        sb.AppendLine();
        sb.AppendLine($"{KeyResource}={settings.Resource}");
        sb.AppendLine($"{KeyAutoConnect}={BoolText(settings.AutoConnect)}");
        sb.AppendLine($"{KeyDrumSpeed}={settings.DrumSpeedRps.ToString("0.##", CultureInfo.InvariantCulture)}");
        sb.AppendLine($"{KeySlitWidth}={settings.SlitWidthMicrons}");
        sb.AppendLine($"{KeyAverageCount}={settings.AverageCount}");
        sb.AppendLine($"{KeyAverageMode}={settings.AverageMode}");
        sb.AppendLine($"{KeyAutoGain}={BoolText(settings.AutoGain)}");
        sb.AppendLine($"{KeyUseRoi}={BoolText(settings.UseRoi)}");
        sb.AppendLine($"{KeyWavelength}={settings.WavelengthNm.ToString("0.##", CultureInfo.InvariantCulture)}");
        sb.AppendLine($"{KeyPollMs}={settings.PollMs}");
        sb.AppendLine($"{KeyAutoStart}={BoolText(settings.AutoStart)}");
        sb.AppendLine($"{KeyDisplayRange}={settings.DisplayRangeMicrons.ToString("0.##", CultureInfo.InvariantCulture)}");
        sb.AppendLine($"{KeyColorMap}={settings.ColorMap}");

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private const string KeyResource = "设备资源";
    private const string KeyAutoConnect = "自动连接";
    private const string KeyDrumSpeed = "扫描速度";
    private const string KeySlitWidth = "狭缝宽度";
    private const string KeyAverageCount = "平均次数";
    private const string KeyAverageMode = "平均模式";
    private const string KeyAutoGain = "自动增益";
    private const string KeyUseRoi = "使用ROI";
    private const string KeyWavelength = "波长";
    private const string KeyPollMs = "刷新间隔";
    private const string KeyAutoStart = "自动开始";
    private const string KeyDisplayRange = "显示范围";
    private const string KeyColorMap = "颜色表";

    private static void Apply(BeamProfilerSettings s, string key, string value)
    {
        switch (key)
        {
            case KeyResource:
                s.Resource = value;
                break;
            case KeyAutoConnect:
                s.AutoConnect = ParseBool(value, true);
                break;
            case KeyDrumSpeed:
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed)
                    || double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out speed))
                    s.DrumSpeedRps = speed;
                break;
            case KeySlitWidth:
                if (int.TryParse(value, out var width))
                    s.SlitWidthMicrons = width;
                break;
            case KeyAverageCount:
                if (int.TryParse(value, out var count))
                    s.AverageCount = count;
                break;
            case KeyAverageMode:
                if (int.TryParse(value, out var mode))
                    s.AverageMode = mode;
                break;
            case KeyAutoGain:
                s.AutoGain = ParseBool(value, true);
                break;
            case KeyUseRoi:
                s.UseRoi = ParseBool(value, false);
                break;
            case KeyWavelength:
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var wl)
                    || double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out wl))
                    s.WavelengthNm = wl;
                break;
            case KeyPollMs:
                if (int.TryParse(value, out var poll))
                    s.PollMs = poll;
                break;
            case KeyAutoStart:
                s.AutoStart = ParseBool(value, true);
                break;
            case KeyDisplayRange:
                if (double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var range)
                    || double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out range))
                    s.DisplayRangeMicrons = range;
                break;
            case KeyColorMap:
                s.ColorMap = value;
                break;
        }
    }

    private static bool ParseBool(string value, bool fallback)
    {
        var text = value.Trim();
        if (text.Equals("是", StringComparison.OrdinalIgnoreCase) || text.Equals("true", StringComparison.OrdinalIgnoreCase)
            || text == "1" || text.Equals("yes", StringComparison.OrdinalIgnoreCase))
            return true;
        if (text.Equals("否", StringComparison.OrdinalIgnoreCase) || text.Equals("false", StringComparison.OrdinalIgnoreCase)
            || text == "0" || text.Equals("no", StringComparison.OrdinalIgnoreCase))
            return false;
        return fallback;
    }

    private static string BoolText(bool value) => value ? "是" : "否";
}
