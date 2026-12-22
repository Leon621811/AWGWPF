using System.IO;
using System.Text;

namespace AwgWpf.Coupling;

/// <summary>
/// 「耦合数据采集（调试研究）」方案：在输入 X / 输入 Y / 输入θZ 的不同坐标下采出光数据
/// （功率、峰值、质心、高斯直径、拟合度）和发散角，导出 CSV 给自动耦合算法做研究。
/// </summary>
public sealed class CoupleStudyProfile
{
    /// 名称。
    public string Name { get; set; } = "采集方案1";
    /// 是否启用。
    public bool Enabled { get; set; } = true;
    /// 备注说明。
    public string Note { get; set; } = "";

    // ---------------- 采集轴 ----------------

    /// 输入侧 X 轴名。
    public string InputXAxis { get; set; } = "输入X";
    /// 输入侧 Y 轴名。
    public string InputYAxis { get; set; } = "输入Y";
    /// θZ 旋转轴名。
    public string ThetaZAxis { get; set; } = "输入θZ";

    /// <summary>
    /// 采集模式：0 = 单点（当前坐标采一次）；1 = 一维扫描（一根轴从 -范围 扫到 +范围）；
    /// 2 = 二维网格（输入X × 输入Y）。
    /// </summary>
    public int Mode { get; set; }

    /// <summary>一维扫描时扫哪根轴：0 = 输入X；1 = 输入Y；2 = 输入θZ。</summary>
    public int ScanAxis { get; set; }

    /// 模式的中文显示文本。
    public string ModeText => Mode switch
    {
        1 => "一维扫描",
        2 => "二维网格（X×Y）",
        _ => "单点采集"
    };

    /// 扫描轴的中文显示文本。
    public string ScanAxisText => ScanAxis switch
    {
        1 => "输入Y",
        2 => "输入θZ",
        _ => "输入X"
    };

    // ---------------- 扫描参数 ----------------

    /// X 方向扫描单边范围（μm）。
    public double XRange { get; set; } = 200;
    /// X 方向扫描步长（μm）。
    public double XStep { get; set; } = 50;
    /// Y 方向扫描单边范围（μm）。
    public double YRange { get; set; } = 200;
    /// Y 方向扫描步长（μm）。
    public double YStep { get; set; } = 50;
    public double ThetaRange { get; set; } = 1.0;
    public double ThetaStep { get; set; } = 0.1;

    /// <summary>移动速度（pps）。</summary>
    public double SpeedPps { get; set; } = 3000;

    /// <summary>每点等待（ms）。</summary>
    public int SettleMs { get; set; } = 80;

    /// <summary>每点采样次数（取中值）。</summary>
    public int Samples { get; set; } = 1;

    // ---------------- 采什么 ----------------

    /// <summary>读功率（功率计）。</summary>
    public bool ReadPower { get; set; } = true;

    /// <summary>功率传感器名（为空则用第一个「功率」类传感器）。</summary>
    public string PowerSensorName { get; set; } = "";

    /// <summary>读光斑（质心/峰值/高斯直径/拟合度）。</summary>
    public bool ReadSpot { get; set; } = true;

    /// <summary>
    /// 采发散角：在每个点把远场轴（通常是输出X，控制靠近/拉远）前后挪一段距离，
    /// 用质心差 / 距离算 mrad。会比较慢，默认关。
    /// </summary>
    public bool MeasureDivergence { get; set; }

    /// <summary>远场轴（靠近/拉远）。</summary>
    public string FarAxis { get; set; } = "输出X";

    /// <summary>远场移动距离（mm）：发散角 = 质心差(μm) / 距离(mm) = mrad。</summary>
    public double FarDistanceMm { get; set; } = 5;

    /// <summary>远场移动速度（pps）。</summary>
    public double FarSpeedPps { get; set; } = 2000;

    /// <summary>是否先回耦合位置再开始（保证起点一致）。</summary>
    public bool UseCouplingPosition { get; set; } = true;

