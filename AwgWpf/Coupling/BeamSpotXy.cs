using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using AwgWpf.Beam;
using AwgWpf.Motion;

namespace AwgWpf.Coupling;

public enum BeamSpotXyMetric
{
    MeanDiameter = 0,
    MaxDiameter = 1,
    XDiameter = 2,
    YDiameter = 3
}

public static class BeamSpotXyMetrics
{
    /// 判据「XY 平均高斯直径」的界面文本。
    public const string MeanText = "XY平均高斯直径";
    /// 判据「XY 较大高斯直径」的界面文本。
    public const string MaxText = "XY较大高斯直径";
    /// 判据「X 方向高斯直径」的界面文本。
    public const string XText = "X方向高斯直径";
    /// 判据「Y 方向高斯直径」的界面文本。
    public const string YText = "Y方向高斯直径";

    public static IReadOnlyList<string> All { get; } = new[] { MeanText, MaxText, XText, YText };

    /// 把枚举值转成界面显示文本。
    public static string ToText(BeamSpotXyMetric metric) => metric switch
    {
        BeamSpotXyMetric.MaxDiameter => MaxText,
        BeamSpotXyMetric.XDiameter => XText,
        BeamSpotXyMetric.YDiameter => YText,
        _ => MeanText
    };

    /// 从界面文本解析回枚举值（无法识别时用默认值）。
    public static BeamSpotXyMetric Parse(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Contains("较大") || value.Contains("最大", StringComparison.Ordinal) || value.Contains("Max", StringComparison.OrdinalIgnoreCase))
            return BeamSpotXyMetric.MaxDiameter;
        if (value.Equals(XText, StringComparison.OrdinalIgnoreCase) || value.StartsWith("X方向", StringComparison.OrdinalIgnoreCase))
            return BeamSpotXyMetric.XDiameter;
        if (value.Equals(YText, StringComparison.OrdinalIgnoreCase) || value.StartsWith("Y方向", StringComparison.OrdinalIgnoreCase))
            return BeamSpotXyMetric.YDiameter;
        return BeamSpotXyMetric.MeanDiameter;
    }
}

/// <summary>
/// XY 轴找最小光斑方案。相对原工程分别的「X轴/Y轴寻找最小光斑」：
/// 1. X、Y 参数独立配置；2. 扫完整段并记录全程最小，不再遇到阈值就直接返回；
/// 3. 每点多帧取中值；4. 可多轮 XY 交替；5. 支持贴边警告/向外扩展；
/// 6. 默认停在最优点，也可勾选结束后回起点。
/// </summary>
public sealed class BeamSpotXyProfile
{
    /// 单轴扫描点数的上限。
    public const int MaxAllowedPointsPerAxis = 501;

    /// 名称。
    public string Name { get; set; } = "";
    /// 是否启用。
    public bool Enabled { get; set; } = true;
    /// 备注说明。
    public string Note { get; set; } = "";

    /// 扫描 X 轴名。
    public string XAxisName { get; set; } = "输入X";
    /// X 方向扫描单边范围（μm）。
    public double XRange { get; set; } = 15;
    /// X 方向扫描步长（μm）。
    public double XStep { get; set; } = 0.5;
    public double XSpeedPps { get; set; } = 5000;

    /// 扫描 Y 轴名。
    public string YAxisName { get; set; } = "输入Y";
    /// Y 方向扫描单边范围（μm）。
    public double YRange { get; set; } = 15;
    /// Y 方向扫描步长（μm）。
    public double YStep { get; set; } = 0.5;
    public double YSpeedPps { get; set; } = 5000;

    /// 到位稳定等待（ms）。
    public int SettleMs { get; set; } = 100;
    /// 每点采集帧数。
    public int Frames { get; set; } = 5;
    /// 判据类型。
    public BeamSpotXyMetric Metric { get; set; } = BeamSpotXyMetric.MeanDiameter;
    public double MinFitPercent { get; set; }

    /// 扫描轮数。
    public int Rounds { get; set; } = 2;
    /// 允差。
    public double Tolerance { get; set; } = 0.1;

    /// <summary>0 = 关闭。&gt;0 时达到阈值就提前结束（兼容原工程“达标即返回”的行为，但会提示可能不是全局最小）。</summary>
    public double StopAtOrBelowUm { get; set; }

    /// <summary>最优点落在扫描边界时，每次向边界外平移半个量程继续找，避免把平台边缘误认为焦点。</summary>
    public int EdgeExtendRounds { get; set; } = 1;

