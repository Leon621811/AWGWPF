using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AwgWpf.Beam;
using AwgWpf.Coupling;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// <summary>
/// 找最小光斑设置窗口：左边方案列表，右边参数 + 光斑曲线，底部保存。
/// 曲线是手绘 Canvas（和调平窗口一个风格），不引第三方图表库。
/// </summary>
public partial class BeamSpotWindow : Window
{
    private readonly BeamSpotViewModel _viewModel;
    private readonly DispatcherTimer _liveTimer;
    private bool _closeConfirmed;
    private bool _liveBusy;
    private bool _closed;

    public BeamSpotWindow()
    {
        _viewModel = new BeamSpotViewModel();
        DataContext = _viewModel;

        InitializeComponent();

        _liveTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _liveTimer.Tick += async (_, _) => await RefreshLiveAsync();
        _liveTimer.Start();

        BeamSpotCurveHub.Updated += OnCurveUpdated;

        Loaded += (_, _) =>
        {
            DrawCurve(BeamSpotCurveHub.Last);
            _ = RefreshLiveAsync();
        };

        Closed += (_, _) =>
        {
            _closed = true;
            _liveTimer.Stop();
            BeamSpotCurveHub.Updated -= OnCurveUpdated;
        };
    }


    // ---------------- 实时读数 ----------------

    private async Task RefreshLiveAsync()
    {
        if (_closed || _liveBusy)
            return;

        _liveBusy = true;
        try
        {
            if (_viewModel.IsBusy)
                return;

            var service = BeamProfilerHub.Service;
            if (!service.IsConnected)
            {
                _viewModel.LiveText = "—（光斑仪未连接）";
                return;
            }

            var metric = _viewModel.Selected?.Model.Metric ?? BeamSpotMetric.ClipWidth;
            var slit = Math.Max(1, BeamProfilerHub.Settings.SlitWidthMicrons);
            var width = await BeamSpotRunner.ReadWidthAsync(slit, metric, 1, CancellationToken.None)
                .ConfigureAwait(true);
            _viewModel.LiveText = width is null ? "—（读不到光斑）" : $"{width.Value:0.###} μm";
        }
        catch
        {
            // 刷新失败不影响窗口
        }
        finally
        {
            _liveBusy = false;
        }
    }

    // ---------------- 曲线绘制 ----------------

    private void OnCurveUpdated(BeamSpotCurve curve)
    {
        try
        {
            if (!Dispatcher.CheckAccess())
            {
                Dispatcher.BeginInvoke(new Action(() => DrawCurve(curve)));
                return;
            }

            DrawCurve(curve);
        }
        catch
        {
            // 画图失败不影响扫描
        }
    }