    /// 目标耦合位置名。
    public string CouplingPositionName { get; set; } = "光斑仪耦合位";

    /// 生成可读的描述文本。
    public string Describe()
        => $"{ModeText}" +
           (Mode == 1 ? $"，扫 {ScanAxisText}（±{(ScanAxis == 2 ? ThetaRange : ScanAxis == 0 ? XRange : YRange):0.###}" +
                        $"/步距 {(ScanAxis == 2 ? ThetaStep : ScanAxis == 0 ? XStep : YStep):0.###}）" :
               Mode == 2 ? $"，X ±{XRange:0.#}/{XStep:0.#}，Y ±{YRange:0.#}/{YStep:0.#}" : "") +
           $"，速度 {SpeedPps:0}pps，每点 {Samples} 次" +
           (ReadPower ? "，读功率" : "") + (ReadSpot ? "，读光斑" : "") +
           (MeasureDivergence ? $"，算发散角（{FarAxis} 走 {FarDistanceMm:0.###}mm）" : "");

    /// 界面提示文本（方案摘要）。
    public string Tooltip => $"{Name}\n{Describe()}" + (string.IsNullOrWhiteSpace(Note) ? "" : $"\n{Note}");

    /// 深拷贝。
    public CoupleStudyProfile Clone() => (CoupleStudyProfile)MemberwiseClone();

    public static CoupleStudyProfile CreateDefault(int index) => new() { Name = $"采集方案{Math.Max(1, index)}" };
}

/// <summary>一次采集（一个坐标点）的记录。</summary>
public sealed record CoupleStudyPoint(
    DateTime Time,
    string Source,
    double InputX,
    double InputY,
    double ThetaZ,
    double Power,
    double Peak,
    double CentroidX,
    double CentroidY,
    double GaussDiameterX,
    double GaussDiameterY,
    double FitPercent,
    double DivergenceXmrad,
    double DivergenceYmrad)
{
    public string CoordinatesText
        => $"X={InputX:0.###} Y={InputY:0.###} θZ={ThetaZ:0.###}";

    /// 判据「功率」的界面文本。
    public string PowerText => Power > 0 ? $"{Power:0.###}" : "";
    public string SpotText => $"{CentroidX:0.#}/{CentroidY:0.#}";
    public string DiameterText => $"{GaussDiameterX:0.#}/{GaussDiameterY:0.#}";
    public string DivergenceText => MeasureDivergenceEnabled ? $"{DivergenceXmrad:0.###}/{DivergenceYmrad:0.###}" : "";

    /// <summary>发散角是否有效（用来决定表格里显示还是空）。</summary>
    public bool MeasureDivergenceEnabled { get; init; }

    /// <summary>CSV 一行（表头见 <see cref="CoupleStudyCsv.Header"/>）。</summary>
    public string ToCsvLine()
        => string.Join(",",
            Time.ToString("yyyy-MM-dd HH:mm:ss.fff"),
            Escape(Source),
            InputX.ToString("0.####"),
            InputY.ToString("0.####"),
            ThetaZ.ToString("0.####"),
            Power.ToString("0.####"),
            Peak.ToString("0.####"),
            CentroidX.ToString("0.####"),
            CentroidY.ToString("0.####"),
            GaussDiameterX.ToString("0.####"),
            GaussDiameterY.ToString("0.####"),
            FitPercent.ToString("0.####"),
            DivergenceXmrad.ToString("0.####"),
            DivergenceYmrad.ToString("0.####"));

    private static string Escape(string text)
        => text.Contains(',') || text.Contains('"') ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
}

/// <summary>CSV 输出（导出 + 追加保存）。</summary>
public static class CoupleStudyCsv
{
    public static string Header =>
        "时间,来源,输入X,输入Y,输入θZ,功率,峰值,质心X,质心Y,高斯直径X,高斯直径Y,拟合度%,发散角X(mrad),发散角Y(mrad)";

    public static string DataDirectory
        => Path.Combine(AppContext.BaseDirectory, "Logs", "CoupleStudy");

