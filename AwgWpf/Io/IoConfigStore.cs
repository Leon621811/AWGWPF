using System.IO;
using System.Text;

namespace AwgWpf.Io;

/// <summary>
/// IO 功能表读写（Configuration\IO.ini，GBK，段名 = 功能 Key）。
/// 首次运行时若还没有 IO.ini，会生成默认功能列表，并尝试从原工程 Setting.INI 的
/// [输入IO] / [输出IO] 导入卡号/位号（旧编码：1~12=卡1，101~112=卡2，201~212=卡3，301~312=卡4）。
/// </summary>
public sealed class IoConfigStore
{
    private static readonly Encoding IniEncoding = CreateEncoding();
    private readonly object _cacheGate = new();
    private List<IoFunctionConfig>? _cachedRows;
    private DateTime _cachedWriteUtc;
    private long _cachedLength = -1;

    public IoConfigStore(string? path = null) => Path = path ?? DefaultPath;

    /// 配置文件完整路径。
    public string Path { get; }

    /// <summary>固定使用程序目录下的 Configuration\IO.ini（和 Motor.ini 一样：配置跟程序走）。</summary>
    public static string DefaultPath
        => AwgWpf.Infrastructure.Storage.AppPaths.ConfigPath("IO.ini");

    /// <summary>加载 IO 功能表；文件不存在时返回默认列表（并尝试导入旧 Setting.INI）。</summary>
    public List<IoFunctionConfig> Load()
    {
        var info = new FileInfo(Path);
        if (info.Exists)
        {
            lock (_cacheGate)
            {
                if (_cachedRows is not null
                    && _cachedLength == info.Length
                    && _cachedWriteUtc == info.LastWriteTimeUtc)
                    return new List<IoFunctionConfig>(_cachedRows);
            }
        }

        List<IoFunctionConfig> rows;

        if (info.Exists)
        {
            rows = ParseFunctions(File.ReadAllBytes(Path));
        }
        else
        {
            rows = IoDefaults.Create();
            TryApplyLegacy(rows);
        }

        // 老 IO.ini 里可能没有三色灯三行；补上（未配置卡号/位号），供 IO 设置里配置
        EnsureTowerLights(rows);

        if (info.Exists)
        {
            lock (_cacheGate)
            {
                _cachedRows = new List<IoFunctionConfig>(rows);
                _cachedWriteUtc = info.LastWriteTimeUtc;
                _cachedLength = info.Length;
            }
        }
        return rows;
    }

    private static void EnsureTowerLights(IList<IoFunctionConfig> rows)
    {
        for (var i = IoDefaults.TowerLights.Length - 1; i >= 0; i--)
        {
            var (key, name) = IoDefaults.TowerLights[i];
            if (rows.Any(r => string.Equals(r.Key, key, StringComparison.Ordinal)))
                continue;

            rows.Insert(0, new IoFunctionConfig
            {
                Key = key,
                Name = name,
                Direction = IoDirection.Output,
                Note = "三色灯：待配置卡号/位号"
            });
        }

        // 蜂鸣器：老 IO.ini 里没有这一行时补上；如果现场已经手工建了“蜂鸣器/报警器/Buzzer”之类的功能行，就不再重复添加。
        if (!rows.Any(IsBuzzer))
        {
            var index = Math.Min(IoDefaults.TowerLights.Length, rows.Count);
            rows.Insert(index, new IoFunctionConfig
            {
                Key = IoDefaults.Buzzer.Key,
                Name = IoDefaults.Buzzer.Name,
                Direction = IoDirection.Output,
                Note = "三色灯蜂鸣器：待配置卡号/位号（报警/急停时随红灯响）"
            });
        }

        static bool IsBuzzer(IoFunctionConfig row)
            => string.Equals(row.Key, IoDefaults.Buzzer.Key, StringComparison.Ordinal)
               || (row.IsOutput && IoDefaults.IsBuzzerName(row.Name));
    }

