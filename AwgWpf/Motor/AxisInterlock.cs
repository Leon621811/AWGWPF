using System.Globalization;
using System.IO;
using System.Text;
using AwgWpf.Motion;

namespace AwgWpf.Motor;

/// <summary>逻辑限位的单个条件类型。</summary>
public enum InterlockCondition
{
    /// <summary>条件轴必须“在”参考位置 ± 允差内。</summary>
    AtPosition = 0,

    /// <summary>条件轴必须“不在”参考位置 ± 允差内。</summary>
    NotAtPosition = 1,

    /// <summary>条件轴必须落在 [下限, 上限] 坐标区间内。</summary>
    InRange = 2,

    /// <summary>条件轴必须落在 [下限, 上限] 坐标区间之外。</summary>
    OutOfRange = 3
}

/// <summary>多个条件之间的关系。</summary>
public enum InterlockCombine
{
    /// <summary>且：所有条件都满足才允许动作（任一不满足就拦）。</summary>
    All = 0,

    /// <summary>或：任一条件满足就允许动作（全都不满足才拦）。</summary>
    Any = 1
}

/// <summary>逻辑限位保护的对象。</summary>
public enum InterlockTargetKind
{
    /// <summary>某个 IO 输出功能（例如“点胶气缸上”）。</summary>
    IoOutput = 0,

    /// <summary>某根轴的运动（点动/定位）。</summary>
    Axis = 1
}

/// <summary>
/// 一个条件：条件轴 + 判定方式 + 参数（参考位置±允差，或 坐标区间）。
/// </summary>
public sealed class InterlockConditionItem
{
    /// <summary>条件轴 Key（Motor.ini 段名）。</summary>
    public string AxisKey { get; set; } = "";

    /// 条件类型（在指定位置 / 在范围内等）。
    public InterlockCondition Condition { get; set; } = InterlockCondition.AtPosition;

    /// <summary>参考位置名（来自「耦合位置设置」）；为空时用 <see cref="PositionValue"/>。</summary>
    public string PositionName { get; set; } = "";

    /// <summary>固定位置值（工程单位；PositionName 为空时生效）。</summary>
    public double PositionValue { get; set; }

    /// <summary>允差（工程单位）。</summary>
    public double Tolerance { get; set; } = 100;

    /// <summary>坐标区间下限（条件=在范围/不在范围时生效）。</summary>
    public double RangeMin { get; set; }

    /// <summary>坐标区间上限（条件=在范围/不在范围时生效）。</summary>
    public double RangeMax { get; set; }

    /// 当前条件是否为范围判断。
    public bool IsRangeCondition
        => Condition is InterlockCondition.InRange or InterlockCondition.OutOfRange;

    /// 条件类型的中文描述。
    public string ConditionText => Condition switch
    {
        InterlockCondition.NotAtPosition => "不在位置",
        InterlockCondition.InRange => "在范围",
        InterlockCondition.OutOfRange => "不在范围",
        _ => "在位置"
    };

    /// <summary>区间规范化：下限 &gt; 上限时自动交换。</summary>
    public (double Min, double Max) NormalizedRange
        => RangeMin <= RangeMax ? (RangeMin, RangeMax) : (RangeMax, RangeMin);

    /// 轴的显示名。
    public string AxisDisplayName => MotionHub.Service.Get(AxisKey)?.DisplayName ?? AxisKey;

    /// 把该条件格式化为可读文本。
    public string Describe()
    {
        var axisText = AxisDisplayName;
        if (IsRangeCondition)
        {
            var (min, max) = NormalizedRange;
            return $"{axisText} {ConditionText} [{min:0.###}, {max:0.###}]";
        }

        var where = string.IsNullOrWhiteSpace(PositionName)
            ? $"{PositionValue:0.###}±{Tolerance:0.###}"
            : $"「{PositionName}」±{Tolerance:0.###}";
        return $"{axisText} {ConditionText} {where}";
    }

    /// 拷贝条件项。
    public InterlockConditionItem Clone() => (InterlockConditionItem)MemberwiseClone();

