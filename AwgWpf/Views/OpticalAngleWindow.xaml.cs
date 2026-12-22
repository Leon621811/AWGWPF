using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using AwgWpf.Coupling;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// <summary>
/// 光角度 / 发散角计算设置窗口：左边方案，右边远近场/光开关参数 + 结果表。
/// 算法与参数含义与原工程「远近场坐标计算」页一致。
/// </summary>
public partial class OpticalAngleWindow : Window
{
    private readonly OpticalAngleViewModel _viewModel;
    private bool _closeConfirmed;

    public OpticalAngleWindow()
    {
        _viewModel = new OpticalAngleViewModel();
        DataContext = _viewModel;

        InitializeComponent();
    }

    private void BtnApplyAxes_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.ApplyRecommendedAxes(out var report))
        {
            MessageBox.Show(this, report, "套用现场推荐轴", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _viewModel.StatusText = report + "（记得点「保存」）";
        MessageBox.Show(this, report + "\n\n点「保存」后下次打开就是这个映射。", "套用现场推荐轴",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnAdd_Click(object sender, RoutedEventArgs e) => _viewModel.AddProfile();

    private void BtnDuplicate_Click(object sender, RoutedEventArgs e) => _viewModel.DuplicateSelected();

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        if (MessageBox.Show(this, $"删除方案「{_viewModel.Selected.Name}」？", "光角度设置",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _viewModel.RemoveSelected();
    }

    private async void BtnAutoAngle_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        var p = _viewModel.Selected.Model;
        var msg = $"即将自动耦合角度：\n\n  校正轴：{p.AngleCorrectionAxisX} / {p.AngleCorrectionAxisY} / {p.AngleDiffCorrectionAxis}\n" +
                  $"  目标：X={p.TargetAngleXDeg:0.####}°、Y={p.TargetAngleYDeg:0.####}°、首尾差={p.TargetAngleDiffDeg:0.####}°，合格 ±{p.AngleCoupleToleranceDeg:0.####}°\n\n" +
                  "会切光开关、移动远场轴和校正轴，确认安全后继续？";

        if (MessageBox.Show(this, msg, "自动角度耦合", MessageBoxButton.YesNo, MessageBoxImage.Question)
            != MessageBoxResult.Yes)
            return;

        var result = await _viewModel.RunAutoAngleCouplingAsync();

        MessageBox.Show(this, result.Summary, "自动角度耦合",
            MessageBoxButton.OK,
            result.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private async void BtnUniformAngle_Click(object sender, RoutedEventArgs e)
    {
        if (!_viewModel.ValidateUniformAngle(out var error))
        {
            MessageBox.Show(this, error, "均匀角度校正", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var profile = _viewModel.Selected!.Model;
        var target = UniformAngleGeometry.CalculateTargetDifferenceDeg(
            profile.UniformAngleSpanMm,
            profile.UniformAngleOutputSpacingMicrons,
            profile.FirstChannel,
            profile.LastChannel);
        var farMove = profile.MoveFarAxis
            ? $"会移动远场轴「{profile.FarAxisName}」"
            : "远场位置按当前设置使用，不自动移动";
        var message = $"即将按「{profile.Name}」执行均匀角度校正：\n\n" +
                      $"  几何跨度：{profile.UniformAngleSpanMm:0.###} mm\n" +
                      $"  输出间距：{profile.UniformAngleOutputSpacingMicrons:0.###} μm\n" +
                      $"  CH{profile.FirstChannel}→CH{profile.LastChannel} 目标首尾角差：{target:+0.####;-0.####}°\n" +
                      $"  校正轴：{profile.AngleDiffCorrectionAxis}，角度修正上限：±{profile.UniformAngleCorrectionLimitDeg:0.####}°\n" +
                      $"  超时：{profile.UniformAngleTimeoutSeconds} 秒\n\n" +
                      $"将测量首尾通道、试探并复位校正轴，再执行限幅修正并用 BP209 复测验证；{farMove}。" +
                      "\n确认现场安全后继续？";

        if (MessageBox.Show(this, message, "均匀角度校正",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var result = await _viewModel.RunUniformAngleCorrectionAsync();
        MessageBox.Show(this, result.Summary, "均匀角度校正",
            MessageBoxButton.OK,
            result.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private async void BtnRun_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        var profile = _viewModel.Selected.Model;
        var msg = $"即将按「{profile.Name}」采集并计算：\n\n" +
                  $"  通道：{profile.ChannelText}\n" +
                  $"  远近场距离：{profile.FarDistanceMm:0.###} mm" +
                  (profile.MoveFarAxis ? $"（会自动移动「{profile.FarAxisName}」）" : "（按已摆好的位置）") + "\n" +
                  $"  宽度判据：{profile.MetricText}\n\n" +
                  "会切光开关、能动轴，确认现场安全后继续？";

        if (MessageBox.Show(this, msg, "采集并计算", MessageBoxButton.YesNo, MessageBoxImage.Question)
            != MessageBoxResult.Yes)
            return;

        await _viewModel.RunAsync();
    }

    private async void BtnTestFirst_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        var ch = _viewModel.Selected.Model.FirstChannel;
        if (MessageBox.Show(this,
                $"只测首通道 CH{ch}：会切通道、可能会动分析仪轴，确认？", "测首通道",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        await _viewModel.TestFirstChannelAsync();
    }

    private async void BtnTestLast_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        var ch = _viewModel.Selected.Model.LastChannel;
        if (MessageBox.Show(this,
                $"只测尾通道 CH{ch}：会切通道、可能会动分析仪轴，确认？", "测尾通道",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        await _viewModel.TestLastChannelAsync();
    }

    private async void BtnSwitch1_Click(object sender, RoutedEventArgs e) => await SwitchManualAsync(1);

    private async void BtnSwitch2_Click(object sender, RoutedEventArgs e) => await SwitchManualAsync(2);

    private async void BtnSwitch3_Click(object sender, RoutedEventArgs e) => await SwitchManualAsync(3);

    private async void BtnSwitch4_Click(object sender, RoutedEventArgs e) => await SwitchManualAsync(4);

    private async Task SwitchManualAsync(int channel)
    {
        _viewModel.StatusText = $"正在切光开关 CH{channel}…";
        var message = await _viewModel.SwitchChannelManuallyAsync(channel);
        _viewModel.StatusText = message;
        OpticalAngleLog.Write($"   手动{message}");
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.CancelRun();
        _viewModel.StatusText = "已请求停止";
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e) => SaveOrReport();

    private bool SaveOrReport()
    {
        if (_viewModel.Save())
        {
            MessageBox.Show(this,
                $"已保存到：\n{OpticalAngleHub.ConfigPath}\n\n" +
                "下次打开窗口会自动载入。",
                "光角度设置", MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        MessageBox.Show(this, _viewModel.StatusText, "光角度设置",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!System.IO.File.Exists(OpticalAngleLog.Path))
                OpticalAngleLog.Write("（打开日志时文件不存在，已创建）");

            Process.Start(new ProcessStartInfo(OpticalAngleLog.Path) { UseShellExecute = true });
            _viewModel.StatusText = $"日志：{OpticalAngleLog.Path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开日志失败：{ex.Message}\n\n路径：{OpticalAngleLog.Path}",
                "光角度设置", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            var stop = MessageBox.Show(this, "正在采集计算，先停止再关闭吗？", "光角度设置",
                MessageBoxButton.YesNo, MessageBoxImage.Warning);
            if (stop == MessageBoxResult.Yes)
                _viewModel.CancelRun();

            e.Cancel = true;
            return;
        }

        if (_closeConfirmed || !_viewModel.IsDirty)
            return;

        var result = MessageBox.Show(this, "有未保存的修改，是否保存？", "光角度设置",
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
    }
}