    /// 结束后是否回到起始位置。
    public bool RestoreStart { get; set; }
    /// 流程超时（秒）。
    public double TimeoutSeconds { get; set; } = 300;

    /// 判据的中文显示文本。
    public string MetricText => BeamSpotXyMetrics.ToText(Metric);

    public int XStepCount => StepCount(XRange, XStep);
    public int YStepCount => StepCount(YRange, YStep);

    public static int StepCount(double range, double step)
    {
        if (range <= 0 || step <= 0)
            return 0;
        return (int)Math.Ceiling(2 * range / step - 1e-9) + 1;
    }

    /// 深拷贝。
    public BeamSpotXyProfile Clone() => (BeamSpotXyProfile)MemberwiseClone();

    public static BeamSpotXyProfile CreateDefault(int index) => new()
    {
        Name = $"XY光斑方案{Math.Max(1, index)}",
        Enabled = true,
        XAxisName = "输入X",
        YAxisName = "输入Y",
        XRange = 15,
        XStep = 0.5,
        XSpeedPps = 5000,
        YRange = 15,
        YStep = 0.5,
        YSpeedPps = 5000,
        SettleMs = 100,
        Frames = 5,
        Metric = BeamSpotXyMetric.MeanDiameter,
        Rounds = 2,
        Tolerance = 0.1,
        EdgeExtendRounds = 1,
        RestoreStart = false,
        TimeoutSeconds = 300
    };

    /// 生成可读的描述文本。
    public string Describe()
        => $"X「{XAxisName}」±{XRange:0.###}/{XStep:0.###}（{XStepCount} 点，{XSpeedPps:0}pps）；" +
           $"Y「{YAxisName}」±{YRange:0.###}/{YStep:0.###}（{YStepCount} 点，{YSpeedPps:0}pps）；" +
           $"{MetricText}，{Frames} 帧中值，{Rounds} 轮，收敛 {Tolerance:0.###}μm" +
           (StopAtOrBelowUm > 0 ? $"，≤{StopAtOrBelowUm:0.###}μm 早停" : "");

    public string Summary => Describe();
    /// 启用状态的中文文本。
    public string StateText => Enabled ? "启用" : "停用";
    /// 界面提示文本（方案摘要）。
    public string Tooltip => $"{Name}\n{Describe()}" + (string.IsNullOrWhiteSpace(Note) ? "" : $"\n{Note}");
}

/// <summary>BeamSpotXY.ini（一个 [XY光斑N] 段 = 一个方案）。</summary>
public sealed class BeamSpotXyStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public BeamSpotXyStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("BeamSpotXY.ini");

    public List<BeamSpotXyProfile> Load()
    {
        var list = new List<BeamSpotXyProfile>();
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

        BeamSpotXyProfile? current = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                current = new BeamSpotXyProfile();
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

    public void Save(IEnumerable<BeamSpotXyProfile> profiles)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - XY轴找最小光斑方案（耦合设置 → XY轴找最小光斑）");
        sb.AppendLine("; X、Y 分别扫描并记录全程最小；适用于输入X/输入Y等二维找最小光斑");
        sb.AppendLine("; 一个 [XY光斑N] 段 = 一个方案；流程里用「XY轴找最小光斑」+ 方案名引用");
        sb.AppendLine();

        var index = 0;
        foreach (var p in profiles)
        {
            index++;
            sb.AppendLine($"[XY光斑{index}]");
            sb.AppendLine($"名称={p.Name}");
            sb.AppendLine($"启用={(p.Enabled ? "是" : "否")}");
            sb.AppendLine($"备注={p.Note}");
            sb.AppendLine($"X轴={p.XAxisName}");
            sb.AppendLine($"X范围={F(p.XRange)}");
            sb.AppendLine($"X步距={F(p.XStep)}");
            sb.AppendLine($"X速度={F(p.XSpeedPps)}");
            sb.AppendLine($"Y轴={p.YAxisName}");
            sb.AppendLine($"Y范围={F(p.YRange)}");
            sb.AppendLine($"Y步距={F(p.YStep)}");
            sb.AppendLine($"Y速度={F(p.YSpeedPps)}");
            sb.AppendLine($"停留毫秒={p.SettleMs}");
            sb.AppendLine($"取帧数={p.Frames}");
            sb.AppendLine($"判据={p.MetricText}");
            sb.AppendLine($"拟合度下限={F(p.MinFitPercent)}");
            sb.AppendLine($"轮数={p.Rounds}");
            sb.AppendLine($"收敛={F(p.Tolerance)}");
            sb.AppendLine($"阈值早停={F(p.StopAtOrBelowUm)}");
            sb.AppendLine($"边缘扩展次数={p.EdgeExtendRounds}");
            sb.AppendLine($"结束回起点={(p.RestoreStart ? "是" : "否")}");
            sb.AppendLine($"超时秒={F(p.TimeoutSeconds)}");
            sb.AppendLine();
        }

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static string F(double value) => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static double D(string value, double fallback = 0)
        => double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)
           || double.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out v)
            ? v : fallback;

    private static void Apply(BeamSpotXyProfile p, string key, string value)
    {
        switch (key)
        {
            case "名称": p.Name = value; break;
            case "启用": p.Enabled = value is "是" or "true" or "True" or "1"; break;
            case "备注": p.Note = value; break;
            case "X轴": p.XAxisName = value; break;
            case "X范围": p.XRange = D(value); break;
            case "X步距": p.XStep = D(value); break;
            case "X速度": p.XSpeedPps = D(value); break;
            case "Y轴": p.YAxisName = value; break;
            case "Y范围": p.YRange = D(value); break;
            case "Y步距": p.YStep = D(value); break;
            case "Y速度": p.YSpeedPps = D(value); break;
            case "停留毫秒": if (int.TryParse(value, out var settle)) p.SettleMs = settle; break;
            case "取帧数": if (int.TryParse(value, out var frames)) p.Frames = frames; break;
            case "判据": p.Metric = BeamSpotXyMetrics.Parse(value); break;
            case "拟合度下限": p.MinFitPercent = D(value); break;
            case "轮数": if (int.TryParse(value, out var rounds)) p.Rounds = rounds; break;
            case "收敛": p.Tolerance = D(value); break;
            case "阈值早停": p.StopAtOrBelowUm = D(value); break;
            case "边缘扩展次数": if (int.TryParse(value, out var edge)) p.EdgeExtendRounds = edge; break;
            case "结束回起点": p.RestoreStart = value is "是" or "true" or "True" or "1"; break;
            case "超时秒": p.TimeoutSeconds = D(value, 300); break;
        }
    }
}

