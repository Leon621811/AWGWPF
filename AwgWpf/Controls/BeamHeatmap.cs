using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using AwgWpf.Beam;

namespace AwgWpf.Controls;

/// <summary>
/// 索雷博 Beam 风格的 2D 光斑投影：彩色光强图 + µm 坐标轴 + 色标 + 十字光标。
/// 支持鼠标滚轮缩放、按住左键拖动平移、双击复位。
/// </summary>
public sealed class BeamHeatmap : FrameworkElement
{
    private const double MaxZoom = 64.0;

    private static readonly Typeface LabelTypeface = new("Microsoft YaHei UI");
    private static readonly Brush AxisBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x5B, 0x6B, 0x7C)));
    private static readonly Brush GridBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xE6, 0xEC, 0xF2)));
    private static readonly Brush EmptyBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF7, 0xFA, 0xFC)));
    private static readonly Brush EmptyTextBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x8A, 0x9A, 0xAA)));
    private static readonly Pen BorderPen = Freeze(new Pen(new SolidColorBrush(Color.FromRgb(0xC9, 0xD6, 0xE2)), 1));
    private static readonly Pen GridPen = Freeze(new Pen(GridBrush, 1));
    private static readonly Pen MarkerPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(235, 80, 255, 120)), 1.4)
    {
        DashStyle = new DashStyle(new double[] { 4, 3 }, 0)
    });
    private static readonly Pen MarkerShadowPen = Freeze(new Pen(new SolidColorBrush(Color.FromArgb(120, 0, 0, 0)), 2.2));
    private static readonly Brush ColorBarBorderBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xC9, 0xD6, 0xE2)));
    private static readonly Brush ZoomBackgroundBrush = Freeze(new SolidColorBrush(Color.FromArgb(160, 0, 0, 0)));
    private static readonly LinearGradientBrush ColorBarBrush = CreateColorBarBrush(BeamColorMapKind.Rainbow);
    private static readonly LinearGradientBrush GrayBarBrush = CreateColorBarBrush(BeamColorMapKind.Gray);

    private double _fullXMin;
    private double _fullXMax;
    private double _fullYMin;
    private double _fullYMax;
    private bool _hasView;
    private double _zoom = 1.0;
    private double _fixedZoom = 1.0;
    private double _centerX;
    private double _centerY;
    private Rect _lastImageRect = Rect.Empty;

    private bool _panning;
    private Point _panStart;
    private double _panCenterX;
    private double _panCenterY;

    /// Presentation 依赖属性（支持绑定）。
    public static readonly DependencyProperty PresentationProperty = DependencyProperty.Register(
        nameof(Presentation), typeof(BeamPresentation), typeof(BeamHeatmap),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, OnPresentationChanged));

    /// EmptyText 依赖属性（支持绑定）。
    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(
        nameof(EmptyText), typeof(string), typeof(BeamHeatmap),
        new FrameworkPropertyMetadata("未连接 BP209", FrameworkPropertyMetadataOptions.AffectsRender));

    /// 构造光斑热力图控件。
    public BeamHeatmap()
    {
        ClipToBounds = true;
        Focusable = true;
        Cursor = Cursors.Arrow;

        // 2D 固定刻度：不订阅滚轮缩放/拖动平移，避免刻度线跟着光斑一起动。
    }

    /// 要显示的光斑数据。
    public BeamPresentation? Presentation
    {
        get => (BeamPresentation?)GetValue(PresentationProperty);
        set => SetValue(PresentationProperty, value);
    }

    /// 无数据时显示的占位文本。
    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    /// <summary>
    /// 固定视野的放大倍数：中心始终是探测器中心，刻度随倍数缩放，但不跟随光斑。
    /// </summary>
    public double ZoomFactor
    {
        get => _fixedZoom;
        set
        {
            _fixedZoom = Math.Clamp(value, 1.0, MaxZoom);
            _zoom = _fixedZoom;
            if (_hasView)
            {
                _centerX = (_fullXMin + _fullXMax) / 2;
                _centerY = (_fullYMin + _fullYMax) / 2;
            }

            InvalidateVisual();
        }
    }

    private static void OnPresentationChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var control = (BeamHeatmap)d;
        control.SyncView((BeamPresentation?)e.NewValue);
    }

    protected override HitTestResult? HitTestCore(PointHitTestParameters hitTestParameters)
        => new PointHitTestResult(this, hitTestParameters.HitPoint);

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);
        var width = ActualWidth;
        var height = ActualHeight;
        if (width < 40 || height < 30)
            return;

        dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, width, height));

        var data = Presentation;
        if (data is null || !data.HasImage)
        {
            _lastImageRect = Rect.Empty;
            _hasView = false;
            dc.DrawRectangle(EmptyBrush, null, new Rect(0, 0, width, height));
            DrawCenteredText(dc, EmptyText, width / 2, height / 2, 13, EmptyTextBrush);
            return;
        }

        // 每帧同步一次范围（固定显示范围时不会重置 zoom）
        SyncView(data);

        const double leftMargin = 88;
        const double rightMargin = 12;
        const double topMargin = 20;
        const double bottomMargin = 32;
        var plot = new Rect(
            leftMargin, topMargin,
            Math.Max(1, width - leftMargin - rightMargin),
            Math.Max(1, height - topMargin - bottomMargin));

        // 保持 X/Y 的物理比例，圆形光斑不会被拉成椭圆
        var fullWidth = Math.Max(1e-9, _fullXMax - _fullXMin);
        var fullHeight = Math.Max(1e-9, _fullYMax - _fullYMin);
        var dataAspect = fullWidth / fullHeight;
        var imageWidth = plot.Width;
        var imageHeight = imageWidth / Math.Max(0.05, dataAspect);
        if (imageHeight > plot.Height)
        {
            imageHeight = plot.Height;
            imageWidth = imageHeight * dataAspect;
        }

        var imageRect = new Rect(
            plot.Left + (plot.Width - imageWidth) / 2,
            plot.Top + (plot.Height - imageHeight) / 2,
            imageWidth, imageHeight);
        _lastImageRect = imageRect;

        var viewWidth = fullWidth / _zoom;
        var viewHeight = fullHeight / _zoom;
        var viewXMin = _centerX - viewWidth / 2;
        var viewXMax = _centerX + viewWidth / 2;
        var viewYMin = _centerY - viewHeight / 2;
        var viewYMax = _centerY + viewHeight / 2;

        // 坐标网格（限制在图像区域内）
        for (var i = 0; i <= 4; i++)
        {
            var x = imageRect.Left + imageRect.Width * i / 4.0;
            var y = imageRect.Top + imageRect.Height * i / 4.0;
            dc.DrawLine(GridPen, new Point(x, imageRect.Top), new Point(x, imageRect.Bottom));
            dc.DrawLine(GridPen, new Point(imageRect.Left, y), new Point(imageRect.Right, y));
        }

        // 光强图：先画全景纹理，再把光斑附近的细节纹理叠加到对应坐标区域。
        // 不能只在“放大时”切换到细节纹理：缩小时 X 峰值可能离 0 只有十几微米，
        // 全景 512 纹理一个像素约 17.6 µm，会被量化到 0 附近，看起来就和表格对不上。
        if (data.Texture is not null)
        {
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
            var fullWidthTex = Math.Max(1e-9, _fullXMax - _fullXMin);
            var fullHeightTex = Math.Max(1e-9, _fullYMax - _fullYMin);
            var fullViewbox = new Rect(
                Math.Clamp((viewXMin - _fullXMin) / fullWidthTex, 0, 1),
                Math.Clamp((_fullYMax - viewYMax) / fullHeightTex, 0, 1),
                Math.Clamp(viewWidth / fullWidthTex, 0, 1),
                Math.Clamp(viewHeight / fullHeightTex, 0, 1));

            var fullBrush = new ImageBrush(data.Texture)
            {
                ViewboxUnits = BrushMappingMode.RelativeToBoundingBox,
                Viewbox = fullViewbox,
                Stretch = Stretch.Fill
            };
            RenderOptions.SetBitmapScalingMode(fullBrush, BitmapScalingMode.HighQuality);
            fullBrush.Freeze();
            dc.DrawRectangle(fullBrush, null, imageRect);

            // 细节纹理覆盖 DetailX/Y 范围；按当前 view 映射成屏幕矩形后叠加，裁剪在图像区内。
            if (data.DetailTexture is not null
                && data.DetailXMax > data.DetailXMin && data.DetailYMax > data.DetailYMin)
            {
                var detailLeft = imageRect.Left + (data.DetailXMin - viewXMin) / viewWidth * imageRect.Width;
                var detailRight = imageRect.Left + (data.DetailXMax - viewXMin) / viewWidth * imageRect.Width;
                var detailTop = imageRect.Top + (viewYMax - data.DetailYMax) / viewHeight * imageRect.Height;
                var detailBottom = imageRect.Top + (viewYMax - data.DetailYMin) / viewHeight * imageRect.Height;
                var detailRect = new Rect(detailLeft, detailTop,
                    Math.Max(0, detailRight - detailLeft), Math.Max(0, detailBottom - detailTop));

                if (detailRect.Width > 0.5 && detailRect.Height > 0.5
                    && detailRect.IntersectsWith(imageRect))
                {
                    var detailBrush = new ImageBrush(data.DetailTexture)
                    {
                        Stretch = Stretch.Fill
                    };
                    RenderOptions.SetBitmapScalingMode(detailBrush, BitmapScalingMode.HighQuality);
                    detailBrush.Freeze();
                    dc.PushClip(new RectangleGeometry(imageRect));
                    dc.DrawRectangle(detailBrush, null, detailRect);
                    dc.Pop();
                }
            }
        }

        dc.DrawRectangle(null, BorderPen, imageRect);

        // Y 轴标签
        for (var i = 0; i <= 4; i++)
        {
            var value = viewYMax - viewHeight * i / 4.0;
            var y = imageRect.Top + imageRect.Height * i / 4.0;
            var text = FormatAxis(value, viewHeight);
            DrawText(dc, text, imageRect.Left - 6, y - 7, 9.5, AxisBrush, TextAlignment.Right, width: 48);
        }

        // X 轴标签
        for (var i = 0; i <= 4; i++)
        {
            var value = viewXMin + viewWidth * i / 4.0;
            var x = imageRect.Left + imageRect.Width * i / 4.0;
            var text = FormatAxis(value, viewWidth);
            // DrawText 的 Center 对齐已经会减半个文本宽度，不能再传 x-24，
            // 否则 0 标签会整体左移 24 px，负坐标光斑看起来跑到 0 右边。
            DrawText(dc, text, x, imageRect.Bottom + 5, 9.5, AxisBrush, TextAlignment.Center, width: 48);
        }

        DrawText(dc, "X (µm)", imageRect.Left + imageRect.Width / 2, imageRect.Bottom + 17, 10, AxisBrush,
            TextAlignment.Center, width: 60);
        DrawText(dc, "Y (µm)", 44, 2, 10, AxisBrush, TextAlignment.Left, width: 44);

        // 色标
        var barRect = new Rect(6, imageRect.Top, 13, imageRect.Height);
        var barBrush = data.ColorMap == BeamColorMapKind.Gray ? GrayBarBrush : ColorBarBrush;
        dc.DrawRectangle(barBrush, new Pen(ColorBarBorderBrush, 1), barRect);
        DrawText(dc, "100", 22, imageRect.Top - 2, 8.5, AxisBrush, TextAlignment.Left, width: 24);
        DrawText(dc, "0", 22, imageRect.Bottom - 9, 8.5, AxisBrush, TextAlignment.Left, width: 24);

        // 只显示峰值十字（绿）：与计算表“峰值位置 X/Y”严格对应，避免中心蓝线和峰值混看。
        var mx = imageRect.Left + (data.MarkerX - viewXMin) / Math.Max(1e-9, viewWidth) * imageRect.Width;
        var my = imageRect.Bottom - (data.MarkerY - viewYMin) / Math.Max(1e-9, viewHeight) * imageRect.Height;
        if (mx >= imageRect.Left - 1 && mx <= imageRect.Right + 1 && my >= imageRect.Top - 1 && my <= imageRect.Bottom + 1)
        {
            dc.DrawLine(MarkerShadowPen, new Point(mx, imageRect.Top), new Point(mx, imageRect.Bottom));
            dc.DrawLine(MarkerShadowPen, new Point(imageRect.Left, my), new Point(imageRect.Right, my));
            dc.DrawLine(MarkerPen, new Point(mx, imageRect.Top), new Point(mx, imageRect.Bottom));
            dc.DrawLine(MarkerPen, new Point(imageRect.Left, my), new Point(imageRect.Right, my));
            dc.DrawEllipse(null, new Pen(Brushes.LightGreen, 1.2), new Point(mx, my), 4, 4);

            // 直接把光标坐标写出来，避免把中心网格线误认成十字线
            DrawText(dc, $"峰 X {data.MarkerX:0}  Y {data.MarkerY:0}",
                imageRect.Left + 8, imageRect.Top + 5, 9.5, Brushes.LightGreen,
                TextAlignment.Left, width: 160);
        }

        // 缩放倍率
        if (_zoom > 1.001)
        {
            var zoomText = CreateText($"×{_zoom:0.0}", 9.5, Brushes.White);
            var bg = new Rect(imageRect.Right - zoomText.Width - 12, imageRect.Top + 5,
                zoomText.Width + 8, zoomText.Height + 3);
            dc.DrawRectangle(ZoomBackgroundBrush, null, bg);
            dc.DrawText(zoomText, new Point(bg.Left + 4, bg.Top + 1));
        }
    }

    /// <summary>
    /// 2D 固定全视野，不再缩放/平移；只让光斑在固定刻度上移动（官方行为）。
    /// 细节由叠加的 768×768 纹理提供，不需要放大视图。
    /// </summary>
    public void FocusOnSpot(double zoom = 8.0)
    {
        var data = Presentation;
        if (data is null || !data.HasImage)
            return;

        SetFullBounds(data);
        _hasView = true;
        _fixedZoom = 1.0;
        _zoom = 1.0;
        _centerX = (_fullXMin + _fullXMax) / 2;
        _centerY = (_fullYMin + _fullYMax) / 2;
        InvalidateVisual();
    }

    private void SyncView(BeamPresentation? data)
    {
        if (data is null || !data.HasImage)
        {
            _hasView = false;
            _zoom = 1.0;
            _lastImageRect = Rect.Empty;
            return;
        }

        // 每帧固定到全范围中心，只使用用户选择的固定放大倍数，不跟随光斑。
        SetFullBounds(data);
        _hasView = true;
        _zoom = _fixedZoom;
        _centerX = (_fullXMin + _fullXMax) / 2;
        _centerY = (_fullYMin + _fullYMax) / 2;
    }

    private void SetFullBounds(BeamPresentation data)
    {
        _fullXMin = data.XMin;
        _fullXMax = data.XMax;
        _fullYMin = data.YMin;
        _fullYMax = data.YMax;
    }

    private void ClampView()
    {
        if (!_hasView)
            return;

        var fullWidth = Math.Max(1e-9, _fullXMax - _fullXMin);
        var fullHeight = Math.Max(1e-9, _fullYMax - _fullYMin);
        var viewWidth = fullWidth / _zoom;
        var viewHeight = fullHeight / _zoom;

        // 回到 1× 时强制以坐标原点为中心，不能保留上次“定位光斑”的中心，
        // 否则十字线会看起来在 X 正方向（实际坐标是负的）。
        if (_zoom <= 1.001)
        {
            _centerX = (_fullXMin + _fullXMax) / 2;
            _centerY = (_fullYMin + _fullYMax) / 2;
            return;
        }

        _centerX = viewWidth >= fullWidth - 1e-6
            ? (_fullXMin + _fullXMax) / 2
            : Math.Clamp(_centerX, _fullXMin + viewWidth / 2, _fullXMax - viewWidth / 2);
        _centerY = viewHeight >= fullHeight - 1e-6
            ? (_fullYMin + _fullYMax) / 2
            : Math.Clamp(_centerY, _fullYMin + viewHeight / 2, _fullYMax - viewHeight / 2);
    }

    private void ResetView()
    {
        if (!_hasView)
            return;

        _zoom = 1.0;
        _centerX = (_fullXMin + _fullXMax) / 2;
        _centerY = (_fullYMin + _fullYMax) / 2;
        InvalidateVisual();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (!_hasView || Presentation is null)
            return;

        if (e.ClickCount == 2)
        {
            ResetView();
            e.Handled = true;
            return;
        }

        if (!_lastImageRect.Contains(e.GetPosition(this)))
            return;

        _panning = true;
        _panStart = e.GetPosition(this);
        _panCenterX = _centerX;
        _panCenterY = _centerY;
        CaptureMouse();
        Cursor = Cursors.SizeAll;
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_panning)
            return;

        var point = e.GetPosition(this);
        var dx = point.X - _panStart.X;
        var dy = point.Y - _panStart.Y;
        var fullWidth = Math.Max(1e-9, _fullXMax - _fullXMin);
        var fullHeight = Math.Max(1e-9, _fullYMax - _fullYMin);
        var viewWidth = fullWidth / _zoom;
        var viewHeight = fullHeight / _zoom;
        var imageWidth = Math.Max(1, _lastImageRect.Width);
        var imageHeight = Math.Max(1, _lastImageRect.Height);

        _centerX = _panCenterX - dx / imageWidth * viewWidth;
        _centerY = _panCenterY + dy / imageHeight * viewHeight;
        ClampView();
        InvalidateVisual();
        e.Handled = true;
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_panning)
            return;

        _panning = false;
        ReleaseMouseCapture();
        Cursor = Cursors.Cross;
        e.Handled = true;
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (!_hasView || Presentation is null)
            return;

        var point = e.GetPosition(this);
        var inside = _lastImageRect.Contains(point);
        var px = inside ? (point.X - _lastImageRect.Left) / Math.Max(1, _lastImageRect.Width) : 0.5;
        var py = inside ? (_lastImageRect.Bottom - point.Y) / Math.Max(1, _lastImageRect.Height) : 0.5;
        px = Math.Clamp(px, 0, 1);
        py = Math.Clamp(py, 0, 1);

        var fullWidth = Math.Max(1e-9, _fullXMax - _fullXMin);
        var fullHeight = Math.Max(1e-9, _fullYMax - _fullYMin);
        var oldViewWidth = fullWidth / _zoom;
        var oldViewHeight = fullHeight / _zoom;
        var dataX = _centerX - oldViewWidth / 2 + px * oldViewWidth;
        var dataY = _centerY - oldViewHeight / 2 + py * oldViewHeight;

        var factor = Math.Pow(1.2, e.Delta / 120.0);
        var newZoom = Math.Clamp(_zoom * factor, 1.0, MaxZoom);

        _zoom = newZoom;
        var newViewWidth = fullWidth / _zoom;
        var newViewHeight = fullHeight / _zoom;
        _centerX = dataX + (0.5 - px) * newViewWidth;
        _centerY = dataY + (0.5 - py) * newViewHeight;
        ClampView();
        InvalidateVisual();
        e.Handled = true;
    }

    private static void DrawCenteredText(DrawingContext dc, string text, double cx, double cy, double size, Brush brush)
    {
        if (string.IsNullOrWhiteSpace(text))
            return;

        var formatted = CreateText(text, size, brush);
        dc.DrawText(formatted, new Point(cx - formatted.Width / 2, cy - formatted.Height / 2));
    }

    private static void DrawText(DrawingContext dc, string text, double x, double y, double size, Brush brush,
        TextAlignment alignment, double width = 100)
    {
        var formatted = CreateText(text, size, brush);
        var dx = alignment switch
        {
            TextAlignment.Right => x,
            TextAlignment.Center => x,
            _ => x
        };

        if (alignment == TextAlignment.Right)
            dx = x - formatted.Width;
        else if (alignment == TextAlignment.Center)
            dx = x - formatted.Width / 2;

        dc.DrawText(formatted, new Point(dx, y));
    }

    private static FormattedText CreateText(string text, double size, Brush brush)
        => new(
            text,
            CultureInfo.CurrentUICulture,
            FlowDirection.LeftToRight,
            LabelTypeface,
            size,
            brush,
            1.0);

    private static string FormatAxis(double value, double range)
    {
        if (Math.Abs(value) < 0.0005)
            value = 0;
        return range < 20 ? value.ToString("0.0", CultureInfo.CurrentCulture)
            : value.ToString("0", CultureInfo.CurrentCulture);
    }

    private static LinearGradientBrush CreateColorBarBrush(BeamColorMapKind map)
    {
        var brush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 1),
            EndPoint = new Point(0, 0)
        };
        for (var i = 0; i <= 20; i++)
        {
            var v = i / 20.0;
            brush.GradientStops.Add(new GradientStop(BeamColors.Get(v, map), v));
        }

        brush.Freeze();
        return brush;
    }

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
