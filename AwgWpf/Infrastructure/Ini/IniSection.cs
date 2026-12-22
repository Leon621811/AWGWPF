using System.Collections.Generic;
using System.Globalization;

namespace AwgWpf.Infrastructure.Ini;

/// <summary>
/// INI 的一个段：段名 + 键值集合，提供类型化读取。
/// 键名查找忽略大小写（现场同一参数存在大小写混写），数值解析 InvariantCulture 优先。
/// </summary>
public sealed class IniSection
{
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>创建段。</summary>
    /// <param name="name">段名（不含方括号）。</param>
    public IniSection(string name) => Name = name;

    /// <summary>段名（保留原文大小写）。</summary>
    public string Name { get; }

    /// <summary>键值的只读视图。</summary>
    public IReadOnlyDictionary<string, string> Values => _values;

    /// <summary>键是否存在（忽略大小写）。</summary>
    public bool Has(string key) => _values.ContainsKey(key);

    /// <summary>读字符串值；键不存在时返回 <paramref name="fallback"/>。</summary>
    public string Get(string key, string fallback = "")
        => _values.TryGetValue(key, out var value) ? value : fallback;

    /// <summary>读浮点值；缺失或无法解析时返回 <paramref name="fallback"/>。</summary>
    public double GetDouble(string key, double fallback)
        => TryParseDouble(Get(key), out var value) ? value : fallback;

    /// <summary>读整数值：先按浮点解析再截断（现场存在 "1.0" 这类写法）；失败返回 <paramref name="fallback"/>。</summary>
    public int GetInt(string key, int fallback)
        => TryParseDouble(Get(key), out var value) ? (int)value : fallback;

    /// <summary>
    /// 读布尔值：兼容 True/False 与 1/0 两种现场写法；空值或无法识别时返回 <paramref name="fallback"/>（fail-safe）。
    /// </summary>
    public bool GetBool(string key, bool fallback)
    {
        var text = Get(key);
        if (string.IsNullOrWhiteSpace(text))
            return fallback;
        if (bool.TryParse(text, out var value))
            return value;
        if (text == "1") return true;
        if (text == "0") return false;
        return fallback;
    }

    /// <summary>
    /// 写入键值。IFormattable 值统一用 InvariantCulture 格式化（避免中文系统把小数点写成全角/逗号），
    /// null 写空串。
    /// </summary>
    public void Set(string key, object? value)
        => _values[key] = value is IFormattable formattable
            ? formattable.ToString(null, CultureInfo.InvariantCulture)
            : value?.ToString() ?? "";

    /// <summary>
    /// 浮点解析：InvariantCulture 优先、CurrentCulture 兜底（与 BeamProfilerSettings 的历史行为一致，
    /// 兼容早期用中文区域设置写出的 ini）。
    /// </summary>
    private static bool TryParseDouble(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
           || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
}