    private void DrawCurve(BeamSpotCurve? curve)
    {
        CurveCanvas.Children.Clear();

        if (curve is null || curve.Count < 2)
        {
            CurveSummary.Text = "还没有曲线：选好方案点「试走一次」就会画在这里";
            return;
        }

        CurveSummary.Text = curve.Summary +
                            (string.IsNullOrWhiteSpace(curve.Note) ? "" : $"（{curve.Note}）");

        const double left = 64, right = 24, top = 16, bottom = 44;
        var w = CurveCanvas.Width;
        var h = CurveCanvas.Height;
        var pw = Math.Max(20, w - left - right);
        var ph = Math.Max(20, h - top - bottom);

        var minX = curve.MinPosition;
        var maxX = curve.MaxPosition;
        if (maxX - minX < 1e-9)
        {
            minX -= 10;
            maxX += 10;
        }

        var minY = curve.MinWidth;
        var maxY = curve.MaxWidthValue;
        if (maxY - minY < 1e-6)
            maxY = minY + 1;

        var pad = (maxY - minY) * 0.15;
        minY -= pad;
        maxY += pad;

        double X(double x) => left + (x - minX) / (maxX - minX) * pw;
        double Y(double y) => top + (maxY - y) / (maxY - minY) * ph;

        var gridBrush = new SolidColorBrush(Color.FromRgb(0xE6, 0xEA, 0xEF));
        var axisBrush = new SolidColorBrush(Color.FromRgb(0x8C, 0x99, 0xA8));
        var lineBrush = new SolidColorBrush(Color.FromRgb(0x2C, 0x52, 0x82));
        var bestBrush = new SolidColorBrush(Color.FromRgb(0xC5, 0x30, 0x30));
        var movedBrush = new SolidColorBrush(Color.FromRgb(0x2F, 0x85, 0x5A));
        var limitBrush = new SolidColorBrush(Color.FromRgb(0xB7, 0x7B, 0x1E));

        void AddLine(double x1, double y1, double x2, double y2, Brush stroke, double thickness = 1,
            DoubleCollection? dash = null)
        {
            var sh = new Line
            {
                X1 = x1,
                Y1 = y1,
                X2 = x2,
                Y2 = y2,
                Stroke = stroke,
                StrokeThickness = thickness,
                SnapsToDevicePixels = true
            };
            if (dash is not null)
                sh.StrokeDashArray = dash;
            CurveCanvas.Children.Add(sh);
        }

        void AddText(string text, double x, double y, double size, Brush brush, bool right = false)
        {
            var tb = new TextBlock
            {
                Text = text,
                FontSize = size,
                Foreground = brush,
                FontFamily = new FontFamily("Microsoft YaHei UI")
            };
            tb.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(tb, right ? x - tb.DesiredSize.Width : x);
            Canvas.SetTop(tb, y);
            CurveCanvas.Children.Add(tb);
        }

        AddLine(left, top, left, top + ph, axisBrush);
        AddLine(left, top + ph, left + pw, top + ph, axisBrush);

        for (var i = 0; i <= 4; i++)
        {
            var y = Y(minY + (maxY - minY) * i / 4);
            if (i is > 0 and < 4)
                AddLine(left, y, left + pw, y, gridBrush);
            AddText($"{minY + (maxY - minY) * i / 4:0.##}", left - 6, y - 8, 10, axisBrush, right: true);
        }

        for (var i = 0; i <= 4; i++)
        {
            var x = X(minX + (maxX - minX) * i / 4);
            if (i is > 0 and < 4)
                AddLine(x, top, x, top + ph, gridBrush);
            AddText($"{minX + (maxX - minX) * i / 4:0.##}", x - 14, top + ph + 6, 10, axisBrush);
        }

        AddText("光斑宽度(μm)", 4, top - 2, 10, axisBrush);
        AddText(curve.AxisName, left + pw - 8, top + ph + 22, 10, axisBrush);

        // 曲线
        var poly = new Polyline
        {
            Stroke = lineBrush,
            StrokeThickness = 1.8,
            StrokeLineJoin = PenLineJoin.Round
        };
        foreach (var pt in curve.Points)
            poly.Points.Add(new Point(X(pt.Position), Y(pt.Width)));
        CurveCanvas.Children.Add(poly);

        foreach (var pt in curve.Points)
        {
            var dot = new Ellipse
            {
                Width = 4.5,
                Height = 4.5,
                Fill = lineBrush
            };
            Canvas.SetLeft(dot, X(pt.Position) - 2.25);
            Canvas.SetTop(dot, Y(pt.Width) - 2.25);
            CurveCanvas.Children.Add(dot);
        }

        // 谷位
        var bx = X(curve.BestPosition);
        AddLine(bx, top, bx, top + ph, bestBrush, 1.4, new DoubleCollection { 3, 3 });
        AddText($"最小 {curve.BestPosition:0.###}（{curve.BestWidth:0.###}μm）", bx + 4, top + 2, 10.5, bestBrush);

        var bestDot = new Ellipse
        {
            Width = 9,
            Height = 9,
            Stroke = bestBrush,
            StrokeThickness = 2,
            Fill = Brushes.White
        };
        Canvas.SetLeft(bestDot, bx - 4.5);
        Canvas.SetTop(bestDot, Y(curve.BestWidth) - 4.5);
        CurveCanvas.Children.Add(bestDot);

        // 已走到哪
        if (!double.IsNaN(curve.MovedTo) && Math.Abs(curve.MovedTo - curve.BestPosition) > 1e-6)
        {
            var mx = X(curve.MovedTo);
            AddLine(mx, top, mx, top + ph, movedBrush, 1.2, new DoubleCollection { 2, 2 });
            AddText($"已走到 {curve.MovedTo:0.###}", mx + 4, top + ph - 16, 10.5, movedBrush);
        }

        // 最大宽度（无光保护）参考线
        if (curve.MaxWidth > 0 && curve.MaxWidth < maxY && curve.MaxWidth > minY)
        {
            var ly = Y(curve.MaxWidth);
            AddLine(left, ly, left + pw, ly, limitBrush, 1, new DoubleCollection { 4, 3 });
            AddText($"最大宽度 {curve.MaxWidth:0.#}", left + 4, ly - 14, 10, limitBrush);
        }
    }

