using System.Text;

namespace AwgWpf.Infrastructure.Ini;

/// <summary>
/// 重复段名的处理方式。现场两类文件的真实差异：
/// IO.ini 中同名段要合并（多次出现的输入/输出定义累加）；Motor.ini 中同名段要各自独立（14 个轴段）。
/// </summary>
public enum DuplicateSectionPolicy
{
    /// <summary>同名段合并到第一段（IO.ini）。</summary>
    Merge,

    /// <summary>同名段各自保留为独立段（Motor.ini）。</summary>
    KeepSeparate
}

/// <summary>
/// 写回方式。当前只实现 <see cref="Rewrite"/>（整文件重写，参数值与原版等价）；
/// <see cref="PreserveLayout"/> 预留给"保留注释与排版、只改值"的后续需求。
/// </summary>
public enum IniWriteMode
{
    /// <summary>整文件按 ToText() 重写，不保留原注释。</summary>
    Rewrite,

    /// <summary>预留：保留原始排版与注释，仅替换变化的键值（尚未实现）。</summary>
    PreserveLayout
}

/// <summary>INI 解析/写入选项，覆盖现网各类 ini 的编码与结构差异。</summary>
public sealed class IniOptions
{
    /// <summary>默认选项实例（UTF8-BOM 编码）；无状态，可安全共享。</summary>
    public static readonly IniOptions Default = new();

    /// <summary>
    /// 文件编码。默认 UTF8（写带 BOM）；读 Motor.ini / IO.ini 时须传 Encoding.GetEncoding(936)（GB2312），
    /// 否则中文段名与值会解析成乱码。写回时使用同一编码。
    /// </summary>
    public Encoding Encoding { get; init; } = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);

    /// <summary>注释符集合：现场文件 `;` 与 `#` 都被用作注释，均需识别。</summary>
    public char[] CommentChars { get; init; } = [';', '#'];

    /// <summary>遇到重复段名时的策略，见 <see cref="DuplicateSectionPolicy"/>。</summary>
    public DuplicateSectionPolicy DuplicateSectionPolicy { get; init; } = DuplicateSectionPolicy.KeepSeparate;

    /// <summary>写回模式，见 <see cref="IniWriteMode"/>。</summary>
    public IniWriteMode WriteMode { get; init; } = IniWriteMode.Rewrite;
}
