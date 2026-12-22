using System.Windows;
using System.Windows.Controls;

namespace AwgWpf.Views;

/// 占位视图：尚未实现的页签显示标题与提示文字。
public partial class PlaceholderView : UserControl
{
    /// Title 依赖属性。
    public static readonly DependencyProperty TitleProperty =
        DependencyProperty.Register(nameof(Title), typeof(string), typeof(PlaceholderView),
            new PropertyMetadata(string.Empty));

    /// Hint 依赖属性。
    public static readonly DependencyProperty HintProperty =
        DependencyProperty.Register(nameof(Hint), typeof(string), typeof(PlaceholderView),
            new PropertyMetadata(string.Empty));

    /// 构造占位视图。
    public PlaceholderView()
    {
        InitializeComponent();
    }

    /// 占位页标题。
    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    /// 占位提示文字。
    public string Hint
    {
        get => (string)GetValue(HintProperty);
        set => SetValue(HintProperty, value);
    }
}
