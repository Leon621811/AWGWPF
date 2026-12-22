using System.Collections.Generic;

namespace AwgWpf.ViewModels;

/// <summary>
/// 一组轴（例如"输入轴""输出轴""旋转轴"），用于在左侧电动控制区分组显示。
/// </summary>
public sealed class AxisGroupViewModel
{
    public AxisGroupViewModel(string title, IReadOnlyList<AxisControlViewModel> axes)
    {
        Title = title;
        Axes = axes;
    }

    /// 标题。
    public string Title { get; }

    public IReadOnlyList<AxisControlViewModel> Axes { get; }
}