    /// 解析条件类型文本。
    public static InterlockCondition ParseCondition(string? text)
    {
        var value = (text ?? "").Trim();
        if (value.Length == 0)
            return InterlockCondition.AtPosition;

        // 兼容界面上的长标签（“在范围（下限~上限）”）与 ini 里的短值（“在范围”）
        if (value.StartsWith("不在范围", StringComparison.Ordinal)
            || value is "范围外" or "区间外" or "3" or "OutOfRange" or "outofrange")
            return InterlockCondition.OutOfRange;

        if (value.StartsWith("在范围", StringComparison.Ordinal)
            || value is "范围内" or "区间" or "2" or "InRange" or "inrange")
            return InterlockCondition.InRange;

        if (value.StartsWith("不在位置", StringComparison.Ordinal) || value.StartsWith("不在", StringComparison.Ordinal)
            || value is "1" or "NotAtPosition" or "notatposition")
            return InterlockCondition.NotAtPosition;

        return InterlockCondition.AtPosition;
    }
}

/// <summary>
/// 一条逻辑限位（互锁）规则：一个或多个条件（且/或）+ 一个受保护对象。
/// <para>
/// 语义：条件满足才允许对该对象动作，否则拦下并说明原因。
/// </para>
/// <para>
/// 例1（位置）：[相机 在位置「上点胶位」±50] → 禁止 IO 输出「点胶气缸上」。
/// </para>
/// <para>
/// 例2（范围）：[输入Z 在范围 -500~500] → 禁止 IO 输出「下点胶气缸前」。
/// </para>
/// <para>
/// 例3（组合）：[输入Z 在范围 -500~500] 且 [相机 在位置「上点胶位」±50] → 禁止 IO 输出「点胶气缸上」，
/// 两个条件同时满足才拦。
/// </para>
/// </summary>
public sealed class AxisInterlockRule
{
    private readonly List<InterlockConditionItem> _conditions = new();

    /// 联锁规则名称。
    public string Name { get; set; } = "";

    /// 规则是否启用。
    public bool Enabled { get; set; } = true;

    /// <summary>多个条件之间的关系（且/或）。</summary>
    public InterlockCombine Combine { get; set; } = InterlockCombine.All;

    /// <summary>条件列表（至少一条才有效）。</summary>
    public IReadOnlyList<InterlockConditionItem> Conditions => _conditions;

    /// 条件项数量。
    public int ConditionCount => _conditions.Count;

    /// 添加一个条件项。
    public void AddCondition(InterlockConditionItem condition) => _conditions.Add(condition);

    /// 删除指定索引的条件项。
    public void RemoveConditionAt(int index)
    {
        if (index >= 0 && index < _conditions.Count)
            _conditions.RemoveAt(index);
    }

    /// 清空所有条件项。
    public void ClearConditions() => _conditions.Clear();

    /// 联锁动作的目标类型（IO 输出/轴等）。
    public InterlockTargetKind TargetKind { get; set; } = InterlockTargetKind.IoOutput;

    /// <summary>保护对象名称：IO 功能名，或轴 Key。</summary>
    public string TargetName { get; set; } = "";

    /// <summary>追加提示（可空），拦截时附在原因后面。</summary>
    public string Message { get; set; } = "";

    /// 条件组合方式的中文文本（且/或）。
    public string CombineText => Combine == InterlockCombine.All ? "且" : "或";

    /// 目标类型的中文文本。
    public string TargetKindText
        => TargetKind == InterlockTargetKind.IoOutput ? "IO 输出" : "轴运动";

    /// 所有条件的摘要文本。
    public string ConditionSummary
        => _conditions.Count == 0
            ? "（没有条件）"
            : string.Join($" {CombineText} ", _conditions.Select(c => c.Describe()));

    /// 深拷贝规则。
    public AxisInterlockRule Clone()
    {
        var clone = new AxisInterlockRule
        {
            Name = Name,
            Enabled = Enabled,
            Combine = Combine,
            TargetKind = TargetKind,
            TargetName = TargetName,
            Message = Message
        };
        foreach (var condition in _conditions)
            clone._conditions.Add(condition.Clone());
        return clone;
    }

    /// 把该条件格式化为可读文本。
    public string Describe()
    {
        var targetText = TargetKind == InterlockTargetKind.Axis
            ? MotionHub.Service.Get(TargetName)?.DisplayName ?? TargetName
            : TargetName;

        return $"{(Enabled ? "" : "（停用）")}{Name}：{ConditionSummary} 时禁止 {TargetKindText}「{targetText}」";
    }

    /// 解析条件组合方式文本。
    public static InterlockCombine ParseCombine(string? text)
        => text?.Trim() is "或" or "Any" or "any" or "1" ? InterlockCombine.Any : InterlockCombine.All;

