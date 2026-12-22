using System.IO;
using System.Text;
using AwgWpf.Beam;
using AwgWpf.Motor;

namespace AwgWpf.Coupling;

/// <summary>找最小光斑时用哪个光斑指标当判据。</summary>
public enum BeamSpotMetric
{
    /// <summary>13.5% Clip 宽度（和光斑仪页面「Clip」列一致）—— 默认。</summary>
    ClipWidth = 0,

    /// <summary>4σ 宽度（高斯近似下等于 Clip 宽度，但不受 Clip 电平设置影响）。</summary>
    FourSigma = 1,

    /// <summary>高斯拟合直径（只有拟合成功时有效）。</summary>
    Gaussian = 2
}

public static class BeamSpotMetrics
{
    /// 判据「光斑宽度 Clip 13.5%」的界面文本。
    public const string ClipText = "光斑宽度(Clip 13.5%)";
    /// 判据「4σ 宽度」的界面文本。
    public const string FourSigmaText = "4σ 宽度";
    /// 判据「高斯拟合直径」的界面文本。
    public const string GaussianText = "高斯拟合直径";

    public static IReadOnlyList<string> All { get; } = new[] { ClipText, FourSigmaText, GaussianText };

    /// 把枚举值转成界面显示文本。
    public static string ToText(BeamSpotMetric metric) => metric switch
    {
        BeamSpotMetric.FourSigma => FourSigmaText,
        BeamSpotMetric.Gaussian => GaussianText,
        _ => ClipText
    };

    /// 从界面文本解析回枚举值（无法识别时用默认值）。
    public static BeamSpotMetric Parse(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Contains("4σ", StringComparison.Ordinal) || value.Contains("sigma", StringComparison.OrdinalIgnoreCase))
            return BeamSpotMetric.FourSigma;
        if (value.Contains("高斯", StringComparison.Ordinal) || value.Contains("gauss", StringComparison.OrdinalIgnoreCase))
            return BeamSpotMetric.Gaussian;
        return BeamSpotMetric.ClipWidth;
    }
}

/// <summary>
/// 「找最小光斑」的一个方案：沿着某根轴（通常是 Z，即调焦轴）扫一段，找光斑最小的位置。
/// <para>
/// 原理：光斑最小 = 焦点位置。把扫描轴走到某个坐标、等稳定、读光斑仪，
/// 用「宽度最小」当判据；粗扫找谷 → 细扫细化 → 转到最小点。
/// </para>
/// </summary>
public sealed class BeamSpotProfile
{
    /// 名称。
    public string Name { get; set; } = "";

    /// 是否启用。
    public bool Enabled { get; set; } = true;

    /// 备注说明。
    public string Note { get; set; } = "";

    /// <summary>判据：看哪个光斑指标（越小越好）。</summary>
    public BeamSpotMetric Metric { get; set; } = BeamSpotMetric.ClipWidth;

    /// <summary>扫描轴（绝对定位的那根，通常是 Z）。</summary>
    public string AxisName { get; set; } = "输入Z";

    /// <summary>第二根扫描轴（可空）。填了就两根交替扫（先轴1 再轴2，每轮各扫一次）。</summary>
    public string Axis2Name { get; set; } = "";

    /// <summary>交替扫的轮数（只对两轴有意义）。</summary>
    public int Rounds { get; set; } = 2;

    /// <summary>粗扫范围：以起点为中心，正负各扫这么多（轴单位 μm / 度）。</summary>
    public double Range { get; set; } = 300;

    /// <summary>粗扫步距（轴单位）。</summary>
    public double Step { get; set; } = 20;

    /// <summary>细扫范围：以粗扫谷位为中心，正负各扫这么多。</summary>
    public double FineRange { get; set; } = 30;

    /// <summary>细扫步距。</summary>
    public double FineStep { get; set; } = 5;

    /// <summary>扫描速度（pps）。</summary>
    public double SpeedPps { get; set; } = 3000;

