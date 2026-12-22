using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using AwgWpf.Coupling;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// <summary>
/// 多通道找最小光斑：首/尾/首尾 × 输入/输出/双端 × 判据（功率/宽度/峰值），
/// 扫完居中、再扫确认，参考通道保存耦合位置，最后用 θZ 对齐首尾。
/// </summary>
public partial class BeamSpotFindWindow : Window
{
    private readonly BeamSpotFindViewModel _viewModel;
    private bool _closeConfirmed;

    public BeamSpotFindWindow()
    {
        _viewModel = new BeamSpotFindViewModel();
        DataContext = _viewModel;

        InitializeComponent();
    }

    private void BtnAdd_Click(object sender, RoutedEventArgs e) => _viewModel.AddProfile();

    private void BtnDuplicate_Click(object sender, RoutedEventArgs e) => _viewModel.DuplicateSelected();

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        if (MessageBox.Show(this, $"删除方案「{_viewModel.Selected.Name}」？", "找最小光斑",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _viewModel.RemoveSelected();
    }

    private async void BtnGoFirstBest_Click(object sender, RoutedEventArgs e) => await GoBestAsync(0);

    private async void BtnGoLastBest_Click(object sender, RoutedEventArgs e) => await GoBestAsync(1);

    private async Task GoBestAsync(int which)
    {
        if (_viewModel.Selected is null)
            return;

        var channel = which == 0 ? _viewModel.Selected.Model.FirstChannel : _viewModel.Selected.Model.LastChannel;
        var record = SpotBestPositionHub.Get(channel);
        if (record is null)
        {
            MessageBox.Show(this,
                $"CH{channel} 还没有保存过最好位置。\n\n先跑一次「开始找光斑」（勾上「保存最好位置」），跑完会自动记住首/尾通道的最好位置。",
                "回到最好位置", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (MessageBox.Show(this,
                $"回到 CH{channel} 的最好位置？\n\n{record.Summary}", "回到最好位置",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        var message = await _viewModel.MoveToBestAsync(which);
        MessageBox.Show(this, message, "回到最好位置", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void BtnRun_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        var p = _viewModel.Selected.Model;
        var msg = $"即将按「{p.Name}」找最小光斑：\n\n" +
                  $"  {p.ChannelsText}，{p.SidesText}\n" +
                  $"  判据：{p.MetricText}\n" +
                  $"  扫描：粗扫 ±{p.ScanRange:0.#}/{p.ScanStep:0.#}μm，精扫 ±{p.FineRange:0.#}/{p.FineStep:0.#}μm" +
                  (p.ConfirmRescan ? "，再扫确认" : "") + "\n" +
                  (p.AlignChannels && p.Channels == SpotFindChannels.Both ? "  首尾会用 θZ 对齐\n" : "") +
                  "\n会动轴、切光开关，确认现场安全后继续？";

        if (MessageBox.Show(this, msg, "找最小光斑", MessageBoxButton.YesNo, MessageBoxImage.Question)
            != MessageBoxResult.Yes)
            return;

        await _viewModel.RunAsync();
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
                $"已保存到：\n{BeamSpotFindHub.ConfigPath}\n\n下次打开会自动载入。",
                "找最小光斑", MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        MessageBox.Show(this, _viewModel.StatusText, "找最小光斑",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!System.IO.File.Exists(BeamSpotFindLog.Path))
                BeamSpotFindLog.Write("（打开日志时文件不存在，已创建）");

            Process.Start(new ProcessStartInfo(BeamSpotFindLog.Path) { UseShellExecute = true });
            _viewModel.StatusText = $"日志：{BeamSpotFindLog.Path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开日志失败：{ex.Message}", "找最小光斑",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            if (MessageBox.Show(this, "正在找光斑，先停止再关闭吗？", "找最小光斑",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                _viewModel.CancelRun();

            e.Cancel = true;
            return;
        }

        if (_closeConfirmed || !_viewModel.IsDirty)
            return;

        var result = MessageBox.Show(this, "有未保存的修改，是否保存？", "找最小光斑",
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