    /// <summary>保存 IO 功能表。</summary>
    public void Save(IEnumerable<IoFunctionConfig> rows)
    {
        var materialized = rows.ToList();
        var sb = new StringBuilder();
        sb.AppendLine("; AWG 耦合系统 - IO 功能表（Data\\Configuration\\IO.ini，可由 AWG_CONFIG_DIR 覆盖）");
        sb.AppendLine("; 卡号 1~4，位号 1~12；有效电平：低/高；旧配置编码：1~12=卡1，101~112=卡2，201~212=卡3，301~312=卡4");
        sb.AppendLine();

        foreach (var row in materialized)
        {
            sb.Append('[').Append(row.Key).Append(']').AppendLine();
            sb.AppendLine($"功能名={row.Name}");
            sb.AppendLine($"类型={row.DirectionText}");
            sb.AppendLine($"卡号={row.Card}");
            sb.AppendLine($"位号={row.Bit}");
            sb.AppendLine($"有效电平={row.LevelText}");
            sb.AppendLine($"说明={row.Note}");
            sb.AppendLine($"启用={(row.Enabled ? "是" : "否")}");
            sb.AppendLine();
        }

        var dir = System.IO.Path.GetDirectoryName(Path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllBytes(Path, IniEncoding.GetBytes(sb.ToString()));
        var info = new FileInfo(Path);
        lock (_cacheGate)
        {
            _cachedRows = new List<IoFunctionConfig>(materialized);
            _cachedWriteUtc = info.LastWriteTimeUtc;
            _cachedLength = info.Length;
        }
    }

    /// <summary>
    /// 从原工程 Setting.INI 的 [输入IO]/[输出IO] 导入卡号/位号，按 Key 的数字后缀对应 1..N。
    /// <paramref name="onlyUnconfigured"/> = true 时只填充卡号/位号为 0 的行，已配置的行保持不变
    /// （这样保存过的 IO.ini 永远优先，手动导入不会覆盖现场配置）。
    /// 返回是否找到了旧配置文件。
    /// </summary>
    public static bool TryApplyLegacy(IList<IoFunctionConfig> rows, bool onlyUnconfigured = false)
    {
        var legacyPath = FindLegacySettingIni();
        if (legacyPath is null)
            return false;

        var doc = ParseDocument(File.ReadAllBytes(legacyPath));
        var inputs = ReadLegacySection(doc, "输入IO");
        var outputs = ReadLegacySection(doc, "输出IO");

        ApplyLegacyDirection(rows, IoDirection.Output, outputs, "输出");
        ApplyLegacyDirection(rows, IoDirection.Input, inputs, "输入");
        return true;

        void ApplyLegacyDirection(IList<IoFunctionConfig> rows, IoDirection direction,
            Dictionary<int, int> mapping, string keyPrefix)
        {
            // 按 Key 的数字后缀对应旧 Setting.INI 的 1..N（自定义行不参与导入，避免错位）；
            // 旧配置里重复指向同一个物理点的（例如 输出15/16 都填了 1），只保留第一个，避免测试时误动作。
            var used = new HashSet<(int Card, int Bit)>();

            if (onlyUnconfigured)
            {
                // 已被 IO.ini 配置过的点先占位，避免导入时把未配置行映射到已用的点上
                foreach (var r in rows)
                {
                    if (r.Direction == direction && r.IsConfigured)
                        used.Add((r.Card, r.Bit));
                }
            }

            for (var i = 0; i < rows.Count; i++)
            {
                var row = rows[i];
                if (row.Direction != direction)
                    continue;
                if (onlyUnconfigured && row.IsConfigured)
                    continue;
                if (!TryKeyIndex(row.Key, keyPrefix, out var index))
                    continue;
                if (!mapping.TryGetValue(index, out var raw))
                    continue;
                if (!TryDecodeLegacy(raw, out var card, out var bit))
                    continue;

                if (!used.Add((card, bit)))
                {
                    rows[i] = row with
                    {
                        Note = $"旧配置与其它功能重复（卡{card}/位{bit}），未导入，请手动确认"
                    };
                    continue;
                }

                rows[i] = row with
                {
                    Card = card,
                    Bit = bit,
                    Note = "旧 Setting.INI 导入"
                };
            }
        }

        static bool TryKeyIndex(string key, string prefix, out int index)
        {
            index = 0;
            return key.StartsWith(prefix, StringComparison.Ordinal)
                   && int.TryParse(key[prefix.Length..], out index);
        }
    }

    /// <summary>旧编码 → 卡号/位号：卡号 = 值/100 + 1，位号 = 值%100。</summary>
    public static bool TryDecodeLegacy(int value, out int card, out int bit)
    {
        card = 0;
        bit = 0;
        if (value <= 0)
            return false;

        card = value / 100 + 1;
        bit = value % 100;
        return card is >= 1 and <= IoDefaults.MaxCard && bit is >= 1 and <= IoDefaults.PointsPerCard;
    }

    /// <summary>查找原工程 Setting.INI：程序目录 Configuration 优先，其次旧工程目录。</summary>
    public static string? FindLegacySettingIni()
    {
        var localDir = AwgWpf.Infrastructure.Storage.AppPaths.ConfigurationDirectory;
        foreach (var name in new[] { "Setting.INI", "Setting.ini" })
        {
            var local = System.IO.Path.Combine(localDir, name);
            if (File.Exists(local))
                return local;
        }

        foreach (var name in new[] { "Setting.INI", "Setting.ini" })
        {
            var legacy = System.IO.Path.Combine(@"D:\AWG耦合系统\bin\Debug\Configuration", name);
            if (File.Exists(legacy))
                return legacy;
        }

        return null;
    }

    // ---------------- 解析 ----------------

    private static List<IoFunctionConfig> ParseFunctions(byte[] bytes)
    {
        var doc = ParseDocument(bytes);
        var result = new List<IoFunctionConfig>();

        foreach (var section in doc.Values)
        {
            var typeText = section.Get("类型");
            if (string.IsNullOrWhiteSpace(typeText))
                continue; // 非功能段

            var direction = typeText.Trim() == "输入" ? IoDirection.Input : IoDirection.Output;
            var levelText = section.Get("有效电平").Trim();
            var activeLow = levelText != "高" && levelText != "1";

            result.Add(new IoFunctionConfig
            {
                Key = section.Name,
                Name = section.Get("功能名").Trim() is { Length: > 0 } name ? name : section.Name,
                Direction = direction,
                Card = (int)section.GetDouble("卡号", 0),
                Bit = (int)section.GetDouble("位号", 0),
                ActiveLow = activeLow,
                Note = section.Get("说明"),
                Enabled = section.Get("启用").Trim() != "否"
            });
        }

        return result;
    }

    private static Dictionary<int, int> ReadLegacySection(Dictionary<string, IniSection> doc, string sectionName)
    {
        var map = new Dictionary<int, int>();
        if (!doc.TryGetValue(sectionName, out var section))
            return map;

        foreach (var (key, value) in section.Values)
        {
            if (int.TryParse(key.Trim(), out var index) && int.TryParse(value.Trim(), out var raw))
                map[index] = raw;
        }

        return map;
    }

    private static Dictionary<string, IniSection> ParseDocument(byte[] bytes)
    {
        var doc = new Dictionary<string, IniSection>(StringComparer.OrdinalIgnoreCase);
        var text = IniEncoding.GetString(bytes);
        IniSection? current = null;

        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith(';') || line.StartsWith('#'))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var name = line[1..^1].Trim();
                if (!doc.TryGetValue(name, out current))
                {
                    current = new IniSection(name);
                    doc[name] = current;
                }
                // 同名段（旧 Setting.INI 有重复的 [输出IO]）继续写入，后出现的键覆盖前面的
                continue;
            }

            var idx = line.IndexOf('=');
            if (current is not null && idx > 0)
                current.Values[line[..idx].Trim()] = line[(idx + 1)..].Trim();
        }

        return doc;
    }

    private static Encoding CreateEncoding()
    {
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            return Encoding.GetEncoding(936);
        }
        catch
        {
            return Encoding.UTF8;
        }
    }

    private sealed class IniSection
    {
        public IniSection(string name) => Name = name;

        /// 名称。
        public string Name { get; }

        public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

        public string Get(string key) => Values.TryGetValue(key, out var value) ? value : "";

        public double GetDouble(string key, double fallback)
            => double.TryParse(Get(key), out var value) ? value : fallback;
    }
}
