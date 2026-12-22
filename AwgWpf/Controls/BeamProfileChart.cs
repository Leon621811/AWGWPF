using System.Globalization;
using System.Windows;
using System.Windows.Media;
using AwgWpf.Beam;

namespace AwgWpf.Controls;

/// <summary>单条 X 或 Y 狭缝截面曲线（归一化强度），用于对齐时观察光斑形态。</summary>
public sealed class BeamProfileChart : FrameworkElement
{
    private static readonly Typeface LabelTypeface = new("Microsoft YaHei UI");
    private static readonly Brush AxisBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x5B, 0x6B, 0x7C)));
    private static readonly Brush GridBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xE6, 0xEC, 0xF2)));
    private static readonly Brush EmptyBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF7, 0xFA, 0xFC)));
    private static readonly Brush EmptyTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x8A, 0x9A, 0xAA)));
    private static readonly Pen BorderPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xC9, 0xD6, 0xE2)), 1));
    private static readonly Pen GridPen = Freeze(new Pen(GridBrush, 1));
    private static readonly Pen MarkerPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(190, 0x4A, 0x55, 0x68)), 1)
    {
        DashStyle = new DashStyle(new double[] { 4, 3 }, 0)
    });

    /// Presentation 依赖属性（支持绑定）。
    public static readonly DependencyProperty PresentationProperty = DependencyProperty.Register(
        nameof(Presentation), typeof(BeamPresentation), typeof(BeamProfileChart),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    /// Orientation 依赖属性（X/Y 方向）。
    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(
        nameof(Orientation), typeof(string), typeof(BeamProfileChart),
        new FrameworkPropertyMetadata("X", FrameworkPropertyMetadataOptions.AffectsRender));

    /// 要显示的光斑数据。
    public BeamPresentation? Presentation
    {
        get => (BeamPresentation?)GetValue(PresentationProperty);
        set => SetValue(PresentationProperty, value);
    }

    /// 显示方向（X 或 Y）。
    public string Orientation
    {
        get => (string)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 40 || height < 30)
            return;

        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));

        var data = Presentation;
        var isX = !string.Equals(Orientation, "Y", StringComparison.OrdinalIgnoreCase);
        var positions = isX ? data?.XPositions : data?.YPositions;
        var values = isX ? data?.XValues : data?.YValues;
        var marker = isX ? (data?.XMarker ?? 0) : (data?.YMarker ?? 0);

        if (data is null || positions is null || values is null || positions.Length < 2 || values.Length < 2)
        {
            dc.DrawRectangle(EmptyBrush, null, new Rect(0, 0, width, height));
            DrawText(dc, isX ? "X 截面 · 等待数据" : "Y 截面 · 等待数据",
                width / 2, height / 2, 12, EmptyTextBrush, TextAlignment.Center);
            return;
        }

        var accent = isX
            ? Freeze(new SolidColorBrush(Color.FromRgb(0x2B, 0x6C, 0xB0)))
            : Freeze(new SolidColorBrush(Color.FromRgb(0xC5, 0x30, 0x30)));
        var fill = isX
            ? Freeze(new LinearGradientBrush(Color.FromArgb(70, 0x2B, 0x6C, 0xB0), Color.FromArgb(0, 0x2B, 0x6C, 0xB0), 90))
            : Freeze(new LinearGradientBrush(Color.FromArgb(70, 0xC5, 0x30, 0x30), Color.FromArgb(0, 0xC5, 0x30, 0x30), 90));

        const double leftMargin = 42;
        const double rightMargin = 10;
        const double topMargin = 26;
        const double bottomMargin = 26;
        var plot = new Rect(
            leftMargin, topMargin,
            Math.Max(1, width - leftMargin - rightMargin),
            Math.Max(1, height - topMargin - bottomMargin));

        for (var i = 0; i <= 4; i++)
        {
            var x = plot.Left + plot.Width * i / 4.0;
            var y = plot.Top + plot.Height * i / 4.0;
            dc.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            dc.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
        }

        // 数据范围：位置用实际范围，强度固定 0~1（归一化）
        var minX = positions[0];
        var maxX = positions[0];
        for (var i = 1; i < positions.Length; i++)
        {
            if (positions[i] < minX) minX = positions[i];
            if (positions[i] > maxX) maxX = positions[i];
        }

        if (Math.Abs(maxX - minX) < 1e-9)
        {
            minX -= 100;
            maxX += 100;
        }

        Point MapPoint(double position, double value)
        {
            var px = plot.Left + (position - minX) / (maxX - minX) * plot.Width;
            var py = plot.Bottom - Math.Clamp(value, 0, 1) * plot.Height;
            return new Point(px, py);
        }

        // 面积填充
        var area = new StreamGeometry();
        using (var ctx = area.Open())
        {
            ctx.BeginFigure(new Point(plot.Left, plot.Bottom), true, true);
            for (var i = 0; i < positions.Length; i++)
                ctx.LineTo(MapPoint(positions[i], values[i]), true, false);
            ctx.LineTo(new Point(plot.Right, plot.Bottom), true, false);
        }

        area.Freeze();
        dc.DrawGeometry(fill, null, area);

        // 曲线
        var curve = new StreamGeometry();
        using (var ctx = curve.Open())
        {
            ctx.BeginFigure(MapPoint(positions[0], values[0]), false, false);
            for (var i = 1; i < positions.Length; i++)
                ctx.LineTo(MapPoint(positions[i], values[i]), true, false);
        }

        curve.Freeze();
        dc.DrawGeometry(null, new Pen(accent, 1.6), curve);

        // 质心标记
        if (marker >= minX && marker <= maxX && plot.Width > 20)
        {
            var mx = plot.Left + (marker - minX) / (maxX - minX) * plot.Width;
            dc.DrawLine(MarkerPen, new Point(mx, plot.Top), new Point(mx, plot.Bottom));
        }

        dc.DrawRectangle(null, BorderPen, plot);

        // 坐标文字
        for (var i = 0; i <= 4; i++)
        {
            var value = minX + (maxX - minX) * i / 4.0;
            var x = plot.Left + plot.Width * i / 4.0;
            DrawText(dc, FormatAxis(value), x, plot.Bottom + 4, 9, AxisBrush, TextAlignment.Center, width: 46);
        }

        // 强度轴 0 / 0.5 / 1.0
        DrawText(dc, "1.0", plot.Left - 5, plot.Top - 4, 8, AxisBrush, TextAlignment.Right, width: 38);
        DrawText(dc, "0.5", plot.Left - 5, plot.Top + plot.Height / 2 - 4, 8, AxisBrush, TextAlignment.Right, width: 38);
        DrawText(dc, "0", plot.Left - 5, plot.Bottom - 9, 8, AxisBrush, TextAlignment.Right, width: 38);

        DrawText(dc, isX ? "X (µm)" : "Y (µm)", plot.Left + plot.Width / 2, plot.Bottom + 16, 9, AxisBrush,
            TextAlignment.Center, width: 60);
        DrawText(dc, isX ? "X 截面" : "Y 截面", 8, 5, 11,
            Freeze(new SolidColorBrush(Color.FromRgb(0x1A, 0x20, 0x2C))), TextAlignment.Left);
        DrawText(dc, "归一化强度", plot.Right - 60, 7, 9, AxisBrush, TextAlignment.Left);
    }

    private static void DrawText(DrawingContext dc, string text, double x, double y, double size, Brush brush,
        TextAlignment alignment, double width = 100)
    {
        var formatted = new FormattedText(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            LabelTypeface,
            size,
            brush,
            1.0);

        var dx = alignment switch
        {
            TextAlignment.Right => x - formatted.Width,
            TextAlignment.Center => x - formatted.Width / 2,
            _ => x
        };
        dc.DrawText(formatted, new Point(dx, y));
    }

    private static string FormatAxis(double value)
        => Math.Abs(value) < 0.0005 ? "0" : value.ToString("0", CultureInfo.CurrentCulture);

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }

    private enum TextAlignment
    {
        Left,
        Center,
        Right
    }
}
