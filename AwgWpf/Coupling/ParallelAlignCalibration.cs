using System.Globalization;
using System.IO;
using System.Text;

namespace AwgWpf.Coupling;

public sealed record TiltMatrix(
    double XX,
    double XY,
    double YX,
    double YY,
    int Samples = 0)
{
    public static TiltMatrix Identity { get; } = new(1, 0, 0, 1);

    /// 行列式（用于判断矩阵是否可逆）。
    public double Determinant => XX * YY - XY * YX;

    /// 生成可读的描述文本。
    public string Describe()
        => $"[{XX:0.####}, {XY:0.####}; {YX:0.####}, {YY:0.####}]（样本 {Samples}）";

    public static TiltMatrix FromProfile(ParallelAlignProfile profile)
        => new(profile.MatrixXX, profile.MatrixXY, profile.MatrixYX, profile.MatrixYY);
}

/// <summary>
/// 四点法 2×2 映射矩阵的持久化。键由压轴、XY 平移轴和两根 θ 轴组成；
/// 现场按不同机械结构可各自学习，不互相污染。
/// </summary>
public static class ParallelAlignCalibrationHub
{
    private static readonly object Gate = new();
    private static readonly Encoding FileEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
    private static Dictionary<string, TiltMatrix>? _cache;

    public static string ConfigPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("ParallelAlignCalibration.ini");

    public static string KeyFor(ParallelAlignProfile p)
    {
        static string Clean(string? s) => (s ?? "").Trim().Replace('|', '/').Replace("\r", "").Replace("\n", "");
        return string.Join("|",
            Clean(p.ZAxisName), Clean(p.XAxisName), Clean(p.YAxisName),
            Clean(p.TiltXAxisName), Clean(p.TiltYAxisName));
    }

    public static bool TryGet(string key, out TiltMatrix matrix)
    {
        lock (Gate)
        {
            EnsureLoaded();
            return _cache!.TryGetValue(key, out matrix!);
        }
    }

    public static void Save(string key, TiltMatrix matrix)
    {
        if (string.IsNullOrWhiteSpace(key)
            || !double.IsFinite(matrix.XX) || !double.IsFinite(matrix.XY)
            || !double.IsFinite(matrix.YX) || !double.IsFinite(matrix.YY))
            return;

        lock (Gate)
        {
            EnsureLoaded();
            _cache![key] = matrix;
            SaveAll();
        }
    }

    public static void Clear(string key)
    {
        lock (Gate)
        {
            EnsureLoaded();
            if (_cache!.Remove(key))
                SaveAll();
        }
    }

    public static void Reload()
    {
        lock (Gate)
            _cache = null;
    }

    private static void EnsureLoaded()
    {
        if (_cache is not null)
            return;

        _cache = new Dictionary<string, TiltMatrix>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(ConfigPath))
            return;

        try
        {
            string? key = null;
            var xx = 1.0;
            var xy = 0.0;
            var yx = 0.0;
            var yy = 1.0;
            var samples = 0;

            void Flush()
            {
                if (!string.IsNullOrWhiteSpace(key))
                    _cache![key] = new TiltMatrix(xx, xy, yx, yy, samples);
                key = null;
                xx = 1; xy = 0; yx = 0; yy = 1; samples = 0;
            }

            foreach (var raw in File.ReadAllLines(ConfigPath, Encoding.UTF8))
            {
                var line = raw.Trim();
                if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                    continue;
                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    Flush();
                    continue;
                }
                var i = line.IndexOf('=');
                if (i <= 0)
                    continue;
                var k = line[..i].Trim();
                var v = line[(i + 1)..].Trim();
                switch (k)
                {
                    case "键": key = v; break;
                    case "XX": if (D(v, out var a)) xx = a; break;
                    case "XY": if (D(v, out var b)) xy = b; break;
                    case "YX": if (D(v, out var c)) yx = c; break;
                    case "YY": if (D(v, out var d)) yy = d; break;
                    case "样本数": if (int.TryParse(v, out var n)) samples = Math.Max(0, n); break;
                }
            }
            Flush();
        }
        catch
        {
            _cache.Clear();
        }
    }

    private static void SaveAll()
    {
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - 四点几何调平 2×2 修正矩阵（自动在线学习）");
        sb.AppendLine("; 矩阵把 [沿X倾斜, 沿Y倾斜] 映射成 [θX修正, θY修正]，包含方向、比例和交叉耦合");
        sb.AppendLine();
        var index = 0;
        foreach (var (key, m) in _cache!.OrderBy(k => k.Key, StringComparer.OrdinalIgnoreCase))
        {
            index++;
            sb.AppendLine($"[矩阵{index}]");
            sb.AppendLine($"键={key}");
            sb.AppendLine($"XX={m.XX.ToString("0.######", CultureInfo.InvariantCulture)}");
            sb.AppendLine($"XY={m.XY.ToString("0.######", CultureInfo.InvariantCulture)}");
            sb.AppendLine($"YX={m.YX.ToString("0.######", CultureInfo.InvariantCulture)}");
            sb.AppendLine($"YY={m.YY.ToString("0.######", CultureInfo.InvariantCulture)}");
            sb.AppendLine($"样本数={m.Samples}");
            sb.AppendLine();
        }

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(ConfigPath, sb.ToString(), FileEncoding);
    }

    private static bool D(string text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
           || double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value);
}
