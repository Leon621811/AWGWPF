using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using AwgWpf.Coupling;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// <summary>
/// 调平方案设置（压力法）：独立的一套参数，保存到 <c>Configuration\ParallelAlign.ini</c>。
/// 流程里用「调平行（压力法）」+ 方案名引用。
/// </summary>
public partial class ParallelAlignWindow : Window
{
    private readonly ParallelAlignViewModel _viewModel;
    private readonly DispatcherTimer _liveTimer;
    private bool _closeConfirmed;
    private bool _liveBusy;
    private bool _syncingTabs;

    public ParallelAlignWindow()
    {
        InitializeComponent();

        var work = SystemParameters.WorkArea;
        MaxHeight = Math.Max(560, work.Height - 24);
        MinHeight = Math.Min(MinHeight, MaxHeight);
        if (Height > MaxHeight)
            Height = MaxHeight;

        MaxWidth = Math.Max(1000, work.Width - 16);
        if (Width > MaxWidth)
            Width = MaxWidth;

        _viewModel = new ParallelAlignViewModel();
        DataContext = _viewModel;
        _viewModel.PropertyChanged += OnViewModelPropertyChanged;
        SyncTabsToProfile();

        _liveTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(Sensor.SensorConfig.ClampRefreshInterval(Sensor.SensorHub.RefreshIntervalMs))
        };
        _liveTimer.Tick += async (_, _) => await RefreshLiveAsync();
        Sensor.SensorHub.RefreshIntervalChanged += OnRefreshIntervalChanged;
        Loaded += (_, _) =>
        {
            _liveTimer.Start();
            DrawCurve(ParallelAlignCurveHub.Last);
        };
        Closed += (_, _) =>
        {
            _liveTimer.Stop();
            Sensor.SensorHub.RefreshIntervalChanged -= OnRefreshIntervalChanged;
            ParallelAlignCurveHub.Updated -= OnCurveUpdated;
        };

        ParallelAlignCurveHub.Updated += OnCurveUpdated;

