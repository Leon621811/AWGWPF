using System.Globalization;
using System.IO;
using System.Text;

namespace AwgWpf.Motor;

/// <summary>
/// 型号库：现场可在「马达设置 → 型号设置」里增删型号与换算系数，
/// 保存到 <c>Configuration\AxisModels.ini</c>；文件不存在时用 <see cref="AxisModelPresets.BuiltIn"/>。
/// <para>
/// 换算系数 = 脉冲/单位（直线 μm、旋转 度），取自原工程 MPC2810.ConPmove 的型号分支。
/// 下发脉冲 = 界面值 × 系数；1 表示 1 脉冲 = 1 单位。
/// </para>
/// </summary>
public static class AxisModelCatalog
{
    private static readonly object Gate = new();
    private static readonly AxisModelStore Store = new();
    private static IReadOnlyList<AxisModelPreset> _all = Load();

    public static string ConfigPath => Store.Path;

    /// <summary>当前生效的型号表（改完型号设置保存后会自动刷新）。</summary>
    public static IReadOnlyList<AxisModelPreset> All
    {
        get
        {
            lock (Gate)
                return _all;
        }
    }

    public static AxisModelPreset? Find(string? model)
        => string.IsNullOrWhiteSpace(model)
            ? null
            : All.FirstOrDefault(p => string.Equals(p.Model, model.Trim(), StringComparison.OrdinalIgnoreCase));

    public static string[] ModelNames() => All.Select(p => p.Model).ToArray();

    /// <summary>保存型号表（立即写 ini 并生效）。</summary>
    public static void Save(IEnumerable<AxisModelPreset> presets)
    {
        lock (Gate)
        {
            var list = presets
                .Where(p => !string.IsNullOrWhiteSpace(p.Model))
                .Select(p => p with { Model = p.Model.Trim() })
                .ToList();

            Store.Save(list);
            _all = list;
        }
    }

    /// <summary>恢复成内置默认型号表（不写文件，需再保存）。</summary>
    public static IReadOnlyList<AxisModelPreset> CreateBuiltIn() => AxisModelPresets.BuiltIn.ToList();

    public static void Reload()
    {
        lock (Gate)
            _all = Load();
    }

    private static IReadOnlyList<AxisModelPreset> Load()
    {
        try
        {
            var list = new AxisModelStore().Load();
            return list.Count > 0 ? list : AxisModelPresets.BuiltIn.ToList();
        }
        catch
        {
            return AxisModelPresets.BuiltIn.ToList();
        }
    }
}

/// <summary>AxisModels.ini 读写（一个 [型号N] 段 = 一个型号）。</summary>
public sealed class AxisModelStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    public AxisModelStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("AxisModels.ini");

    public List<AxisModelPreset> Load()
    {
        var list = new List<AxisModelPreset>();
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

        string? model = null;
        var kind = AxisKind.Linear;
        var typeText = "";
        var factor = 1.0;
        var stepAngle = 1.8;
        var subdivision = 8;
        var lead = 0.0;
        var gear = 0.0;
        var note = "";

        void Flush()
        {
            if (string.IsNullOrWhiteSpace(model))
                return;

            list.Add(new AxisModelPreset
            {
                Model = model.Trim(),
                Kind = kind,
                TypeText = typeText,
                PulseFactor = factor > 0 ? factor : 1,
                StepAngleDeg = stepAngle > 0 ? stepAngle : 1.8,
                Subdivision = subdivision > 0 ? subdivision : 8,
                LeadMicron = lead,
                GearRatio = gear,
                Note = note
            });

            model = null;
            kind = AxisKind.Linear;
            typeText = "";
            factor = 1;
            stepAngle = 1.8;
            subdivision = 8;
            lead = 0;
            gear = 0;
            note = "";
        }

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                Flush();
                continue;
            }

            var index = line.IndexOf('=');
            if (index <= 0)
                continue;

            var key = line[..index].Trim();
            var value = line[(index + 1)..].Trim();

            switch (key)
            {
                case "型号":
                    model = value;
                    break;
                case "类型":
                    typeText = value;
                    kind = AxisKinds.Resolve(value, AxisKind.Linear);
                    break;
                case "系数":
                    if (TryParse(value, out var f))
                        factor = f;
                    break;
                case "步距角":
                    if (TryParse(value, out var s))
                        stepAngle = s;
                    break;
                case "细分":
                    if (TryParse(value, out var sub))
                        subdivision = (int)Math.Round(sub);
                    break;
                case "导程":
                    if (TryParse(value, out var l))
                        lead = l;
                    break;
                case "减速比":
                    if (TryParse(value, out var g))
                        gear = g;
                    break;
                case "备注":
                    note = value;
                    break;
            }
        }

        Flush();
        return list;
    }

    public void Save(IEnumerable<AxisModelPreset> presets)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 轴型号库（马达设置 → 型号设置）");
        sb.AppendLine("; 系数 = 脉冲/单位（直线 μm、旋转 度），下发脉冲 = 界面值 × 系数；1 表示 1 脉冲 = 1 单位");
        sb.AppendLine();

        var index = 0;
        foreach (var preset in presets)
        {
            index++;
            sb.AppendLine($"[型号{index}]");
            sb.AppendLine($"型号={preset.Model}");
            sb.AppendLine($"类型={AxisKinds.StoredText(preset.TypeText, preset.Kind)}");
            sb.AppendLine($"系数={preset.PulseFactor.ToString("0.########", CultureInfo.InvariantCulture)}");
            sb.AppendLine($"步距角={preset.StepAngleDeg.ToString("0.####", CultureInfo.InvariantCulture)}");
            sb.AppendLine($"细分={preset.Subdivision}");
            sb.AppendLine($"导程={preset.LeadMicron.ToString("0.####", CultureInfo.InvariantCulture)}");
            sb.AppendLine($"减速比={preset.GearRatio.ToString("0.####", CultureInfo.InvariantCulture)}");
            sb.AppendLine($"备注={preset.Note}");
            sb.AppendLine();
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(Path, sb.ToString(), FileEncoding);
    }

    private static bool TryParse(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
           || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
}
