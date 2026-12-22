using System.Globalization;

namespace AwgWpf.Sensor;

/// <summary>条件比较方式。</summary>
public enum SensorCompare
{
    /// <summary>≥（达到就满足）。</summary>
    AtLeast = 0,

    /// <summary>≤。</summary>
    AtMost = 1,

    /// <summary>≈ 目标值 ± 允差。</summary>
    Approx = 2,

    /// <summary>&gt;（严格大于）。</summary>
    More = 3,

    /// <summary>&lt;（严格小于）。</summary>
    Less = 4
}

/// <summary>
/// 传感器条件（流程里「等传感器条件」用）：支持 <c>&gt;=10</c>、<c>&gt;10</c>、<c>&lt;=5</c>、<c>&lt;5</c>、
/// <c>=10</c>、<c>10±0.5</c>、<c>10</c>（默认按 ≥ 处理）。
/// </summary>
public sealed record SensorCondition(SensorCompare Compare, double Value, double Tolerance)
{
    /// 判断实测值是否满足该条件（考虑比较方式与允差）。
    public bool IsSatisfied(double actual) => Compare switch
    {
        SensorCompare.AtMost => actual <= Value,
        SensorCompare.More => actual > Value,
        SensorCompare.Less => actual < Value,
        SensorCompare.Approx => Math.Abs(actual - Value) <= Math.Max(Tolerance, 0),
        _ => actual >= Value
    };

    /// 把条件格式化成可读文本（如 "≥ 10 mW"、"10 ± 0.5"），供界面显示。
    public string Describe(string? unit)
    {
        var u = string.IsNullOrWhiteSpace(unit) ? "" : $" {unit}";
        return Compare switch
        {
            SensorCompare.AtMost => $"≤ {Value:0.###}{u}",
            SensorCompare.More => $"＞ {Value:0.###}{u}",
            SensorCompare.Less => $"＜ {Value:0.###}{u}",
            SensorCompare.Approx => $"{Value:0.###} ± {Math.Max(Tolerance, 0):0.###}{u}",
            _ => $"≥ {Value:0.###}{u}"
        };
    }

    /// <summary>
    /// 解析条件文字。允许全角符号、≥ ≤ ≈ ± 混写。
    /// </summary>
    public static bool TryParse(string? text, out SensorCondition condition, out string error)
    {
        condition = new SensorCondition(SensorCompare.AtLeast, 0, 0);
        error = "";

        var raw = (text ?? "").Trim()
            .Replace("≥", ">=")
            .Replace("≤", "<=")
            .Replace("≈", "=")
            .Replace("＋", "+")
            .Replace("－", "-");

        if (raw.Length == 0)
        {
            error = "条件为空（例：>=10 / <=5 / 10±0.5）";
            return false;
        }

        // 10±0.5 / 10 +- 0.5
        var pmIndex = raw.IndexOf('±');
        if (pmIndex < 0)
            pmIndex = raw.IndexOf("+-", StringComparison.Ordinal);

        if (pmIndex > 0)
        {
            var valueText = raw[..pmIndex].Trim();
            var tolText = raw[(pmIndex + (raw[pmIndex] == '±' ? 1 : 2))..].Trim().TrimStart('±', '+', '-');
            if (!TryNumber(valueText, out var value) || !TryNumber(tolText, out var tol))
            {
                error = $"条件「{text}」无法解析（应写成 10±0.5）";
                return false;
            }

            condition = new SensorCondition(SensorCompare.Approx, value, Math.Abs(tol));
            return true;
        }

        if (raw.StartsWith(">=", StringComparison.Ordinal) || raw.StartsWith("=>", StringComparison.Ordinal))
            return ParseOne(raw[2..], SensorCompare.AtLeast, text, out condition, out error);

        if (raw.StartsWith("<=", StringComparison.Ordinal) || raw.StartsWith("=<", StringComparison.Ordinal))
            return ParseOne(raw[2..], SensorCompare.AtMost, text, out condition, out error);

        if (raw.StartsWith(">", StringComparison.Ordinal))
            return ParseOne(raw[1..], SensorCompare.More, text, out condition, out error);

        if (raw.StartsWith("<", StringComparison.Ordinal))
            return ParseOne(raw[1..], SensorCompare.Less, text, out condition, out error);

        if (raw.StartsWith("=", StringComparison.Ordinal) || raw.StartsWith("==", StringComparison.Ordinal))
        {
            var body = raw.TrimStart('=');
            if (!TryNumber(body, out var value))
            {
                error = $"条件「{text}」里的数值无法解析";
                return false;
            }

            condition = new SensorCondition(SensorCompare.Approx, value, 0);
            return true;
        }

        // 纯数字：默认“达到”
        if (TryNumber(raw, out var plain))
        {
            condition = new SensorCondition(SensorCompare.AtLeast, plain, 0);
            return true;
        }

        error = $"条件「{text}」无法解析（例：>=10 / <=5 / 10±0.5）";
        return false;
    }

    /// 解析带比较符的单一数值条件（如 ">=10"），失败时写入 error。
    private static bool ParseOne(string body, SensorCompare compare, string? original,
        out SensorCondition condition, out string error)
    {
        condition = new SensorCondition(compare, 0, 0);
        error = "";
        if (!TryNumber(body, out var value))
        {
            error = $"条件「{original}」里的数值无法解析";
            return false;
        }

        condition = new SensorCondition(compare, value, 0);
        return true;
    }

    /// 数值解析：CurrentCulture 优先、InvariantCulture 兜底，兼容两种区域设置写出的条件。
    private static bool TryNumber(string? text, out double value)
        => double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.CurrentCulture, out value)
           || double.TryParse((text ?? "").Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}
