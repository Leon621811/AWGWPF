using System.IO;
using System.Text;

namespace AwgWpf.Infrastructure.Ini;

/// <summary>
/// 通用 INI 文档：解析 / 保存 / 原子写。
/// 段名、键名、键顺序按原文保留；重复段按 IniOptions.DuplicateSectionPolicy 处理。
/// <para>设计动机：现场有 24 份 ini，编码混用（Motor.ini / IO.ini 为 GB2312，其余 UTF8-BOM），
/// 段名含中文、存在重复段。本类把"解析时不丢信息、写回时编码不变"作为硬约束。</para>
/// </summary>
public sealed class IniDocument
{
    // 用 List 而非 Dictionary 保存段，是为了保留段在文件中的原始先后顺序。
    private readonly List<IniSection> _sections = [];
    private readonly IniOptions _options;

    /// <summary>私有构造：统一由 <see cref="Load"/> / <see cref="Parse"/> 创建，确保 options 一定非空。</summary>
    private IniDocument(IniOptions options) => _options = options;

    /// <summary>按原文顺序排列的全部段（只读视图）。</summary>
    public IReadOnlyList<IniSection> Sections => _sections;

    /// <summary>
    /// 从磁盘加载并按 <paramref name="options"/> 指定的编码解码。
    /// <para>文件不存在时返回空文档而不是抛异常——首次运行时模板/历史配置可能尚未落盘，
    /// 让调用方拿到空文档后走缺省值分支即可。</para>
    /// </summary>
    /// <param name="path">ini 文件完整路径。</param>
    /// <param name="options">解析选项；为 null 时用 <see cref="IniOptions.Default"/>（UTF8-BOM）。
    /// 读 Motor.ini / IO.ini 必须显式传 GB2312(936)，否则中文段名会乱码。</param>
    public static IniDocument Load(string path, IniOptions? options = null)
    {
        options ??= IniOptions.Default;
        if (!File.Exists(path))
            return new IniDocument(options);

        // 必须按原始字节解码：File.ReadAllText 固定用 UTF8，会把 GB2312 文件读成乱码。
        var text = options.Encoding.GetString(File.ReadAllBytes(path));
        return Parse(text, options);
    }

    /// <summary>
    /// 解析 ini 文本。规则：空行与注释行跳过；[段名] 开新段；键=值 归入当前段。
    /// <para>行首/行尾空白会被裁掉；键值以第一个 '=' 分隔，值内部允许再出现 '='。</para>
    /// </summary>
    /// <param name="text">已解码的完整 ini 文本。</param>
    /// <param name="options">解析选项；为 null 时用默认选项。</param>
    /// <returns>保留段顺序与键顺序的文档对象。</returns>
    public static IniDocument Parse(string text, IniOptions? options = null)
    {
        options ??= IniOptions.Default;
        var doc = new IniDocument(options);
        // 段名查找忽略大小写，但保留首次出现时的原始拼写。
        var byName = new Dictionary<string, IniSection>(StringComparer.OrdinalIgnoreCase);

        IniSection? current = null;
        // 统一先把 CRLF 折成 LF，兼容 Windows/Unix 两种换行的现场文件。
        foreach (var raw in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || IsComment(line, options.CommentChars))
                continue;

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var name = line[1..^1].Trim();
                // Merge：同名段内容合并到第一段（IO.ini 依赖此行为）；
                // KeepSeparate：同名段各自独立（Motor.ini 的多个同名轴段）。
                if (options.DuplicateSectionPolicy == DuplicateSectionPolicy.Merge
                    && byName.TryGetValue(name, out var existing))
                {
                    current = existing;
                }
                else
                {
                    current = new IniSection(name);
                    doc._sections.Add(current);
                    byName[name] = current;
                }
                continue;
            }

            var idx = line.IndexOf('=');
            // idx > 0 保证键名非空，且必须已经进入某个段（current 非空）才记录键值。
            if (current is not null && idx > 0)
                current.Set(line[..idx].Trim(), line[(idx + 1)..].Trim());
        }

        return doc;
    }

    /// <summary>取同名段（忽略大小写）；不存在时新建并追加到末尾。</summary>
    /// <param name="sectionName">段名。</param>
    /// <returns>已存在或新建的段。</returns>
    public IniSection GetOrAdd(string sectionName)
    {
        var section = _sections.FirstOrDefault(s =>
            string.Equals(s.Name, sectionName, StringComparison.OrdinalIgnoreCase));
        if (section is not null)
            return section;

        section = new IniSection(sectionName);
        _sections.Add(section);
        return section;
    }

    /// <summary>尝试按段名（忽略大小写）取段；找不到时返回 false 且 <paramref name="section"/> 为 null。</summary>
    public bool TryGet(string sectionName, out IniSection section)
    {
        var found = _sections.FirstOrDefault(s =>
            string.Equals(s.Name, sectionName, StringComparison.OrdinalIgnoreCase));
        section = found!;
        return found is not null;
    }

    /// <summary>序列化为 ini 文本：每段以 [名] 开头、键值紧随、段间空一行。编码在 <see cref="Save"/> 时决定。</summary>
    public string ToText()
    {
        var sb = new StringBuilder();
        foreach (var section in _sections)
        {
            sb.Append('[').Append(section.Name).Append(']').Append('\n');
            foreach (var kv in section.Values)
                sb.Append(kv.Key).Append('=').Append(kv.Value).Append('\n');
            sb.Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>原子写：先写 .tmp，再 File.Replace 替换目标，掉电不会截断配置文件。</summary>
    /// <param name="path">目标 ini 路径。</param>
    public void Save(string path)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        // 沿用加载时的同一编码写回，避免"读 GB2312、写 UTF8"悄悄改变文件编码。
        AwgWpf.Infrastructure.Storage.AtomicFile.WriteAllText(path, ToText(), _options.Encoding);
    }

    /// <summary>判断行首是否命中任一注释符（';' 或 '#'）。</summary>
    private static bool IsComment(string line, char[] commentChars)
    {
        foreach (var c in commentChars)
            if (line.StartsWith(c))
                return true;
        return false;
    }
}