    /// 解析目标类型文本。
    public static InterlockTargetKind ParseTargetKind(string? text)
        => text?.Trim() is "轴运动" or "轴" or "1" or "Axis" or "axis"
            ? InterlockTargetKind.Axis
            : InterlockTargetKind.IoOutput;
}

/// <summary>AxisInterlocks.ini 读写（一个 [规则N] 段 = 一条逻辑限位，内含 条件1..M）。</summary>
public sealed class AxisInterlockStore
{
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    private const string ConditionPrefix = "条件";

    /// 构造联锁配置存储。
    public AxisInterlockStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("AxisInterlocks.ini");

    /// 加载全部联锁规则。
    public List<AxisInterlockRule> Load()
    {
        var list = new List<AxisInterlockRule>();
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

        AxisInterlockRule? current = null;
        var conditionValues = new SortedDictionary<int, Dictionary<string, string>>();
        var legacy = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        void Flush()
        {
            if (current is null)
                return;

            // 新格式：条件N.字段
            foreach (var pair in conditionValues)
            {
                var values = pair.Value;
                if (!values.TryGetValue("轴", out var axisKey) || string.IsNullOrWhiteSpace(axisKey))
                    continue;

                var condition = new InterlockConditionItem { AxisKey = axisKey.Trim() };
                if (values.TryGetValue("条件", out var kind))
                    condition.Condition = InterlockConditionItem.ParseCondition(kind);
                if (values.TryGetValue("参考位置", out var posName))
                    condition.PositionName = posName;
                if (values.TryGetValue("位置值", out var posValue) && TryParse(posValue, out var v))
                    condition.PositionValue = v;
                if (values.TryGetValue("允差", out var tol) && TryParse(tol, out var t))
                    condition.Tolerance = t;
                if (values.TryGetValue("下限", out var rmin) && TryParse(rmin, out var mn))
                    condition.RangeMin = mn;
                if (values.TryGetValue("上限", out var rmax) && TryParse(rmax, out var mx))
                    condition.RangeMax = mx;

                current.AddCondition(condition);
            }

            // 旧格式：规则段里直接写 条件轴/条件/参考位置…
            if (current.ConditionCount == 0
                && legacy.TryGetValue("条件轴", out var legacyAxis)
                && !string.IsNullOrWhiteSpace(legacyAxis))
            {
                var condition = new InterlockConditionItem { AxisKey = legacyAxis.Trim() };
                if (legacy.TryGetValue("条件", out var kind))
                    condition.Condition = InterlockConditionItem.ParseCondition(kind);
                if (legacy.TryGetValue("参考位置", out var posName))
                    condition.PositionName = posName;
                if (legacy.TryGetValue("位置值", out var posValue) && TryParse(posValue, out var v))
                    condition.PositionValue = v;
                if (legacy.TryGetValue("允差", out var tol) && TryParse(tol, out var t))
                    condition.Tolerance = t;
                if (legacy.TryGetValue("下限", out var rmin) && TryParse(rmin, out var mn))
                    condition.RangeMin = mn;
                if (legacy.TryGetValue("上限", out var rmax) && TryParse(rmax, out var mx))
                    condition.RangeMax = mx;

                current.AddCondition(condition);
            }

            conditionValues.Clear();
            legacy.Clear();
            list.Add(current);
            current = null;
        }

        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                Flush();
                current = new AxisInterlockRule();
                continue;
            }

            var index = line.IndexOf('=');
            if (current is null || index <= 0)
                continue;

            var key = line[..index].Trim();
            var value = line[(index + 1)..].Trim();

            // 条件N.字段
            if (key.StartsWith(ConditionPrefix, StringComparison.Ordinal))
            {
                var rest = key[ConditionPrefix.Length..];
                var dot = rest.IndexOf('.');
                if (dot > 0 && int.TryParse(rest[..dot].Trim(), out var order))
                {
                    var field = rest[(dot + 1)..].Trim();
                    if (!conditionValues.TryGetValue(order, out var dict))
                    {
                        dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                        conditionValues[order] = dict;
                    }

                    dict[field] = value;
                    continue;
                }
            }

