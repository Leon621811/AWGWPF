using System.IO;
using System.Text;

namespace AwgWpf.Coupling;

/// <summary>自动耦合爬山的一根轴：范围、粗步距、最小步距。</summary>
public sealed class AutoCoupleAxis
{
    /// <summary>轴名（系统显示的轴名，如 输入X）。</summary>
    public string Name { get; set; } = "";

    /// 是否启用。
    public bool Enabled { get; set; } = true;

    /// <summary>粗扫范围（±单位）。直线轴 μm，旋转轴 度。</summary>
    public double Range { get; set; } = 20;

    /// <summary>粗扫步距（与轴单位一致）。</summary>
    public double Step { get; set; } = 4;

    /// <summary>精扫最小步距（爬到这么小就停）。</summary>
    public double MinStep { get; set; } = 0.5;

    /// 生成可读的描述文本。
    public string Describe() => $"{Name}（±{Range:0.###}/{Step:0.###}，最小步距 {MinStep:0.###}）";

    /// 深拷贝。
    public AutoCoupleAxis Clone() => (AutoCoupleAxis)MemberwiseClone();

    /// 创建默认实例。
    public static AutoCoupleAxis Create(string name, double range, double step, double minStep)
        => new() { Name = name, Range = range, Step = step, MinStep = minStep };
}

/// <summary>
/// 自动耦合（功率爬山）方案：参考原工程「爬山」流程，改成自适应步长爬山。
/// <para>
/// 原工程做法：逐轴从当前位置 -范围 扫到 +范围（每点读功率），记录最大点后回最佳；
/// 再用「二次爬山功率」判断要不要再爬一次；遇到「爬山突变」就停。
/// 现在的做法：粗扫找峰 → 三点抛物线迭代收缩步长 → 每轴爬到局部最优 → 整轮改进不足就收敛；
/// 保留「二次爬山阈值」和「突变点剔除」（单点跳变视为噪声，重测）。
/// </para>
/// </summary>
public sealed class AutoCoupleProfile
{
    /// 名称。
    public string Name { get; set; } = "自动耦合方案1";
    /// 是否启用。
    public bool Enabled { get; set; } = true;
    /// 备注说明。
    public string Note { get; set; } = "";

    /// <summary>参与爬山的轴（按顺序）。</summary>
    public List<AutoCoupleAxis> Axes { get; set; } = new()
    {
        AutoCoupleAxis.Create("输入X", 20, 4, 0.5),
        AutoCoupleAxis.Create("输入Y", 20, 4, 0.5),
        AutoCoupleAxis.Create("输入Z", 20, 4, 0.5)
    };

    /// <summary>功率传感器名（留空 = 第一个「功率」类传感器）。</summary>
    public string PowerSensorName { get; set; } = "";

    /// <summary>每点采样次数（取中值，抗噪声）。</summary>
    public int Samples { get; set; } = 2;

    /// <summary>每点等待（ms）。</summary>
    public int SettleMs { get; set; } = 80;

    /// <summary>移动速度（pps）。</summary>
    public double SpeedPps { get; set; } = 3000;

    /// <summary>整轮最大轮数（所有轴爬到一轮 = 1 轮）。</summary>
    public int MaxRounds { get; set; } = 4;

    /// <summary>收敛阈值（dB）：整轮功率提升小于它就认为找到了，结束。</summary>
    public double ToleranceDb { get; set; } = 0.05;

    /// <summary>
    /// 二次爬山阈值（dB）：结束前如果「本方案见过的最大功率 − 当前功率」超过它，
    /// 说明爬山被噪声/突变带偏了，再爬一轮（原工程「再次爬山功率」）。
    /// </summary>
    public double SecondClimbThresholdDb { get; set; } = 0.3;

    /// <summary>
    /// 突变点剔除阈值（dB）：相邻两点功率突然跳变超过它，就重测一次并取中值，避免假点当峰。
    /// 0 = 不剔除。
    /// </summary>
    public double JumpRejectDb { get; set; } = 6;

    /// <summary>每次运行把过程写到 CSV（Logs\AutoCouple\）。</summary>
    public bool LogCsv { get; set; } = true;

    /// <summary>开始前回耦合位置（可选）。</summary>
    public bool UseCouplingPosition { get; set; }

    /// 目标耦合位置名。
    public string CouplingPositionName { get; set; } = "光斑仪耦合位";

    /// 已启用的轴列表。
    public IEnumerable<AutoCoupleAxis> EnabledAxes => Axes.Where(a => a.Enabled && !string.IsNullOrWhiteSpace(a.Name));