    /// <summary>导出到指定文件（覆盖）。返回写入的行数。</summary>
    public static int Export(string path, IEnumerable<CoupleStudyPoint> points)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var sb = new StringBuilder();
        sb.AppendLine(Header);
        var count = 0;
        foreach (var point in points)
        {
            sb.AppendLine(point.ToCsvLine());
            count++;
        }

            AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(
                path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return count;
    }

    /// <summary>追加保存到 Logs\CoupleStudy\yyyyMMdd-HHmmss-方案名.csv（每次运行一个文件）。</summary>
    public static string AppendRun(string profileName, IEnumerable<CoupleStudyPoint> points)
    {
        Directory.CreateDirectory(DataDirectory);

        var safeName = string.Join("_", (profileName ?? "采集").Split(System.IO.Path.GetInvalidFileNameChars()));
        var path = System.IO.Path.Combine(DataDirectory, $"{DateTime.Now:yyyyMMdd-HHmmss}-{safeName}.csv");
        Export(path, points);
        return path;
    }
}

/// <summary>CoupleStudy.ini（方案列表）。</summary>
public sealed class CoupleStudyStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public CoupleStudyStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("CoupleStudy.ini");

    public List<CoupleStudyProfile> Load()
    {
        var list = new List<CoupleStudyProfile>();
        if (!File.Exists(Path))
            return list;

        CoupleStudyProfile? current = null;
        try
        {
            foreach (var raw in File.ReadAllLines(Path, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                    continue;

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    current = new CoupleStudyProfile();
                    list.Add(current);
                    continue;
                }

                var index = line.IndexOf('=');
                if (current is null || index <= 0)
                    continue;

                Apply(current, line[..index].Trim(), line[(index + 1)..].Trim());
            }
        }
        catch
        {
            // 读不出来就空列表
        }

        list.RemoveAll(p => string.IsNullOrWhiteSpace(p.Name));
        return list;
    }

    public void Save(IEnumerable<CoupleStudyProfile> profiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 耦合数据采集（调试研究用）：输入X/Y/θZ 各坐标下的出光与发散角数据");
        sb.AppendLine();

        var i = 0;
        foreach (var p in profiles)
        {
            i++;
            sb.AppendLine($"[采集方案{i}]");
            sb.AppendLine($"名称={p.Name}");
            sb.AppendLine($"启用={(p.Enabled ? "是" : "否")}");
            sb.AppendLine($"备注={p.Note}");
            sb.AppendLine($"采集模式={p.ModeText}");
            sb.AppendLine($"扫描轴={p.ScanAxisText}");
            sb.AppendLine($"输入X轴={p.InputXAxis}");
            sb.AppendLine($"输入Y轴={p.InputYAxis}");
            sb.AppendLine($"输入θZ轴={p.ThetaZAxis}");
            sb.AppendLine($"X范围={p.XRange:0.####}");
            sb.AppendLine($"X步距={p.XStep:0.####}");
            sb.AppendLine($"Y范围={p.YRange:0.####}");
            sb.AppendLine($"Y步距={p.YStep:0.####}");
            sb.AppendLine($"θZ范围={p.ThetaRange:0.####}");
            sb.AppendLine($"θZ步距={p.ThetaStep:0.####}");
            sb.AppendLine($"速度={p.SpeedPps:0.####}");
            sb.AppendLine($"每点等待={p.SettleMs}");
            sb.AppendLine($"采样次数={p.Samples}");
            sb.AppendLine($"读功率={(p.ReadPower ? "是" : "否")}");
            sb.AppendLine($"功率传感器={p.PowerSensorName}");
            sb.AppendLine($"读光斑={(p.ReadSpot ? "是" : "否")}");
            sb.AppendLine($"采发散角={(p.MeasureDivergence ? "是" : "否")}");
            sb.AppendLine($"远场轴={p.FarAxis}");
            sb.AppendLine($"远场距离mm={p.FarDistanceMm:0.####}");
            sb.AppendLine($"远场速度={p.FarSpeedPps:0.####}");
            sb.AppendLine($"先回耦合位置={(p.UseCouplingPosition ? "是" : "否")}");
            sb.AppendLine($"耦合位置名={p.CouplingPositionName}");
            sb.AppendLine();
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static void Apply(CoupleStudyProfile p, string key, string value)
    {
        switch (key)
        {
            case "名称": p.Name = value; break;
            case "启用": p.Enabled = value is "是" or "true" or "True" or "1"; break;
            case "备注": p.Note = value; break;
            case "采集模式":
                p.Mode = value.Contains("一维") ? 1 : value.Contains("二维") ? 2 : 0;
                break;
            case "扫描轴": p.ScanAxis = value.Contains("θZ") ? 2 : value.Contains("输入Y") ? 1 : 0; break;
            case "输入X轴": p.InputXAxis = value; break;
            case "输入Y轴": p.InputYAxis = value; break;
            case "输入θZ轴": p.ThetaZAxis = value; break;
            case "X范围": if (double.TryParse(value, out var xr)) p.XRange = xr; break;
            case "X步距": if (double.TryParse(value, out var xs)) p.XStep = xs; break;
            case "Y范围": if (double.TryParse(value, out var yr)) p.YRange = yr; break;
            case "Y步距": if (double.TryParse(value, out var ys)) p.YStep = ys; break;
            case "θZ范围": if (double.TryParse(value, out var tr)) p.ThetaRange = tr; break;
            case "θZ步距": if (double.TryParse(value, out var ts)) p.ThetaStep = ts; break;
            case "速度": if (double.TryParse(value, out var sp)) p.SpeedPps = sp; break;
            case "每点等待": if (int.TryParse(value, out var sm)) p.SettleMs = sm; break;
            case "采样次数": if (int.TryParse(value, out var sa)) p.Samples = sa; break;
            case "读功率": p.ReadPower = value is "是" or "true" or "True" or "1"; break;
            case "功率传感器": p.PowerSensorName = value; break;
            case "读光斑": p.ReadSpot = value is "是" or "true" or "True" or "1"; break;
            case "采发散角": p.MeasureDivergence = value is "是" or "true" or "True" or "1"; break;
            case "远场轴": p.FarAxis = value; break;
            case "远场距离mm": if (double.TryParse(value, out var fd)) p.FarDistanceMm = fd; break;
            case "远场速度": if (double.TryParse(value, out var fs)) p.FarSpeedPps = fs; break;
            case "先回耦合位置": p.UseCouplingPosition = value is "是" or "true" or "True" or "1"; break;
            case "耦合位置名": p.CouplingPositionName = value; break;
        }
    }
}

/// <summary>CoupleStudy.ini 的进程内缓存。</summary>
public static class CoupleStudyHub
{
    private static readonly object Gate = new();
    private static readonly CoupleStudyStore Store = new();
    private static IReadOnlyList<CoupleStudyProfile> _profiles = Load();

    public static string ConfigPath => Store.Path;

    public static IReadOnlyList<CoupleStudyProfile> Profiles
    {
        get
        {
            lock (Gate)
                return _profiles;
        }
    }

    public static CoupleStudyProfile? Find(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? null
            : Profiles.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static void Update(IEnumerable<CoupleStudyProfile> profiles)
    {
        lock (Gate)
        {
            var list = profiles.Select(p => p.Clone()).ToList();
            Store.Save(list);
            _profiles = list;
        }
    }

    public static void Reload()
    {
        lock (Gate)
            _profiles = Load();
    }

    private static IReadOnlyList<CoupleStudyProfile> Load()
    {
        try
        {
            return Store.Load();
        }
        catch
        {
            return Array.Empty<CoupleStudyProfile>();
        }
    }
}

/// <summary>耦合数据采集日志（Logs\CoupleStudy.log）。</summary>
public static class CoupleStudyLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("CoupleStudy");

    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "CoupleStudy.log");

    public static void Write(string message) => Log.Info(message);
}