public static class BeamSpotXyHub
{
    private static readonly object Gate = new();
    private static readonly BeamSpotXyStore Store = new();
    private static IReadOnlyList<BeamSpotXyProfile> _profiles = Load();

    public static string ConfigPath => Store.Path;

    public static IReadOnlyList<BeamSpotXyProfile> Profiles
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

    public static BeamSpotXyProfile? Find(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? null
            : Profiles.FirstOrDefault(p =>
                string.Equals(p.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));

    public static void Update(IEnumerable<BeamSpotXyProfile> profiles)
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

    private static IReadOnlyList<BeamSpotXyProfile> Load()
    {
        try
        {
            return Store.Load();
        }
        catch
        {
            return Array.Empty<BeamSpotXyProfile>();
        }
    }
}

public readonly record struct BeamSpotXySample(
    double DiameterX,
    double DiameterY,
    double FitX,
    double FitY,
    double Peak,
    double CentroidX,
    double CentroidY)
{
    public bool IsValid
        => double.IsFinite(DiameterX) && DiameterX > 0
           && double.IsFinite(DiameterY) && DiameterY > 0;

    public double ValueOf(BeamSpotXyMetric metric) => metric switch
    {
        BeamSpotXyMetric.MaxDiameter => Math.Max(DiameterX, DiameterY),
        BeamSpotXyMetric.XDiameter => DiameterX,
        BeamSpotXyMetric.YDiameter => DiameterY,
        _ => (DiameterX + DiameterY) / 2.0
    };
}

public sealed record BeamSpotXyPoint(
    double Position,
    double Value,
    double DiameterX,
    double DiameterY,
    double FitX,
    double FitY,
    double Peak);

public sealed record BeamSpotXyAxisScan(
    string AxisName,
    double StartCenter,
    double Range,
    double Step,
    bool AtEdge,
    bool EarlyStopped,
    double BestPosition,
    double BestValue,
    IReadOnlyList<BeamSpotXyPoint> Points);

public sealed record BeamSpotXyResult(
    bool Ok,
    string Message,
    double StartX,
    double StartY,
    double BestX,
    double BestY,
    double FinalX,
    double FinalY,
    double? StartValue,
    double? FinalValue,
    int Rounds,
    IReadOnlyList<BeamSpotXyAxisScan> Scans,
    long ElapsedMs)
{
    public static BeamSpotXyResult Fail(string message, long elapsedMs = 0)
        => new(false, message, double.NaN, double.NaN, double.NaN, double.NaN,
            double.NaN, double.NaN, null, null, 0, Array.Empty<BeamSpotXyAxisScan>(), elapsedMs);
}

public interface IBeamSpotXyIo
{
    Task MoveAxisToAsync(string axisName, double target, double speedPps, CancellationToken ct);
    Task<double?> ReadAxisPositionAsync(string axisName, CancellationToken ct);
    Task<BeamSpotXySample?> ReadSpotAsync(CancellationToken ct);
}

public static class BeamSpotXyResultHub
{
    private static readonly object Gate = new();
    private static BeamSpotXyResult? _last;