    /// 生成可读的描述文本。
    public string Describe()
    {
        var axes = string.Join("、", EnabledAxes.Select(a => a.Describe()));
        return $"轴：{axes}；每点 {Samples} 次、等 {SettleMs}ms、速度 {SpeedPps:0}pps；" +
               $"最多 {MaxRounds} 轮，收敛 {ToleranceDb:0.###}dB，二次爬山 {SecondClimbThresholdDb:0.###}dB";
    }

    /// 界面提示文本（方案摘要）。
    public string Tooltip => $"{Name}\n{Describe()}" + (string.IsNullOrWhiteSpace(Note) ? "" : $"\n{Note}");

    /// 深拷贝。
    public AutoCoupleProfile Clone()
    {
        var copy = (AutoCoupleProfile)MemberwiseClone();
        copy.Axes = Axes.Select(a => a.Clone()).ToList();
        return copy;
    }

    public static AutoCoupleProfile CreateDefault(int index) => new() { Name = $"自动耦合方案{Math.Max(1, index)}" };
}

/// <summary>爬山过程的一行记录（每轴每次爬完一条）。</summary>
public sealed record AutoCoupleStep(
    int Round,
    string AxisName,
    double StartPosition,
    double BestPosition,
    double PowerBeforeDb,
    double PowerAfterDb)
{
    public double GainDb => PowerAfterDb - PowerBeforeDb;

    public string RoundText => $"第{Round}轮";

    public string Summary => $"{AxisName}：{StartPosition:0.###} → {BestPosition:0.###}，功率 {PowerBeforeDb:0.###} → {PowerAfterDb:0.###} dB（{GainDb:+0.###;-0.###}）";

    public string ToCsvLine()
        => string.Join(",",
            Round.ToString(),
            RoundText,
            AxisName,
            StartPosition.ToString("0.####"),
            BestPosition.ToString("0.####"),
            PowerBeforeDb.ToString("0.####"),
            PowerAfterDb.ToString("0.####"),
            GainDb.ToString("0.####"));
}

public sealed record AutoCoupleResult(
    bool Ok,
    string Message,
    double PowerBeforeDb,
    double PowerAfterDb,
    int Rounds,
    IReadOnlyList<AutoCoupleStep> Steps,
    IReadOnlyDictionary<string, double> BestPositions,
    string CsvPath)
{
    public double GainDb => PowerAfterDb - PowerBeforeDb;

    public string Summary
        => Ok
            ? $"自动耦合完成：功率 {PowerBeforeDb:0.###} → {PowerAfterDb:0.###} dB（提升 {GainDb:+0.###;-0.###}），{Rounds} 轮"
            : Message;
}