    // ---------------- 按钮 ----------------

    private void BtnAdd_Click(object sender, RoutedEventArgs e) => _viewModel.AddProfile();

    private void BtnDuplicate_Click(object sender, RoutedEventArgs e) => _viewModel.DuplicateSelected();

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        if (MessageBox.Show(this, $"删除方案「{_viewModel.Selected.Name}」？", "找最小光斑设置",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _viewModel.RemoveSelected();
    }

    private void BtnUp_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelected(-1);

    private void BtnDown_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelected(1);

    private async void BtnRead_Click(object sender, RoutedEventArgs e)
    {
        await RefreshLiveAsync();
        _viewModel.NotifyEdited();
    }

    private async void BtnTest_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        var profile = _viewModel.Selected.Model;
        if (!BeamProfilerHub.Service.IsConnected)
        {
            MessageBox.Show(this,
                "光斑仪没连上。\n\n先到主界面「光束分析」页连接 BP209（或在设备设置里勾自动连接）再试。",
                "找最小光斑设置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var answer = MessageBox.Show(this,
            $"即将按「{profile.Name}」真实扫描：\n" +
            $"  扫描轴：{profile.AxisName}" + (profile.HasAxis2 ? $" + {profile.Axis2Name}" : "") + "\n" +
            $"  粗扫 ±{profile.Range:0.###} / 步距 {profile.Step:0.###}（{profile.StepCount} 点）\n" +
            $"  细扫 ±{profile.FineRange:0.###} / 步距 {profile.FineStep:0.###}\n" +
            $"  速度 {profile.SpeedPps:0} pps\n\n" +
            "扫描轴会真的移动，确认工件/夹具不会撞到？",
            "找最小光斑设置", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            return;

        await _viewModel.TestAsync();
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.CancelTest();
        _viewModel.StatusText = "已请求停止（正在急停扫描轴）";
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e) => SaveOrReport();

    private bool SaveOrReport()
    {
        if (_viewModel.Save())
        {
            MessageBox.Show(this,
                $"已保存到：\n{BeamSpotHub.ConfigPath}\n\n" +
                "流程里「找最小光斑」选这个方案名即可直接用（不用重启程序）。",
                "找最小光斑设置", MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        MessageBox.Show(this, _viewModel.StatusText, "找最小光斑设置",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!System.IO.File.Exists(BeamSpotLog.Path))
                BeamSpotLog.Write("（打开日志时文件不存在，已创建）");

            Process.Start(new ProcessStartInfo(BeamSpotLog.Path) { UseShellExecute = true });
            _viewModel.StatusText = $"日志：{BeamSpotLog.Path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开日志失败：{ex.Message}\n\n路径：{BeamSpotLog.Path}",
                "找最小光斑设置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            var stop = MessageBox.Show(this, "正在扫描，先停止再关闭吗？", "找最小光斑设置",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (stop == MessageBoxResult.Yes)
                _viewModel.CancelTest();

            e.Cancel = true;
            return;
        }

        if (_closeConfirmed || !_viewModel.IsDirty)
        {
            _liveTimer.Stop();
            return;
        }

        var result = MessageBox.Show(this, "有未保存的修改，是否保存？", "找最小光斑设置",
            MessageBoxButton.YesNoCancel, MessageBoxImage.Question);

        if (result == MessageBoxResult.Cancel)
        {
            e.Cancel = true;
            return;
        }

        if (result == MessageBoxResult.Yes && !SaveOrReport())
        {
            e.Cancel = true;
            return;
        }

        _closeConfirmed = true;
        _liveTimer.Stop();
    }
}