    /// <summary>每点停多久再读（ms）—— 机构停稳 + 光斑仪刷新都要时间，给 100~200 比较稳。</summary>
    public int SettleMs { get; set; } = 150;

    /// <summary>每点取几帧取中值（1 = 单帧最快；光斑仪噪声大就给 3）。</summary>
    public int Frames { get; set; } = 1;

    /// <summary>收敛判据：细扫最小宽度比粗扫只小这么多（μm）就不再扫一轮。</summary>
    public double Tolerance { get; set; } = 0.5;

    /// <summary>光斑宽度超过这个值就当“没光/异常”，那个点不参与找谷（0 = 不判）。</summary>
    public double MaxWidth { get; set; }

    /// <summary>细扫完是否再复核一点（读一次最小点的值，写进日志）。</summary>
    public bool Verify { get; set; } = true;

    /// <summary>扫描结束后把扫描轴退回起点（无论成功失败）—— 夹着工件时建议勾。</summary>
    public bool RestoreOnFinish { get; set; }

    /// <summary>超时（秒）。</summary>
    public double TimeoutSeconds { get; set; } = 180;

    /// <summary>
    /// 扫描方向：+1 = 先从负端往正端扫；-1 = 反过来。
    /// 同一台机固定一个方向，曲线形状不会因为反向的间隙/回差而变。
    /// </summary>
    public int Direction { get; set; } = 1;

    /// 判据的中文显示文本。
    public string MetricText => BeamSpotMetrics.ToText(Metric);

    /// 深拷贝。
    public BeamSpotProfile Clone() => (BeamSpotProfile)MemberwiseClone();

    public static BeamSpotProfile CreateDefault(int index) => new()
    {
        Name = $"光斑方案{Math.Max(1, index)}",
        Enabled = true,
        Metric = BeamSpotMetric.ClipWidth,
        AxisName = "输入Z",
        Axis2Name = "",
        Rounds = 2,
        Range = 300,
        Step = 20,
        FineRange = 30,
        FineStep = 5,
        SpeedPps = 3000,
        SettleMs = 150,
        Frames = 1,
        Tolerance = 0.5,
        Verify = true,
        RestoreOnFinish = false,
        TimeoutSeconds = 180,
        Direction = 1
    };

    public bool HasAxis2 => !string.IsNullOrWhiteSpace(Axis2Name);

    /// <summary>
    /// 粗扫点数（两端都算），±Range、步距 Step。
    /// </summary>
    public int StepCount => Step > 0 ? (int)Math.Floor(2 * Range / Step + 1e-9) + 1 : 0;

    /// 生成可读的描述文本。
    public string Describe()
        => $"{AxisName}{(HasAxis2 ? " + " + Axis2Name : "")} 判据「{MetricText}」，" +
           $"粗扫 ±{Range:0.###}/{Step:0.###}（{StepCount} 点），" +
           $"细扫 ±{FineRange:0.###}/{FineStep:0.###}，速度 {SpeedPps:0} pps，" +
           $"停留 {SettleMs}ms×{Frames} 帧，收敛 {Tolerance:0.###}";

    public string Summary => Describe();

    /// 启用状态的中文文本。
    public string StateText => Enabled ? "启用" : "停用";

    /// 界面提示文本（方案摘要）。
    public string Tooltip => $"{Name}\n{Describe()}" + (string.IsNullOrWhiteSpace(Note) ? "" : $"\n{Note}");
}