    public static event Action<BeamSpotXyResult>? Updated;

    public static BeamSpotXyResult? Last
    {
        get
        {
            lock (Gate)
                return _last;
        }
    }

    public static void Publish(BeamSpotXyResult result)
    {
        lock (Gate)
            _last = result;
        Updated?.Invoke(result);
    }
}

public static class BeamSpotXyLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log =
        AwgWpf.Infrastructure.Logging.Log.For("BeamSpotXY");

    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "BeamSpotXY.log");
    public static void Write(string message) => Log.Info(message);
}

/// <summary>
/// XY 轴找最小光斑执行器。核心算法不直接依赖硬件，便于离线用假 IO 验证。
/// </summary>
public static class BeamSpotXyRunner
{
    public static async Task<BeamSpotXyResult> RunAsync(
        BeamSpotXyProfile profile,
        IProgress<string>? progress = null,
        CancellationToken ct = default,
        IBeamSpotXyIo? io = null,
        Func<string, AwgWpf.Motor.AxisConfig?>? findAxis = null)
    {
        var watch = Stopwatch.StartNew();
        var name = string.IsNullOrWhiteSpace(profile.Name) ? "（未命名）" : profile.Name;
        var usingHardware = io is null;

        BeamSpotXyResult Fail(string message)
        {
            BeamSpotXyLog.Write($"!!! {message}");
            var result = BeamSpotXyResult.Fail(message, watch.ElapsedMilliseconds);
            BeamSpotXyResultHub.Publish(result);
            return result;
        }

        if (!MachineOperationCoordinator.TryAcquire("XY轴找最小光斑", MachineOperationKind.Automation,
                out var operation, out var busyReason))
            return Fail(busyReason);
        using var operationScope = operation!;

        if (!profile.Enabled)
            return Fail($"方案「{name}」已停用");
        if (string.IsNullOrWhiteSpace(profile.XAxisName) || string.IsNullOrWhiteSpace(profile.YAxisName))
            return Fail($"方案「{name}」必须同时选择 X 轴和 Y 轴");
        if (string.Equals(profile.XAxisName.Trim(), profile.YAxisName.Trim(), StringComparison.OrdinalIgnoreCase))
            return Fail($"方案「{name}」的 X 轴和 Y 轴不能是同一根轴");
        findAxis ??= BeamSpotRunner.FindAxis;
        if (findAxis(profile.XAxisName) is null)
            return Fail($"方案「{name}」的 X 轴「{profile.XAxisName}」不在 Motor.ini 中");
        if (findAxis(profile.YAxisName) is null)
            return Fail($"方案「{name}」的 Y 轴「{profile.YAxisName}」不在 Motor.ini 中");
        if (profile.XRange <= 0 || profile.XStep <= 0 || profile.XSpeedPps <= 0)
            return Fail($"方案「{name}」的 X 范围/步距/速度必须大于 0");
        if (profile.YRange <= 0 || profile.YStep <= 0 || profile.YSpeedPps <= 0)
            return Fail($"方案「{name}」的 Y 范围/步距/速度必须大于 0");
        if (profile.XStepCount > BeamSpotXyProfile.MaxAllowedPointsPerAxis)
            return Fail($"方案「{name}」X 轴要扫 {profile.XStepCount} 点，超过上限 {BeamSpotXyProfile.MaxAllowedPointsPerAxis}；请增大步距或减小范围");
        if (profile.YStepCount > BeamSpotXyProfile.MaxAllowedPointsPerAxis)
            return Fail($"方案「{name}」Y 轴要扫 {profile.YStepCount} 点，超过上限 {BeamSpotXyProfile.MaxAllowedPointsPerAxis}；请增大步距或减小范围");

        if (usingHardware && !BeamProfilerHub.Service.IsConnected)
            return Fail("光斑仪没连上：请先在「光束分析」页连接 BP209 或勾选自动连接");

        io ??= new HardwareBeamSpotXyIo();
        var speedX = Math.Max(10, profile.XSpeedPps);
        var speedY = Math.Max(10, profile.YSpeedPps);
        var settle = Math.Clamp(profile.SettleMs, 0, 3000);
        var frames = Math.Clamp(profile.Frames, 1, 15);
        var rounds = Math.Clamp(profile.Rounds, 1, 6);
        var edgeRounds = Math.Clamp(profile.EdgeExtendRounds, 0, 3);
        var tolerance = Math.Max(0, profile.Tolerance);
        var deadline = TimeSpan.FromSeconds(Math.Max(30, profile.TimeoutSeconds));
        var scans = new List<BeamSpotXyAxisScan>();

        var xStart = await io.ReadAxisPositionAsync(profile.XAxisName, ct).ConfigureAwait(false);
        if (xStart is null)
            return Fail($"读不到 X 轴「{profile.XAxisName}」当前位置");
        var yStart = await io.ReadAxisPositionAsync(profile.YAxisName, ct).ConfigureAwait(false);
        if (yStart is null)
            return Fail($"读不到 Y 轴「{profile.YAxisName}」当前位置");

        var startX = xStart.Value;
        var startY = yStart.Value;
        var bestX = startX;
        var bestY = startY;
        var startSample = await ReadRobustAsync(profile, io, frames, ct).ConfigureAwait(false);
        var startValue = startSample is null ? (double?)null : startSample.Value.ValueOf(profile.Metric);
        var previousValue = startValue ?? double.PositiveInfinity;
        var finishedRounds = 0;
        double? lastValue = startValue;

        BeamSpotXyLog.Write($"=== XY找最小光斑「{name}」开始：{profile.Describe()} ===");
        BeamSpotXyLog.Write($"   起点 X={startX:0.####}，Y={startY:0.####}，起点判据值={(startValue is null ? "读不到" : $"{startValue:0.####}μm")}");

        Task WaitSettleAsync() => settle > 0 ? Task.Delay(settle, ct) : Task.CompletedTask;

        async Task<BeamSpotXySample?> MeasureAsync(CancellationToken token)
        {
            var sample = await ReadRobustAsync(profile, io, frames, token).ConfigureAwait(false);
            if (sample is null)
                return null;
            if (!sample.Value.IsValid)
                return null;

            var fitX = NormalizeFitPercent(sample.Value.FitX);
            var fitY = NormalizeFitPercent(sample.Value.FitY);
            if (profile.MinFitPercent > 0)
            {
                if (fitX > 0 && fitX < profile.MinFitPercent)
                    return null;
                if (fitY > 0 && fitY < profile.MinFitPercent)
                    return null;
            }
            return sample;
        }

        async Task<(bool Ok, string Error, BeamSpotXyAxisScan? Scan)> ScanAxisAsync(
            string axisName,
            string label,
            double center,
            double range,
            double configuredStep,
            double speed,
            CancellationToken token)
        {
            var points = new List<BeamSpotXyPoint>();
            var seenPositions = new HashSet<string>(StringComparer.Ordinal);
            var currentCenter = center;
            var currentRange = range;
            var filtered = 0;
            var earlyStopped = false;
            var atEdge = false;

            async Task<bool> ScanSegmentAsync(double segmentCenter, double segmentRange, CancellationToken c)
            {
                var intervals = Math.Max(1, (int)Math.Ceiling(2 * segmentRange / Math.Max(configuredStep, 1e-9) - 1e-9));
                var effectiveStep = 2 * segmentRange / intervals;
                for (var i = 0; i <= intervals; i++)
                {
                    c.ThrowIfCancellationRequested();
                    if (MotionHub.IsEmergencyStop)
                        throw new InvalidOperationException("软件急停已生效");
                    if (watch.Elapsed > deadline)
                        throw new TimeoutException($"超过 {deadline.TotalSeconds:0} 秒仍未完成");

                    var target = segmentCenter - segmentRange + i * effectiveStep;
                    var key = target.ToString("0.######", CultureInfo.InvariantCulture);
                    if (!seenPositions.Add(key))
                        continue;

                    progress?.Report($"{label}：{axisName} {target:0.###}（{points.Count + 1} 点）");
                    await io.MoveAxisToAsync(axisName, target, speed, c).ConfigureAwait(false);
                    await WaitSettleAsync().ConfigureAwait(false);
                    var sample = await MeasureAsync(c).ConfigureAwait(false);
                    if (sample is null || !sample.Value.IsValid)
                    {
                        filtered++;
                        BeamSpotXyLog.Write($"   {label} {axisName}={target:0.####}：光斑无效，跳过");
                        continue;
                    }

                    var s = sample.Value;
                    var value = s.ValueOf(profile.Metric);
                    points.Add(new BeamSpotXyPoint(target, value, s.DiameterX, s.DiameterY, s.FitX, s.FitY, s.Peak));
                    if (profile.StopAtOrBelowUm > 0 && value <= profile.StopAtOrBelowUm)
                    {
                        earlyStopped = true;
                        BeamSpotXyLog.Write($"   {label} {axisName}={target:0.####}：{value:0.####}μm ≤ 阈值 {profile.StopAtOrBelowUm:0.####}μm，按设置提前结束（可能不是全局最小）");
                        break;
                    }
                }

                if (points.Count == 0)
                    return false;

                var best = points.MinBy(p => p.Value)!;
                atEdge = Math.Abs(best.Position - (segmentCenter - segmentRange)) <= effectiveStep * 0.51
                         || Math.Abs(best.Position - (segmentCenter + segmentRange)) <= effectiveStep * 0.51;
                return true;
            }

            if (!await ScanSegmentAsync(currentCenter, currentRange, token).ConfigureAwait(false))
                return (false, $"{axisName} 没有任何有效光斑（过滤 {filtered} 点：检查光强、拟合度下限或光斑仪）", null);

            for (var ext = 1; !earlyStopped && atEdge && ext <= edgeRounds; ext++)
            {
                var bestNow = points.MinBy(p => p.Value)!;
                var direction = bestNow.Position >= currentCenter ? 1 : -1;
                var nextCenter = currentCenter + direction * currentRange;
                BeamSpotXyLog.Write($"   {label} {axisName} 最优点贴边（{bestNow.Position:0.####}），向{(direction > 0 ? "正" : "负")}方向扩展第 {ext}/{edgeRounds} 次：中心 {nextCenter:0.####} ±{currentRange:0.###}");
                currentCenter = nextCenter;
                await ScanSegmentAsync(currentCenter, currentRange, token).ConfigureAwait(false);
            }

            if (points.Count == 0)
                return (false, $"{axisName} 扩展后仍没有有效光斑（过滤 {filtered} 点）", null);

            var best = points.MinBy(p => p.Value)!;
            var lastBoundary = currentCenter - currentRange;
            var lastBoundaryHigh = currentCenter + currentRange;
            var spanStep = 2 * currentRange / Math.Max(1, Math.Ceiling(2 * currentRange / configuredStep - 1e-9));
            atEdge = Math.Abs(best.Position - lastBoundary) <= spanStep * 0.51
                     || Math.Abs(best.Position - lastBoundaryHigh) <= spanStep * 0.51;

            BeamSpotXyLog.Write($"   {label} {axisName} 完成：有效 {points.Count} 点，过滤 {filtered} 点；最小 {best.Value:0.####}μm @ {best.Position:0.####}" +
                                (atEdge ? "（仍贴边，建议加大范围）" : "") +
                                (earlyStopped ? "（已按阈值早停）" : ""));

            return (true, "", new BeamSpotXyAxisScan(
                axisName, center, range, configuredStep, atEdge, earlyStopped,
                best.Position, best.Value, points));
        }

        try
        {
            for (var round = 1; round <= rounds; round++)
            {
                ct.ThrowIfCancellationRequested();
                if (watch.Elapsed > deadline)
                    return Fail($"方案「{name}」超时（{deadline.TotalSeconds:0} 秒）");

                progress?.Report($"第 {round}/{rounds} 轮：扫描 X「{profile.XAxisName}」");
                var xScan = await ScanAxisAsync(profile.XAxisName, $"第{round}轮 X", bestX,
                    profile.XRange, profile.XStep, speedX, ct).ConfigureAwait(false);
                if (!xScan.Ok || xScan.Scan is null)
                    return Fail(xScan.Error);
                scans.Add(xScan.Scan);
                bestX = xScan.Scan.BestPosition;
                await io.MoveAxisToAsync(profile.XAxisName, bestX, speedX, ct).ConfigureAwait(false);
                BeamSpotXyLog.Write($"   第 {round}/{rounds} 轮：X 移到最佳 {bestX:0.####}（{xScan.Scan.BestValue:0.####}μm）");

                if (xScan.Scan.EarlyStopped)
                {
                    lastValue = xScan.Scan.BestValue;
                    finishedRounds = round;
                    return await FinishAsync(early: true).ConfigureAwait(false);
                }

                progress?.Report($"第 {round}/{rounds} 轮：扫描 Y「{profile.YAxisName}」");
                var yScan = await ScanAxisAsync(profile.YAxisName, $"第{round}轮 Y", bestY,
                    profile.YRange, profile.YStep, speedY, ct).ConfigureAwait(false);
                if (!yScan.Ok || yScan.Scan is null)
                    return Fail(yScan.Error);
                scans.Add(yScan.Scan);
                bestY = yScan.Scan.BestPosition;
                await io.MoveAxisToAsync(profile.YAxisName, bestY, speedY, ct).ConfigureAwait(false);
                BeamSpotXyLog.Write($"   第 {round}/{rounds} 轮：Y 移到最佳 {bestY:0.####}（{yScan.Scan.BestValue:0.####}μm）");

                lastValue = yScan.Scan.BestValue;
                finishedRounds = round;
                var improvement = previousValue - lastValue.Value;
                BeamSpotXyLog.Write($"   第 {round}/{rounds} 轮完成：X={bestX:0.####}，Y={bestY:0.####}，{lastValue:0.####}μm，改善 {improvement:0.####}μm");

                if (yScan.Scan.EarlyStopped)
                    return await FinishAsync(early: true).ConfigureAwait(false);

                if (round > 1 && improvement < tolerance)
                    break;
                previousValue = lastValue.Value;
            }

            return await FinishAsync(early: false).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            BeamSpotXyLog.Write($"=== XY找最小光斑「{name}」已取消（{watch.ElapsedMilliseconds}ms） ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: false).ConfigureAwait(false);
            return BeamSpotXyResult.Fail($"XY找最小光斑「{name}」已取消", watch.ElapsedMilliseconds);
        }
        catch (Exception ex)
        {
            BeamSpotXyLog.Write($"=== XY找最小光斑「{name}」异常：{ex.GetType().Name} - {ex.Message} ===");
            if (usingHardware)
                await MotionStopCoordinator.StopAllImmediateAsync(emergency: true).ConfigureAwait(false);
            return BeamSpotXyResult.Fail($"XY找最小光斑「{name}」异常：{ex.GetType().Name} - {ex.Message}", watch.ElapsedMilliseconds);
        }

        async Task<BeamSpotXyResult> FinishAsync(bool early)
        {
            ct.ThrowIfCancellationRequested();
            await io!.MoveAxisToAsync(profile.XAxisName, bestX, speedX, CancellationToken.None).ConfigureAwait(false);
            await io.MoveAxisToAsync(profile.YAxisName, bestY, speedY, CancellationToken.None).ConfigureAwait(false);
            var verify = await MeasureAsync(CancellationToken.None).ConfigureAwait(false);
            if (verify is not null)
                lastValue = verify.Value.ValueOf(profile.Metric);

            var finalX = bestX;
            var finalY = bestY;
            var restoreNote = "";
            if (profile.RestoreStart)
            {
                await io.MoveAxisToAsync(profile.YAxisName, startY, speedY, CancellationToken.None).ConfigureAwait(false);
                await io.MoveAxisToAsync(profile.XAxisName, startX, speedX, CancellationToken.None).ConfigureAwait(false);
                finalX = startX;
                finalY = startY;
                restoreNote = "，已回起点";
            }

            var edgeAxes = scans.Where(s => s.AtEdge).Select(s => s.AxisName).Distinct().ToList();
            var edgeNote = edgeAxes.Count > 0 ? $"；注意：{string.Join("/", edgeAxes)} 最优点仍贴边，建议加大范围" : "";
            var earlyNote = early ? $"；已按阈值 {profile.StopAtOrBelowUm:0.###}μm 早停，可能不是全局最小" : "";
            var message = $"XY找最小光斑「{name}」完成：X {startX:0.####}→{bestX:0.####}，Y {startY:0.####}→{bestY:0.####}，" +
                          $"判据 {(startValue is null ? "—" : $"{startValue:0.###}")}→{(lastValue is null ? "—" : $"{lastValue.Value:0.###}")}μm，" +
                          $"{finishedRounds} 轮{restoreNote}{earlyNote}{edgeNote}，用时 {watch.ElapsedMilliseconds}ms";
            BeamSpotXyLog.Write($"=== {message} ===");
            var result = new BeamSpotXyResult(
                true, message, startX, startY, bestX, bestY, finalX, finalY,
                startValue, lastValue, finishedRounds, scans.ToList(), watch.ElapsedMilliseconds);
            BeamSpotXyResultHub.Publish(result);
            return result;
        }
    }

    private static async Task<BeamSpotXySample?> ReadRobustAsync(
        BeamSpotXyProfile profile,
        IBeamSpotXyIo io,
        int frames,
        CancellationToken ct)
    {
        var valid = new List<BeamSpotXySample>(frames);
        for (var i = 0; i < frames; i++)
        {
            ct.ThrowIfCancellationRequested();
            var sample = await io.ReadSpotAsync(ct).ConfigureAwait(false);
            if (sample is { IsValid: true } s)
                valid.Add(s);
            if (i < frames - 1)
                await Task.Delay(30, ct).ConfigureAwait(false);
        }

        if (valid.Count == 0)
            return null;

        return new BeamSpotXySample(
            CouplingMath.Median(valid.Select(s => s.DiameterX)),
            CouplingMath.Median(valid.Select(s => s.DiameterY)),
            CouplingMath.Median(valid.Select(s => s.FitX)),
            CouplingMath.Median(valid.Select(s => s.FitY)),
            CouplingMath.Median(valid.Select(s => s.Peak)),
            CouplingMath.Median(valid.Select(s => s.CentroidX)),
            CouplingMath.Median(valid.Select(s => s.CentroidY)));
    }

    private static double NormalizeFitPercent(double raw)
    {
        if (!double.IsFinite(raw) || raw <= 0)
            return 0;
        return raw <= 1.0 ? raw * 100 : raw;
    }

    private sealed class HardwareBeamSpotXyIo : IBeamSpotXyIo
    {
        public async Task MoveAxisToAsync(string axisName, double target, double speedPps, CancellationToken ct)
        {
            var axis = BeamSpotRunner.FindAxis(axisName)
                       ?? throw new InvalidOperationException($"轴「{axisName}」不在 Motor.ini 中");
            await WaitIdleAsync(axis.Key, ct).ConfigureAwait(false);

            var current = await ReadAxisPositionAsync(axisName, ct).ConfigureAwait(false);
            if (current is not null && Math.Abs(target - current.Value) < 0.25)
                return;

            var result = await MotionHub.Service.MoveToAsync(
                axis.Key, target, Math.Max(10, speedPps), ct, blockOnLimit: true).ConfigureAwait(false);
            if (!result.Success)
                throw new InvalidOperationException(result.Message);

            await WaitIdleAsync(axis.Key, ct).ConfigureAwait(false);
        }

        public async Task<double?> ReadAxisPositionAsync(string axisName, CancellationToken ct)
        {
            var axis = BeamSpotRunner.FindAxis(axisName);
            if (axis is null)
                return null;
            var (ok, position) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(false);
            return ok ? position : null;
        }

        public async Task<BeamSpotXySample?> ReadSpotAsync(CancellationToken ct)
        {
            var service = BeamProfilerHub.Service;
            if (!service.IsConnected)
                return null;

            var slit = Math.Max(1, BeamProfilerHub.Settings.SlitWidthMicrons);
            var frame = await service.AcquireAsync(ct).ConfigureAwait(false);
            if (frame is null || !frame.Valid)
                return null;

            var px = frame.FindProfile(slit, 0);
            var py = frame.FindProfile(slit, 1);
            if (px is null || !px.HasData || py is null || !py.HasData)
                return null;

            var cx = px.Calculation;
            var cy = py.Calculation;
            var dx = cx.GaussianFitDiameter > 0 ? cx.GaussianFitDiameter
                : cx.BeamWidthClip > 0 ? cx.BeamWidthClip : cx.Sigma * 4;
            var dy = cy.GaussianFitDiameter > 0 ? cy.GaussianFitDiameter
                : cy.BeamWidthClip > 0 ? cy.BeamWidthClip : cy.Sigma * 4;

            return new BeamSpotXySample(
                dx, dy,
                cx.GaussianFitPercentage, cy.GaussianFitPercentage,
                Math.Max(cx.PeakIntensity, cy.PeakIntensity),
                cx.PeakPosition, cy.PeakPosition);
        }

        private static async Task WaitIdleAsync(string axisKey, CancellationToken ct, int timeoutMs = 15000)
        {
            var watch = Stopwatch.StartNew();
            while (watch.ElapsedMilliseconds < timeoutMs)
            {
                ct.ThrowIfCancellationRequested();
                var moving = await MotionHub.Service.IsMovingAsync(axisKey).ConfigureAwait(false);
                if (moving is null)
                    throw new InvalidOperationException($"读不到轴「{axisKey}」运动状态");
                if (!moving.Value)
                    return;
                await Task.Delay(20, ct).ConfigureAwait(false);
            }
            throw new InvalidOperationException($"轴「{axisKey}」{timeoutMs}ms 内未停止");
        }
    }
}
