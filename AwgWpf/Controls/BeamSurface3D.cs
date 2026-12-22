using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AwgWpf.Beam;

namespace AwgWpf.Controls;

/// <summary>
/// 仿 Thorlabs Beam 的 3D 光强曲面：把 2D 重建后的光斑贴到曲面上，
/// 鼠标拖动旋转、滚轮缩放、双击复位。
/// </summary>
public sealed class BeamSurface3D : Grid
{
    private static readonly Brush BackgroundBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xF7, 0xFA, 0xFC)));
    private static readonly Brush HintBrush = Freeze(new SolidColorBrush(Color.FromRgb(0x71, 0x80, 0x90)));
    private static readonly Brush PlaneBrush = Freeze(new SolidColorBrush(Color.FromRgb(0xE8, 0xEF, 0xF6)));

    private readonly Viewport3D _viewport;
    private readonly PerspectiveCamera _camera;
    private readonly ModelVisual3D _surfaceRoot;
    private readonly ModelVisual3D _basePlane;
    private readonly TextBlock _emptyText;
    private readonly TextBlock _hint;

    private double _yaw = 0.42;
    private double _pitch = 0.78;
    private double _distance = 2.8;
    private Point _lastMouse;
    private bool _dragging;

    /// Presentation 依赖属性（支持绑定）。
    public static readonly DependencyProperty PresentationProperty = DependencyProperty.Register(
        nameof(Presentation), typeof(BeamPresentation), typeof(BeamSurface3D),
        new PropertyMetadata(null, (d, _) => ((BeamSurface3D)d).RebuildSurface()));

    /// EmptyText 依赖属性（支持绑定）。
    public static readonly DependencyProperty EmptyTextProperty = DependencyProperty.Register(
        nameof(EmptyText), typeof(string), typeof(BeamSurface3D),
        new PropertyMetadata("等待扫描数据", (d, e) =>
        {
            var control = (BeamSurface3D)d;
            if (control._emptyText is not null)
                control._emptyText.Text = e.NewValue as string ?? "等待扫描数据";
        }));

    /// 无数据时显示的占位文本。
    public string EmptyText
    {
        get => (string)GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    /// 构造 3D 表面图控件。
    public BeamSurface3D()
    {
        Background = BackgroundBrush;
        ClipToBounds = true;

        _camera = new PerspectiveCamera
        {
            FieldOfView = 42,
            NearPlaneDistance = 0.05,
            FarPlaneDistance = 100
        };
        UpdateCamera();

        _viewport = new Viewport3D { Camera = _camera, ClipToBounds = true };
        Children.Add(_viewport);

        _viewport.Children.Add(new ModelVisual3D
        {
            Content = new AmbientLight(Color.FromRgb(0xFF, 0xFF, 0xFF))
        });

        _basePlane = CreateBasePlane();
        _viewport.Children.Add(_basePlane);

        _surfaceRoot = new ModelVisual3D();
        _viewport.Children.Add(_surfaceRoot);

        var overlay = new Grid { IsHitTestVisible = false };
        _hint = new TextBlock
        {
            Text = "拖动旋转 · 滚轮缩放 · 双击复位",
            FontSize = 9.5,
            Foreground = HintBrush,
            Margin = new Thickness(0, 0, 8, 4),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Bottom
        };
        overlay.Children.Add(_hint);

        _emptyText = new TextBlock
        {
            Text = "等待扫描数据",
            FontSize = 12,
            Foreground = HintBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        overlay.Children.Add(_emptyText);
        Children.Add(overlay);

        MouseLeftButtonDown += OnMouseDown;
        MouseMove += OnMouseMove;
        MouseLeftButtonUp += OnMouseUp;
        MouseWheel += OnMouseWheel;
        SizeChanged += (_, _) => RebuildSurface();
    }

    /// 要显示的光斑数据。
    public BeamPresentation? Presentation
    {
        get => (BeamPresentation?)GetValue(PresentationProperty);
        set => SetValue(PresentationProperty, value);
    }

    private void RebuildSurface()
    {
        var presentation = Presentation;
        var surface = presentation?.Surface;
        var texture = presentation?.Texture;

        // 3D 优先用光斑附近的 192×192 细节曲面；全景 96×96 对 200 µm 光斑只有 2 格，
        // 放大后一定是大三角形 / 像素块。
        if (presentation?.DetailSurface is { } detail
            && detail.GetLength(0) >= 2 && detail.GetLength(1) >= 2
            && presentation.DetailTexture is not null)
        {
            surface = detail;
            texture = presentation.DetailTexture;
        }

        _surfaceRoot.Content = null;
        if (surface is null || texture is null || surface.GetLength(0) < 2 || surface.GetLength(1) < 2)
        {
            _emptyText.Visibility = Visibility.Visible;
            _hint.Visibility = Visibility.Collapsed;
            return;
        }

        _emptyText.Visibility = Visibility.Collapsed;
        _hint.Visibility = Visibility.Visible;

        var rows = surface.GetLength(0);
        var cols = surface.GetLength(1);
        var positions = new Point3DCollection(rows * cols);
        var texCoords = new PointCollection(rows * cols);
        var indices = new Int32Collection((rows - 1) * (cols - 1) * 6);

        for (var j = 0; j < rows; j++)
        {
            var y = (j / (rows - 1.0) - 0.5) * 2.0;
            for (var i = 0; i < cols; i++)
            {
                var x = (i / (cols - 1.0) - 0.5) * 2.0;
                var z = Math.Clamp(surface[j, i], 0, 1) * 0.62;
                positions.Add(new Point3D(x, y, z));
                // 2D 纹理第 0 行在顶部（最大 Y），3D 的 j=0 是 Y 最小侧
                texCoords.Add(new Point(i / (cols - 1.0), 1 - j / (rows - 1.0)));
            }
        }

        for (var j = 0; j < rows - 1; j++)
        {
            for (var i = 0; i < cols - 1; i++)
            {
                var a = j * cols + i;
                var b = a + 1;
                var c = a + cols;
                var d = c + 1;
                indices.Add(a);
                indices.Add(b);
                indices.Add(c);
                indices.Add(b);
                indices.Add(d);
                indices.Add(c);
            }
        }

        var mesh = new MeshGeometry3D
        {
            Positions = positions,
            TextureCoordinates = texCoords,
            TriangleIndices = indices
        };
        mesh.Freeze();

        var brush = new ImageBrush(texture)
        {
            Stretch = Stretch.Fill,
            ViewportUnits = BrushMappingMode.RelativeToBoundingBox
        };
        brush.Freeze();

        var material = new DiffuseMaterial(brush);
        material.Freeze();

        var model = new GeometryModel3D(mesh, material)
        {
            BackMaterial = material
        };
        model.Freeze();

        _surfaceRoot.Content = model;
    }

    private static ModelVisual3D CreateBasePlane()
    {
        var mesh = new MeshGeometry3D
        {
            Positions = new Point3DCollection
            {
                new(-1.02, -1.02, -0.015),
                new(1.02, -1.02, -0.015),
                new(1.02, 1.02, -0.015),
                new(-1.02, 1.02, -0.015)
            },
            TriangleIndices = new Int32Collection { 0, 1, 2, 0, 2, 3 }
        };
        mesh.Freeze();
        var material = new DiffuseMaterial(PlaneBrush);
        material.Freeze();
        var model = new GeometryModel3D(mesh, material) { BackMaterial = material };
        model.Freeze();
        return new ModelVisual3D { Content = model };
    }

    private void UpdateCamera()
    {
        const double targetZ = 0.18;
        var target = new Point3D(0, 0, targetZ);
        var cosPitch = Math.Cos(_pitch);
        var position = new Point3D(
            target.X + _distance * cosPitch * Math.Sin(_yaw),
            target.Y - _distance * cosPitch * Math.Cos(_yaw),
            target.Z + _distance * Math.Sin(_pitch));

        _camera.Position = position;
        _camera.LookDirection = target - position;
        _camera.UpDirection = new Vector3D(0, 0, 1);
    }

    private void ResetCamera()
    {
        _yaw = 0.42;
        _pitch = 0.78;
        _distance = 2.8;
        UpdateCamera();
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            ResetCamera();
            e.Handled = true;
            return;
        }

        _dragging = true;
        _lastMouse = e.GetPosition(this);
        CaptureMouse();
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging)
            return;

        var point = e.GetPosition(this);
        var dx = point.X - _lastMouse.X;
        var dy = point.Y - _lastMouse.Y;
        _lastMouse = point;

        _yaw += dx * 0.008;
        _pitch = Math.Clamp(_pitch + dy * 0.006, 0.06, 1.35);
        UpdateCamera();
        e.Handled = true;
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
            return;

        _dragging = false;
        ReleaseMouseCapture();
        e.Handled = true;
    }

    private void OnMouseWheel(object sender, MouseWheelEventArgs e)
    {
        _distance = Math.Clamp(_distance - e.Delta * 0.0015, 1.7, 8.0);
        UpdateCamera();
        e.Handled = true;
    }

    private static T Freeze<T>(T freezable) where T : Freezable
    {
        freezable.Freeze();
        return freezable;
    }
}