/// <summary>BeamSpot.ini 读写（一个 [光斑N] 段 = 一个找最小光斑方案）。</summary>
public sealed class BeamSpotStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public BeamSpotStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("BeamSpot.ini");

    public List<BeamSpotProfile> Load()
    {
        var list = new List<BeamSpotProfile>();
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

        BeamSpotProfile? current = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                current = new BeamSpotProfile();
                list.Add(current);
                continue;
            }

            var index = line.IndexOf('=');
            if (current is null || index <= 0)
                continue;

            Apply(current, line[..index].Trim(), line[(index + 1)..].Trim());
        }

        list.RemoveAll(p => string.IsNullOrWhiteSpace(p.Name));
        return list;
    }

    public void Save(IEnumerable<BeamSpotProfile> profiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 找最小光斑方案（耦合设置 → 找最小光斑设置）");
        sb.AppendLine("; 做法：沿扫描轴（一般 Z）走一段，每点读光斑仪，光斑宽度最小处 = 焦点 = 光斑最小");
        sb.AppendLine("; 判据 = 光斑宽度(Clip 13.5%) / 4σ 宽度 / 高斯拟合直径，都是“越小越好”");
        sb.AppendLine("; 一个 [光斑N] 段 = 一个方案；流程里用「找最小光斑」+ 方案名引用");
        sb.AppendLine("; 长度单位 = 轴单位（直线轴 μm / 旋转轴 度）；宽度单位 = μm");
        sb.AppendLine();

        var index = 0;
        foreach (var p in profiles)
        {
            index++;
            sb.AppendLine($"[光斑{index}]");
            sb.AppendLine($"名称={p.Name}");
            sb.AppendLine($"启用={(p.Enabled ? "是" : "否")}");
            sb.AppendLine($"备注={p.Note}");
            sb.AppendLine($"判据={p.MetricText}");
            sb.AppendLine($"扫描轴={p.AxisName}");
            sb.AppendLine($"扫描轴2={p.Axis2Name}");
            sb.AppendLine($"轮数={p.Rounds}");
            sb.AppendLine($"扫描范围={F(p.Range)}");
            sb.AppendLine($"扫描步距={F(p.Step)}");
            sb.AppendLine($"细扫范围={F(p.FineRange)}");
            sb.AppendLine($"细扫步距={F(p.FineStep)}");
            sb.AppendLine($"扫描速度={F(p.SpeedPps)}");
            sb.AppendLine($"停留毫秒={p.SettleMs}");
            sb.AppendLine($"取帧数={p.Frames}");
            sb.AppendLine($"收敛={F(p.Tolerance)}");
            sb.AppendLine($"最大宽度={F(p.MaxWidth)}");
            sb.AppendLine($"复核={(p.Verify ? "是" : "否")}");
            sb.AppendLine($"结束回起点={(p.RestoreOnFinish ? "是" : "否")}");
            sb.AppendLine($"超时秒={F(p.TimeoutSeconds)}");
            sb.AppendLine($"扫描方向={(p.Direction >= 0 ? "正" : "反")}");
            sb.AppendLine();
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static string F(double value) => value.ToString("0.####");

    private static void Apply(BeamSpotProfile p, string key, string value)
    {
        switch (key)
        {
            case "名称":
                p.Name = value;
                break;
            case "启用":
                p.Enabled = value is "是" or "true" or "True" or "1";
                break;
            case "备注":
                p.Note = value;
                break;
            case "判据":
                p.Metric = BeamSpotMetrics.Parse(value);
                break;
            case "扫描轴":
                p.AxisName = value;
                break;
            case "扫描轴2":
                p.Axis2Name = value;
                break;
            case "轮数":
                if (int.TryParse(value, out var rounds)) p.Rounds = rounds;
                break;
            case "扫描范围":
                if (double.TryParse(value, out var range)) p.Range = range;
                break;
            case "扫描步距":
                if (double.TryParse(value, out var step)) p.Step = step;
                break;
            case "细扫范围":
                if (double.TryParse(value, out var fineRange)) p.FineRange = fineRange;
                break;
            case "细扫步距":
                if (double.TryParse(value, out var fineStep)) p.FineStep = fineStep;
                break;
            case "扫描速度":
                if (double.TryParse(value, out var speed)) p.SpeedPps = speed;
                break;
            case "停留毫秒":
                if (int.TryParse(value, out var settle)) p.SettleMs = settle;
                break;
            case "取帧数":
                if (int.TryParse(value, out var frames)) p.Frames = frames;
                break;
            case "收敛":
                if (double.TryParse(value, out var tol)) p.Tolerance = tol;
                break;
            case "最大宽度":
                if (double.TryParse(value, out var maxWidth)) p.MaxWidth = maxWidth;
                break;
            case "复核":
                p.Verify = value is "是" or "true" or "True" or "1";
                break;
            case "结束回起点":
                p.RestoreOnFinish = value is "是" or "true" or "True" or "1";
                break;
            case "超时秒":
                if (double.TryParse(value, out var timeout)) p.TimeoutSeconds = timeout;
                break;
            case "扫描方向":
                p.Direction = value.StartsWith('反') ? -1 : 1;
                break;
        }
    }
}

/// <summary>找最小光斑时画出来的曲线：横轴 = 扫描轴坐标，纵轴 = 光斑宽度。</summary>
public sealed record BeamSpotCurvePoint(double Position, double Width);

public sealed record BeamSpotCurve(
    string AxisName,
    string Title,
    double MaxWidth,
    IReadOnlyList<BeamSpotCurvePoint> Points,
    double BestPosition,
    double BestWidth,
    double MovedTo,
    string Note)
{
    /// 元素数量。
    public int Count => Points.Count;

    public double MinPosition => Points.Count == 0 ? 0 : Points.Min(p => p.Position);

    public double MaxPosition => Points.Count == 0 ? 0 : Points.Max(p => p.Position);

    public double MinWidth => Points.Count == 0 ? 0 : Points.Min(p => p.Width);

    public double MaxWidthValue => Points.Count == 0 ? 0 : Points.Max(p => p.Width);

    /// 扫描单边范围（μm）。
    public double Range => MaxWidthValue - MinWidth;

    public string Summary
    {
        get
        {
            if (Points.Count == 0)
                return $"{AxisName}：没有数据";

            return $"{Title}：{AxisName} {MinPosition:0.###}~{MaxPosition:0.###}，" +
                   $"光斑宽度 {MinWidth:0.###}~{MaxWidthValue:0.###}μm（变化 {Range:0.###}），" +
                   $"最小在 {BestPosition:0.###}、{BestWidth:0.###}μm";
        }
    }
}

/// <summary>曲线总线：执行侧发、界面侧收（一条曲线就够了，不用按方案区分）。</summary>
public static class BeamSpotCurveHub
{
    private static readonly object Gate = new();

    private static BeamSpotCurve? _last;

    public static event Action<BeamSpotCurve>? Updated;

    public static BeamSpotCurve? Last
    {
        get
        {
            lock (Gate)
                return _last;
        }
    }

    public static void Publish(BeamSpotCurve curve)
    {
        lock (Gate)
            _last = curve;

        try
        {
            Updated?.Invoke(curve);
        }
        catch
        {
            // 界面异常不能影响扫描
        }
    }

    public static void Clear()
    {
        lock (Gate)
            _last = null;
    }
}

/// <summary>找最小光斑的日志（Logs\BeamSpot.log，2MB 轮转）。</summary>
public static class BeamSpotLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("BeamSpot");

    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "BeamSpot.log");

    public static void Write(string message) => Log.Info(message);
}
/// <summary>BeamSpot.ini 的进程内缓存（界面和流程共用）。</summary>
public static class BeamSpotHub
{
    private static readonly object Gate = new();
    private static readonly BeamSpotStore Store = new();
    private static IReadOnlyList<BeamSpotProfile> _profiles = Load();

    public static string ConfigPath => Store.Path;

    public static IReadOnlyList<BeamSpotProfile> Profiles
    {
        get
        {
            lock (Gate)
                return _profiles;
        }
    }

    /// 取所有方案名称列表。
    public static IReadOnlyList<string> Names()
        => Profiles.Where(p => p.Enabled).Select(p => p.Name).ToArray();

    public static BeamSpotProfile? Find(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? null
            : Profiles.FirstOrDefault(p =>
                string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static void Update(IEnumerable<BeamSpotProfile> profiles)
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

    private static IReadOnlyList<BeamSpotProfile> Load()
    {
        try
        {
            return Store.Load();
        }
        catch
        {
            return Array.Empty<BeamSpotProfile>();
        }
    }
}