            switch (key)
            {
                case "名称":
                    current.Name = value;
                    break;
                case "启用":
                    current.Enabled = value is "是" or "true" or "True" or "1";
                    break;
                case "关系":
                    current.Combine = AxisInterlockRule.ParseCombine(value);
                    break;
                case "保护对象":
                    current.TargetKind = AxisInterlockRule.ParseTargetKind(value);
                    break;
                case "对象名称":
                    current.TargetName = value;
                    break;
                case "提示":
                    current.Message = value;
                    break;
                case "条件轴":
                case "条件":
                case "参考位置":
                case "位置值":
                case "允差":
                case "下限":
                case "上限":
                    legacy[key] = value;
                    break;
            }
        }

        Flush();
        list.RemoveAll(r => string.IsNullOrWhiteSpace(r.Name)
                            && r.ConditionCount == 0
                            && string.IsNullOrWhiteSpace(r.TargetName));
        return list;
    }

    /// 保存全部联锁规则（原子写）。
    public void Save(IEnumerable<AxisInterlockRule> rules)
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 逻辑限位（互锁）设置");
        sb.AppendLine("; 一条规则 = 多个条件（关系=且/或）+ 一个受保护对象；条件满足才允许动作");
        sb.AppendLine("; 单个条件：类型=在位置/不在位置（参考位置+允差 或 位置值+允差）；类型=在范围/不在范围（下限+上限）");
        sb.AppendLine("; 例1：条件1 = 相机 在位置「上点胶位」±50 → 禁止 IO 输出「点胶气缸上」");
        sb.AppendLine("; 例2：条件1 = 输入Z 在范围 [-500,500] → 禁止 IO 输出「下点胶气缸前」");
        sb.AppendLine("; 例3：关系=且，条件1 = 输入Z 在范围 [-500,500]，条件2 = 相机 在位置「上点胶位」±50 → 两个都满足才拦");
        sb.AppendLine();

        var index = 0;
        foreach (var rule in rules)
        {
            index++;
            sb.AppendLine($"[规则{index}]");
            sb.AppendLine($"名称={rule.Name}");
            sb.AppendLine($"启用={(rule.Enabled ? "是" : "否")}");
            sb.AppendLine($"关系={rule.CombineText}");
            sb.AppendLine($"保护对象={rule.TargetKindText}");
            sb.AppendLine($"对象名称={rule.TargetName}");
            sb.AppendLine($"提示={rule.Message}");
            sb.AppendLine($"条件数={rule.ConditionCount}");

            for (var i = 0; i < rule.Conditions.Count; i++)
            {
                var condition = rule.Conditions[i];
                var (min, max) = condition.NormalizedRange;
                var prefix = $"条件{i + 1}.";
                sb.AppendLine($"{prefix}轴={condition.AxisKey}");
                sb.AppendLine($"{prefix}条件={condition.ConditionText}");
                sb.AppendLine($"{prefix}参考位置={condition.PositionName}");
                sb.AppendLine($"{prefix}位置值={condition.PositionValue.ToString("0.####", CultureInfo.InvariantCulture)}");
                sb.AppendLine($"{prefix}允差={condition.Tolerance.ToString("0.####", CultureInfo.InvariantCulture)}");
                sb.AppendLine($"{prefix}下限={min.ToString("0.####", CultureInfo.InvariantCulture)}");
                sb.AppendLine($"{prefix}上限={max.ToString("0.####", CultureInfo.InvariantCulture)}");
            }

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

/// <summary>逻辑限位全局持有者（马达设置窗口与运动/IO 保护共用）。</summary>
public static class AxisInterlockHub
{
    private static readonly object Gate = new();
    private static readonly AxisInterlockStore Store = new();
    private static IReadOnlyList<AxisInterlockRule> _rules = Load();

    /// 联锁配置文件路径。
    public static string ConfigPath => Store.Path;

    /// 当前全部联锁规则。
    public static IReadOnlyList<AxisInterlockRule> Rules
    {
        get
        {
            lock (Gate)
                return _rules;
        }
    }

    /// <summary>启用且配置完整的规则。</summary>
    public static IReadOnlyList<AxisInterlockRule> ActiveRules
        => Rules.Where(r => r.Enabled
                            && r.ConditionCount > 0
                            && !string.IsNullOrWhiteSpace(r.TargetName))
            .ToList();

    /// 更新并持久化联锁规则。
    public static void Update(IEnumerable<AxisInterlockRule> rules)
    {
        lock (Gate)
        {
            var list = rules.Select(r => r.Clone()).ToList();
            Store.Save(list);
            _rules = list;
        }
    }

    /// 从磁盘重新加载联锁规则。
    public static void Reload()
    {
        lock (Gate)
            _rules = Load();
    }

    private static IReadOnlyList<AxisInterlockRule> Load()
    {
        try
        {
            return new AxisInterlockStore().Load();
        }
        catch
        {
            return Array.Empty<AxisInterlockRule>();
        }
    }
}