/// <summary>AutoCouple.ini（方案列表）。</summary>
public sealed class AutoCoupleStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public AutoCoupleStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("AutoCouple.ini");

    public List<AutoCoupleProfile> Load()
    {
        var list = new List<AutoCoupleProfile>();
        if (!File.Exists(Path))
            return list;

        AutoCoupleProfile? current = null;
        try
        {
            foreach (var raw in File.ReadAllLines(Path, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                    continue;

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    current = new AutoCoupleProfile();
                    list.Add(current);
                    continue;
                }

                var index = line.IndexOf('=');
                if (current is null || index <= 0)
                    continue;

                var key = line[..index].Trim();
                var value = line[(index + 1)..].Trim();

                // 轴：轴1=输入X|±20|4|0.5
                if (key.StartsWith("轴") && int.TryParse(key[1..], out var axisIndex) && axisIndex >= 1)
                {
                    var parts = value.Split('|');
                    var axis = AutoCoupleAxis.Create(parts[0].Trim(), 20, 4, 0.5);
                    if (parts.Length >= 2 && double.TryParse(parts[1], out var range))
                        axis.Range = range;
                    if (parts.Length >= 3 && double.TryParse(parts[2], out var step))
                        axis.Step = step;
                    if (parts.Length >= 4 && double.TryParse(parts[3], out var minStep))
                        axis.MinStep = minStep;
                    if (parts.Length >= 5)
                        axis.Enabled = parts[4] != "停用";

                    while (current.Axes.Count < axisIndex)
                        current.Axes.Add(new AutoCoupleAxis());

                    current.Axes[axisIndex - 1] = axis;
                    continue;
                }

                switch (key)
                {
                    case "名称": current.Name = value; break;
                    case "启用": current.Enabled = value is "是" or "true" or "True" or "1"; break;
                    case "备注": current.Note = value; break;
                    case "功率传感器": current.PowerSensorName = value; break;
                    case "采样次数": if (int.TryParse(value, out var s)) current.Samples = s; break;
                    case "每点等待": if (int.TryParse(value, out var w)) current.SettleMs = w; break;
                    case "速度": if (double.TryParse(value, out var sp)) current.SpeedPps = sp; break;
                    case "最大轮数": if (int.TryParse(value, out var r)) current.MaxRounds = r; break;
                    case "收敛阈值": if (double.TryParse(value, out var t)) current.ToleranceDb = t; break;
                    case "二次爬山阈值": if (double.TryParse(value, out var sc)) current.SecondClimbThresholdDb = sc; break;
                    case "突变剔除": if (double.TryParse(value, out var j)) current.JumpRejectDb = j; break;
                    case "记录CSV": current.LogCsv = value is "是" or "true" or "True" or "1"; break;
                    case "回耦合位置": current.UseCouplingPosition = value is "是" or "true" or "True" or "1"; break;
                    case "耦合位置名": current.CouplingPositionName = value; break;
                }
            }
        }
        catch
        {
            // 读不出来用默认
        }

        list.RemoveAll(p => string.IsNullOrWhiteSpace(p.Name));
        return list;
    }

    public void Save(IEnumerable<AutoCoupleProfile> profiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 自动耦合（功率爬山）");
        sb.AppendLine("; 参考原工程「爬山」：逐轴扫峰/回最佳；这里是自适应步长（粗扫+三点抛物线收缩）");
        sb.AppendLine();

        var index = 0;
        foreach (var p in profiles)
        {
            index++;
            sb.AppendLine($"[自动耦合{index}]");
            sb.AppendLine($"名称={p.Name}");
            sb.AppendLine($"启用={(p.Enabled ? "是" : "否")}");
            sb.AppendLine($"备注={p.Note}");
            sb.AppendLine($"功率传感器={p.PowerSensorName}");
            sb.AppendLine($"采样次数={p.Samples}");
            sb.AppendLine($"每点等待={p.SettleMs}");
            sb.AppendLine($"速度={p.SpeedPps:0.####}");
            sb.AppendLine($"最大轮数={p.MaxRounds}");
            sb.AppendLine($"收敛阈值={p.ToleranceDb:0.####}");
            sb.AppendLine($"二次爬山阈值={p.SecondClimbThresholdDb:0.####}");
            sb.AppendLine($"突变剔除={p.JumpRejectDb:0.####}");
            sb.AppendLine($"记录CSV={(p.LogCsv ? "是" : "否")}");
            sb.AppendLine($"回耦合位置={(p.UseCouplingPosition ? "是" : "否")}");
            sb.AppendLine($"耦合位置名={p.CouplingPositionName}");

            for (var i = 0; i < p.Axes.Count; i++)
            {
                var axis = p.Axes[i];
                sb.AppendLine($"轴{i + 1}={axis.Name}|{axis.Range:0.####}|{axis.Step:0.####}|{axis.MinStep:0.####}" +
                              (axis.Enabled ? "" : "|停用"));
            }

            sb.AppendLine();
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }
}

/// <summary>AutoCouple.ini 的进程内缓存。</summary>
public static class AutoCoupleHub
{
    private static readonly object Gate = new();
    private static readonly AutoCoupleStore Store = new();
    private static IReadOnlyList<AutoCoupleProfile> _profiles = Load();

    public static string ConfigPath => Store.Path;

    public static IReadOnlyList<AutoCoupleProfile> Profiles
    {
        get
        {
            lock (Gate)
                return _profiles;
        }
    }

    public static AutoCoupleProfile? Find(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? null
            : Profiles.FirstOrDefault(p => string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static void Update(IEnumerable<AutoCoupleProfile> profiles)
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

    private static IReadOnlyList<AutoCoupleProfile> Load()
    {
        try
        {
            return Store.Load();
        }
        catch
        {
            return Array.Empty<AutoCoupleProfile>();
        }
    }
}

/// <summary>自动耦合日志与 CSV（Logs\AutoCouple.log、Logs\AutoCouple\*.csv）。</summary>
public static class AutoCoupleLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("AutoCouple");

    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "AutoCouple.log");

    public static string DataDirectory => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "AutoCouple");

    public static void Write(string message) => Log.Info(message);

    /// <summary>把爬山过程写成 CSV，返回路径。</summary>
    public static string SaveCsv(string profileName, IEnumerable<AutoCoupleStep> steps)
    {
        try
        {
            Directory.CreateDirectory(DataDirectory);
            var safe = string.Join("_", (profileName ?? "自动耦合").Split(System.IO.Path.GetInvalidFileNameChars()));
            var path = System.IO.Path.Combine(DataDirectory, $"{DateTime.Now:yyyyMMdd-HHmmss}-{safe}.csv");

            var sb = new StringBuilder();
            sb.AppendLine("轮次,轮次文字,轴,起始位置,最佳位置,爬前功率dB,爬后功率dB,提升dB");
            foreach (var step in steps)
                sb.AppendLine(step.ToCsvLine());

            AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(
                path, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            return path;
        }
        catch
        {
            return "";
        }
    }
}
