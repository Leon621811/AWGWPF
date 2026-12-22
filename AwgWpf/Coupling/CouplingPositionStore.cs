using System.Globalization;
using System.IO;
using System.Text;

namespace AwgWpf.Coupling;

/// <summary>
/// CouplingPositions.ini 读写：一个 <c>[位置N]</c> 段 = 一行位置，段内除“名称/启用/备注”外的
/// <c>轴Key=设定值</c> 就是该位置保存的轴点位（有该键 = 该轴参与）。
/// <para>顺序按段出现顺序，保存时重新按 1..N 编号。</para>
/// </summary>
public sealed class CouplingPositionStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    private const string NameKey = "名称";
    private const string EnabledKey = "启用";
    private const string NoteKey = "备注";

    /// <summary>步序键前缀：<c>步序.输入X=2</c> 表示该轴第 2 步动；不写 = 第 1 步。</summary>
    private const string StepPrefix = "步序.";

    /// <summary>每轴速度键前缀：<c>速度.输入Z=梯形|20000|2000|50000|50000|0.05</c>。</summary>
    private const string SpeedPrefix = "速度.";

    public CouplingPositionStore(string? path = null) => Path = path ?? DefaultPath;

    public string Path { get; }

    /// <summary>固定使用程序目录下的 Configuration\CouplingPositions.ini。</summary>
    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("CouplingPositions.ini");

    public List<CouplingPosition> Load()
    {
        var list = new List<CouplingPosition>();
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

        CouplingPosition? current = null;
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                current = new CouplingPosition();
                list.Add(current);
                continue;
            }

            var index = line.IndexOf('=');
            if (current is null || index <= 0)
                continue;

            var key = line[..index].Trim();
            var value = line[(index + 1)..].Trim();

            // 步序键先处理：步序.轴Key=N
            if (key.StartsWith(StepPrefix, StringComparison.Ordinal))
            {
                var axisKey = key[StepPrefix.Length..].Trim();
                if (axisKey.Length > 0 && int.TryParse(value, out var step))
                    current.SetStep(axisKey, step);
                continue;
            }

            // 每轴速度：速度.轴Key=模式|最高|起始|加|减|S段
            if (key.StartsWith(SpeedPrefix, StringComparison.Ordinal))
            {
                var axisKey = key[SpeedPrefix.Length..].Trim();
                if (axisKey.Length > 0 && TryParseAxisSpeed(value, out var axisSpeed))
                    current.SetAxisSpeed(axisKey, axisSpeed);
                continue;
            }

            switch (key)
            {
                case NameKey:
                    current.Name = value;
                    break;
                case EnabledKey:
                    current.Enabled = IsTrue(value);
                    break;
                case NoteKey:
                    current.Note = value;
                    break;
                case "用轴默认速度":
                    current.UseAxisDefaultSpeed = IsTrue(value);
                    break;
                case "速度模式":
                    current.SpeedMode = AwgWpf.Motion.MotionProfile.ParseMode(value);
                    break;
                case "速度":
                    if (TryParseNumber(value, out var speed))
                        current.SpeedPps = speed;
                    break;
                case "起始速度":
                    if (TryParseNumber(value, out var startSpeed))
                        current.StartSpeedPps = startSpeed;
                    break;
                case "加速度":
                    if (TryParseNumber(value, out var accel))
                        current.AccelPps2 = accel;
                    break;
                case "减速度":
                    if (TryParseNumber(value, out var decel))
                        current.DecelPps2 = decel;
                    break;
                case "S曲线秒":
                    if (TryParseNumber(value, out var sCurveSec))
                        current.SCurveSeconds = sCurveSec;
                    break;
                default:
                    if (TryParseNumber(value, out var number))
                        current.Set(key, number);
                    break;
            }
        }

        // 丢掉空段；名称缺失时按顺序补一个，保证流程按名字引用不会拿到空名
        list.RemoveAll(p => string.IsNullOrWhiteSpace(p.Name) && p.IsEmpty);
        for (var i = 0; i < list.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(list[i].Name))
                list[i].Name = $"位置{i + 1}";

            // 清掉“有步序但轴已不参与”的残留
            foreach (var key in list[i].AxisSteps.Keys.ToList())
            {
                if (!list[i].AxisTargets.ContainsKey(key))
                    list[i].AxisSteps.Remove(key);
            }
        }

        return list;
    }

    public void Save(IEnumerable<CouplingPosition> positions)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 耦合位置设置");
        sb.AppendLine("; 一行一个位置：[位置N] 段，按出现顺序执行；段内「轴Key=设定值」表示该位置保存/移动到该轴");
        sb.AppendLine("; 设定值单位：直线轴 μm，旋转轴 度；轴 Key 取自 Motor.ini 的段名");
        sb.AppendLine("; 步序：「步序.轴Key=N」表示该轴第 N 步动；同一步的轴同时动，该步停稳后才走下一步（不写=第1步）");
        sb.AppendLine("; 速度：「用轴默认速度=否」时按 速度模式/速度/起始速度/加速度/减速度/S曲线秒 下发（pps、pps/s）");
        sb.AppendLine();

        var index = 0;
        foreach (var position in positions)
        {
            index++;
            sb.AppendLine($"[位置{index}]");
            sb.AppendLine($"{NameKey}={position.Name}");
            sb.AppendLine($"{EnabledKey}={(position.Enabled ? "是" : "否")}");
            sb.AppendLine($"{NoteKey}={position.Note}");
            sb.AppendLine($"用轴默认速度={(position.UseAxisDefaultSpeed ? "是" : "否")}");
            sb.AppendLine($"速度模式={AwgWpf.Motion.MotionProfile.ModeText(position.SpeedMode)}");
            sb.AppendLine($"速度={FormatNumber(position.SpeedPps)}");
            sb.AppendLine($"起始速度={FormatNumber(position.StartSpeedPps)}");
            sb.AppendLine($"加速度={FormatNumber(position.AccelPps2)}");
            sb.AppendLine($"减速度={FormatNumber(position.DecelPps2)}");
            sb.AppendLine($"S曲线秒={FormatNumber(position.SCurveSeconds)}");
            foreach (var pair in position.AxisTargets)
                sb.AppendLine($"{pair.Key}={FormatNumber(pair.Value)}");
            foreach (var pair in position.AxisSteps)
            {
                if (pair.Value > 1 && position.AxisTargets.ContainsKey(pair.Key))
                    sb.AppendLine($"{StepPrefix}{pair.Key}={Math.Clamp(pair.Value, 1, CouplingPosition.MaxStep)}");
            }

            foreach (var pair in position.AxisSpeeds)
            {
                if (position.AxisTargets.ContainsKey(pair.Key))
                    sb.AppendLine($"{SpeedPrefix}{pair.Key}={FormatAxisSpeed(pair.Value)}");
            }

            sb.AppendLine();
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static string FormatAxisSpeed(AxisSpeedOverride speed)
        => string.Join("|",
            AwgWpf.Motion.MotionProfile.ModeText(speed.Mode),
            FormatNumber(speed.SpeedPps),
            FormatNumber(speed.StartSpeedPps),
            FormatNumber(speed.AccelPps2),
            FormatNumber(speed.DecelPps2),
            FormatNumber(speed.SCurveSeconds));

    private static bool TryParseAxisSpeed(string text, out AxisSpeedOverride speed)
    {
        speed = new AxisSpeedOverride();
        var parts = (text ?? "").Split('|');
        if (parts.Length == 0 || string.IsNullOrWhiteSpace(parts[0]))
            return false;

        speed.Mode = AwgWpf.Motion.MotionProfile.ParseMode(parts[0]);
        if (parts.Length > 1 && TryParseNumber(parts[1], out var v))
            speed.SpeedPps = v;
        if (parts.Length > 2 && TryParseNumber(parts[2], out var s))
            speed.StartSpeedPps = s;
        if (parts.Length > 3 && TryParseNumber(parts[3], out var a))
            speed.AccelPps2 = a;
        if (parts.Length > 4 && TryParseNumber(parts[4], out var d))
            speed.DecelPps2 = d;
        if (parts.Length > 5 && TryParseNumber(parts[5], out var sec))
            speed.SCurveSeconds = sec;

        return true;
    }

    private static bool IsTrue(string value)
        => value.Trim().ToLowerInvariant() switch
        {
            "是" or "true" or "1" or "y" or "yes" or "启用" => true,
            _ => false
        };

    private static string FormatNumber(double value)
        => value.ToString("0.####", CultureInfo.InvariantCulture);

    private static bool TryParseNumber(string text, out double value)
    {
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value))
            return true;
        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            return true;
        value = 0;
        return false;
    }
}