        AddHandler(LostKeyboardFocusEvent,
            new System.Windows.Input.KeyboardFocusChangedEventHandler(OnLostFocus), true);
    }

    private void OnRefreshIntervalChanged(int intervalMs)
        => _liveTimer.Interval = TimeSpan.FromMilliseconds(Sensor.SensorConfig.ClampRefreshInterval(intervalMs));

    private void OnLostFocus(object sender, System.Windows.Input.KeyboardFocusChangedEventArgs e)
    {
        if (e.NewFocus is null or Window)
            _viewModel.RefreshSummary();
    }

    private async Task RefreshLiveAsync()
    {
        if (_liveBusy)
            return;

        _liveBusy = true;
        try
        {
            await _viewModel.RefreshLiveAsync();
        }
        finally
        {
            _liveBusy = false;
        }
    }

    // ---------------- 方案增删 ----------------

    private void BtnAdd_Click(object sender, RoutedEventArgs e) => _viewModel.AddProfile();

    private void BtnDuplicate_Click(object sender, RoutedEventArgs e) => _viewModel.DuplicateSelected();

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is not { } row)
            return;

        if (MessageBox.Show(this, $"确定删除调平方案「{row.Name}」？\n（点「保存」之前不会写入配置文件）",
                "删除方案", MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
            _viewModel.RemoveSelected();
    }

    private void BtnUp_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelected(-1);

    private void BtnDown_Click(object sender, RoutedEventArgs e) => _viewModel.MoveSelected(1);

    // ---------------- 试调 ----------------

    private async void BtnReadPressure_Click(object sender, RoutedEventArgs e) => await RefreshLiveAsync();

    private async void BtnTest_Click(object sender, RoutedEventArgs e)
    {
        var profile = _viewModel.SelectedProfile;
        if (profile is null || _viewModel.IsBusy)
            return;

        var axes = profile.Axes.Count == 0 ? "（未配 θ 轴）" : string.Join(" + ", profile.Axes);
        var detail = profile.IsPressureCurve
            ? $"做法：{profile.MeasureModeText}\n" +
              $"阈值压力：{profile.CurveThreshold:0.###}（力上限 {profile.ForceLimit:0.###}）\n" +
              $"θ 轴：{axes} × {profile.Rounds} 轮\n" +
              $"扫描：±{profile.HalfAngleDegrees:0.##}° / {profile.Points} 点，" +
              $"{(profile.ScanFromCenter ? "从中间开始" : "从一端开始")}，" +
              $"{(profile.DoublePass ? "双向扫描" : "单向扫描")}"
            : profile.IsGeometric
            ? $"做法：{profile.MeasureModeText}\n" +
              $"沿 X 修正轴：{profile.TiltXAxisName}{(profile.TiltXReversed ? "（反向）" : "")}\n" +
              $"沿 Y 修正轴：{profile.TiltYAxisName}{(profile.TiltYReversed ? "（反向）" : "")}\n" +
              $"取点间距：±{profile.ProbeSpanUm:0.###}μm，轮数：{profile.Rounds}\n" +
              (profile.IsFourPoint
                  ? $"取点力：{profile.ProbeForce:0.###}（上限 {profile.ForceLimit:0.###}）\n" +
                    $"取点：{profile.XAxisName}/{profile.YAxisName} 四个位置"
                  : $"间隙传感器：{profile.GapSensorName}\n取点：中心 / X+ / Y+ 三个位置（不接触）")
            : profile.IsThetaYDepthPeak
            ? $"做法：{profile.MeasureModeText}\n" +
              $"压轴：{profile.ZAxisName}，调平轴：{profile.ThetaAxisName}\n" +
              $"目标力增量：{profile.TargetForce:0.###}（上限 {profile.ForceLimit:0.###}）\n" +
              $"扫描：±{profile.HalfAngleDegrees:0.##}° / {profile.Points} 点，最大扩展 ±{profile.MaxAngleDegrees:0.##}°\n" +
              $"θY 中心 X偏置：{profile.ThetaYPivotOffsetXUm:+0;-0;0}μm，Z偏置：{profile.ThetaYPivotOffsetZUm:+0;-0;0}μm，" +
              $"接触区半长：{profile.ThetaYContactHalfLengthUm:0}μm\n" +
              $"自动额外卸力包络：{profile.ThetaYSafeRotationEnvelopeUm:0.###}μm"
            : $"传感器：{profile.SensorName}\n压轴：{profile.ZAxisName}\n" +
              $"θ 轴：{axes} × {profile.Rounds} 轮\n" +
              $"目标力：{profile.TargetForce:0.###}（上限 {profile.ForceLimit:0.###}）\n" +
              $"扫描：±{profile.HalfAngleDegrees:0.##}° / {profile.Points} 点";

        var warning = profile.IsPressureCurve
            ? "会压到阈值压力、锁住 Z，然后正负两个方向转 θ。请确认转轴行程里没有会被挤到的线/夹具。"
            : profile.IsFourPoint
            ? "会反复抬起 Z、平移 X/Y、再轻压取点（取点力很小）。请确认取点范围内都能压、行程里没有障碍。"
            : profile.IsGapThreePoint
                ? "只平移 X/Y 读间隙，不压合。请确认 Z 已经抬开、行程里没有障碍。"
                : profile.IsThetaYDepthPeak
                    ? "会反复抬 Z、转 θY、再轻压。程序按填写的偏心尺寸额外退开；首次试调请用较小目标力、半角和最大角度，并确认实际回转半径没有填小。"
                : "会反复压合、来回转 θ 轴：请确认行程内没有会被压坏的东西，操作员的手也离开机构。";

        if (MessageBox.Show(this,
                $"按方案「{profile.Name}」真的调一次？\n\n{detail}\n\n{warning}\n" +
                "过程中可点「停止（急停各轴）」。",
                "试调确认", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No) != MessageBoxResult.Yes)
            return;

        try
        {
            await _viewModel.TestAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"试调异常：{ex.Message}", "调平方案设置",
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private async void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.StopAxisAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"停止失败：{ex.Message}", "调平方案设置",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------- 方案类型页签 ↔ 方案 --------------------------------

    private static ParallelAlignMeasureMode ModeAtTab(int index) => index switch
    {
        1 => ParallelAlignMeasureMode.PressurePeak,
        2 => ParallelAlignMeasureMode.PressureCurve,
        3 => ParallelAlignMeasureMode.Stiffness,
        4 => ParallelAlignMeasureMode.Depth,
        5 => ParallelAlignMeasureMode.GapThreePoint,
        6 => ParallelAlignMeasureMode.ThetaYDepthPeak,
        _ => ParallelAlignMeasureMode.FourPoint
    };

    private static int TabIndexOfMode(ParallelAlignMeasureMode mode) => mode switch
    {
        ParallelAlignMeasureMode.PressurePeak => 1,
        ParallelAlignMeasureMode.PressureCurve => 2,
        ParallelAlignMeasureMode.Stiffness => 3,
        ParallelAlignMeasureMode.Depth => 4,
        ParallelAlignMeasureMode.GapThreePoint => 5,
        ParallelAlignMeasureMode.ThetaYDepthPeak => 6,
        _ => 0
    };

    private void SyncTabsToProfile()
    {
        var profile = _viewModel.SelectedProfile;
        if (profile is null)
            return;

        _syncingTabs = true;
        try
        {
            MethodTabs.SelectedIndex = TabIndexOfMode(profile.MeasureMode);
        }
        finally
        {
            _syncingTabs = false;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(ParallelAlignViewModel.Selected))
            SyncTabsToProfile();
    }

    private void MethodTabs_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        // 页签内部的 ComboBox 也会冒泡 SelectionChanged 上来，只处理页签自己的
        if (_syncingTabs || !ReferenceEquals(e.OriginalSource, MethodTabs))
            return;

        var profile = _viewModel.SelectedProfile;
        if (profile is null)
            return;

        var mode = ModeAtTab(MethodTabs.SelectedIndex);
        if (profile.MeasureMode == mode)
            return;

        profile.MeasureMode = mode;
        if (mode == ParallelAlignMeasureMode.ThetaYDepthPeak)
        {
            var thetaY = AwgWpf.Motion.MotionHub.Axes.FirstOrDefault(a =>
            {
                if (a.Kind != AwgWpf.Motor.AxisKind.Rotary)
                    return false;
                var text = (a.DisplayName + a.Key).Replace(" ", "", StringComparison.Ordinal);
                return text.Contains("θY", StringComparison.OrdinalIgnoreCase)
                       || text.Contains("ThetaY", StringComparison.OrdinalIgnoreCase);
            });
            if (thetaY is not null)
                profile.ThetaAxisName = thetaY.DisplayName;
        }
        _viewModel.NotifyEdited();
    }

    // ---------------- 压力曲线绘制 ----------------

    private void OnCurveUpdated(ParallelAlignCurve curve)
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
            // 画图失败不影响调平
        }
    }

    /// <summary>
    /// 画压力曲线：横轴 θ（°），纵轴压力增量（kPa），虚线 = 阈值，红线 = 极值角，绿线 = 已转到的角。
    /// 手绘（不引第三方图表库），只有几百行 Canvas 子元素，性能足够。
    /// </summary>
    private void DrawCurve(ParallelAlignCurve? curve)
    {
        CurveCanvas.Children.Clear();

        if (curve is null || curve.Count < 2)
        {
            CurveSummary.Text = "还没有曲线：用「压力曲线（阈值定高）」或「深度（恒力找Z）」方案点「试调一次」就会画在这里";
            return;
        }

        CurveSummary.Text = curve.Summary +
                            (string.IsNullOrWhiteSpace(curve.Note) ? "" : $"（{curve.Note}）");

        const double left = 64, right = 20, top = 16, bottom = 44;
        var w = CurveCanvas.Width;
        var h = CurveCanvas.Height;
        var pw = Math.Max(20, w - left - right);
        var ph = Math.Max(20, h - top - bottom);

        var minA = curve.MinAngle;
        var maxA = curve.MaxAngle;
        if (maxA - minA < 1e-9)
        {
            minA -= 0.1;
            maxA += 0.1;
        }

        var minP = curve.MinPressure;
        var maxP = curve.MaxPressure;
        if (maxP - minP < 1e-6)
            maxP = minP + 1;

        var pad = (maxP - minP) * 0.12;
        minP -= pad;
        maxP += pad;

        double X(double a) => left + (a - minA) / (maxA - minA) * pw;
        double Y(double p) => top + (maxP - p) / (maxP - minP) * ph;

        var gridBrush = new SolidColorBrush(Color.FromRgb(0xE6, 0xEA, 0xEF));
        var axisBrush = new SolidColorBrush(Color.FromRgb(0x8C, 0x99, 0xA8));
        var lineBrush = new SolidColorBrush(Color.FromRgb(0x2C, 0x52, 0x82));
        var bestBrush = new SolidColorBrush(Color.FromRgb(0xC5, 0x30, 0x30));
        var movedBrush = new SolidColorBrush(Color.FromRgb(0x2F, 0x85, 0x5A));
        var thresholdBrush = new SolidColorBrush(Color.FromRgb(0xB7, 0x7B, 0x1E));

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

        // 边框与刻度
        AddLine(left, top, left, top + ph, axisBrush);
        AddLine(left, top + ph, left + pw, top + ph, axisBrush);

        for (var i = 0; i <= 4; i++)
        {
            var p = minP + (maxP - minP) * i / 4;
            var y = Y(p);
            if (i is > 0 and < 4)
                AddLine(left, y, left + pw, y, gridBrush);
            AddText($"{p:0.##}", left - 6, y - 8, 10, axisBrush, right: true);
        }

        for (var i = 0; i <= 4; i++)
        {
            var a = minA + (maxA - minA) * i / 4;
            var x = X(a);
            if (i is > 0 and < 4)
                AddLine(x, top, x, top + ph, gridBrush);
            AddText($"{a:0.###}°", x - 14, top + ph + 6, 10, axisBrush);
        }

        AddText($"{curve.ValueName}({curve.ValueUnit})", 4, top - 2, 10, axisBrush);
        AddText("θ", left + pw - 8, top + ph + 22, 10, axisBrush);

        // 阈值线
        if (curve.Threshold > minP && curve.Threshold < maxP)
        {
            var ty = Y(curve.Threshold);
            AddLine(left, ty, left + pw, ty, thresholdBrush, 1, new DoubleCollection { 4, 3 });
            AddText($"参考 {curve.Threshold:0.##}{curve.ValueUnit}", left + 4, ty - 14, 10, thresholdBrush);
        }

        // 曲线
        var poly = new Polyline
        {
            Stroke = lineBrush,
            StrokeThickness = 1.8,
            StrokeLineJoin = PenLineJoin.Round
        };
        foreach (var pt in curve.Points)
            poly.Points.Add(new Point(X(pt.Angle), Y(pt.Pressure)));
        CurveCanvas.Children.Add(poly);

        foreach (var pt in curve.Points)
        {
            var dot = new Ellipse
            {
                Width = 5,
                Height = 5,
                Fill = lineBrush
            };
            Canvas.SetLeft(dot, X(pt.Angle) - 2.5);
            Canvas.SetTop(dot, Y(pt.Pressure) - 2.5);
            CurveCanvas.Children.Add(dot);
        }

        // 极值角
        var bx = X(curve.BestAngle);
        AddLine(bx, top, bx, top + ph, bestBrush, 1.4, new DoubleCollection { 3, 3 });
        AddText($"{(curve.IsMinimum ? "谷" : "峰")} θ={curve.BestAngle:0.####}°", bx + 4, top + 2, 10.5, bestBrush);

        var bestDot = new Ellipse
        {
            Width = 9,
            Height = 9,
            Stroke = bestBrush,
            StrokeThickness = 2,
            Fill = Brushes.White
        };
        Canvas.SetLeft(bestDot, bx - 4.5);
        Canvas.SetTop(bestDot, Y(curve.BestPressure) - 4.5);
        CurveCanvas.Children.Add(bestDot);

        // 已转到的角度
        if (!double.IsNaN(curve.BestAngleMoved) && Math.Abs(curve.BestAngleMoved - curve.BestAngle) > 1e-6)
        {
            var mx = X(curve.BestAngleMoved);
            AddLine(mx, top, mx, top + ph, movedBrush, 1.2, new DoubleCollection { 2, 2 });
            AddText($"已转到 {curve.BestAngleMoved:0.####}°", mx + 4, top + ph - 16, 10.5, movedBrush);
        }
    }

    // ---------------- 保存 / 关闭 ----------------

    private void BtnSave_Click(object sender, RoutedEventArgs e) => SaveOrReport();

    private bool SaveOrReport()
    {
        if (_viewModel.Save())
        {
            MessageBox.Show(this,
                $"已保存到：\n{ParallelAlignHub.ConfigPath}\n\n" +
                "流程里「调平行（压力法）」选这个方案名即可直接用（不用重启程序）。",
                "调平方案设置", MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        MessageBox.Show(this, _viewModel.StatusText, "调平方案设置",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!System.IO.File.Exists(ParallelAlignLog.Path))
                ParallelAlignLog.Write("（打开日志时文件不存在，已创建）");

            Process.Start(new ProcessStartInfo(ParallelAlignLog.Path) { UseShellExecute = true });
            _viewModel.StatusText = $"日志：{ParallelAlignLog.Path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开日志失败：{ex.Message}\n\n路径：{ParallelAlignLog.Path}",
                "调平方案设置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            var stop = MessageBox.Show(this, "调平正在进行，先停止再关闭吗？", "调平方案设置",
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

        var result = MessageBox.Show(this, "有未保存的修改，是否保存？", "调平方案设置",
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
