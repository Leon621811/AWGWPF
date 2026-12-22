using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using AwgWpf.Coupling;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// <summary>
/// 寻找初始光斑：光斑仪停在初始光位置（中心对着棱镜中间，±4500 视场内，不居中、不平移通道），
/// 切首通道找 → 切尾通道找，用输入 X/Y 轴 + 高斯强度/直径判定，记录坐标供调 θZ 平衡。
/// 找到/没找到都会弹窗提醒。
/// </summary>
public partial class InitialSpotWindow : Window
{
    private readonly InitialSpotViewModel _viewModel;
    private bool _closeConfirmed;

    public InitialSpotWindow()
    {
        _viewModel = new InitialSpotViewModel();
        DataContext = _viewModel;

        InitializeComponent();
    }

    private void BtnAdd_Click(object sender, RoutedEventArgs e) => _viewModel.AddProfile();

    private void BtnDuplicate_Click(object sender, RoutedEventArgs e) => _viewModel.DuplicateSelected();

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        if (MessageBox.Show(this, $"删除方案「{_viewModel.Selected.Name}」？", "寻找初始光斑",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _viewModel.RemoveSelected();
    }

    private async void BtnSaveMiddle_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        var message = await _viewModel.SaveCurrentAsMiddlePositionAsync("光斑仪中间位");
        _viewModel.StatusText = message;
        MessageBox.Show(this, message, "记中间位", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private async void BtnRun_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        var p = _viewModel.Selected.Model;
        var msg = $"即将寻找初始光斑：\n\n" +
                  $"  {p.Describe()}\n\n" +
                  "会切光开关、动输入 X/Y 轴（不居中、不平移通道），确认现场安全后继续？";

        if (MessageBox.Show(this, msg, "寻找初始光斑", MessageBoxButton.YesNo, MessageBoxImage.Question)
            != MessageBoxResult.Yes)
            return;

        var result = await _viewModel.RunAsync();

        // 找到 / 没找到都提醒
        if (result.Ok)
        {
            var lines = new List<string> { "✅ 找到初始光斑", "" };

            if (result.First is not null)
                lines.Add($"首 CH{result.First.Channel}：质心 ({result.First.CentroidX:0.#}, {result.First.CentroidY:0.#})μm，" +
                          $"直径 {result.First.GaussDiameter:0.#}μm，峰值 {result.First.Peak:0.###}，" +
                          $"拟合度 {result.First.GaussFitPercent:0.#}%\n   输入 X={result.First.InputX:0.###}  Y={result.First.InputY:0.###}");

            if (result.Last is not null)
                lines.Add("");
            if (result.Last is not null)
                lines.Add($"尾 CH{result.Last.Channel}：质心 ({result.Last.CentroidX:0.#}, {result.Last.CentroidY:0.#})μm，" +
                          $"直径 {result.Last.GaussDiameter:0.#}μm，峰值 {result.Last.Peak:0.###}，" +
                          $"拟合度 {result.Last.GaussFitPercent:0.#}%\n   输入 X={result.Last.InputX:0.###}  Y={result.Last.InputY:0.###}");

            if (result.First is not null && result.Last is not null)
            {
                lines.Add("");
                lines.Add($"首尾差：ΔX={result.Last.InputX - result.First.InputX:+0.###;-0.###}μm  " +
                          $"ΔY={result.Last.InputY - result.First.InputY:+0.###;-0.###}μm");
                lines.Add("（以后用 θZ 对齐首尾通道时按这两个差值调）");
            }

            MessageBox.Show(this, string.Join("\n", lines), "找到初始光斑",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            var lines = new List<string> { "❌ 没有找到有效光斑", "", result.Message };

            if (!string.IsNullOrWhiteSpace(result.Detail))
                lines.Add("\n" + result.Detail);

            lines.Add("\n建议检查：");
            lines.Add("· 光斑仪是否在初始光位置（中心对着棱镜中间，±4500 内能同时看到首尾光斑）");
            lines.Add("· 峰值下限 / 高斯直径上下限 / 拟合度下限是否过严（日志 Logs\\InitialSpot.log 里有每个点的原因）");
            lines.Add("· 扫描范围是否盖住了光斑可能的位置");

            MessageBox.Show(this, string.Join("\n", lines), "没找到初始光斑",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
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
                $"已保存到：\n{InitialSpotHub.ConfigPath}\n\n方案和最近一次的首尾光斑记录都写在这。",
                "寻找初始光斑", MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        MessageBox.Show(this, _viewModel.StatusText, "寻找初始光斑",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!System.IO.File.Exists(InitialSpotLog.Path))
                InitialSpotLog.Write("（打开日志时文件不存在，已创建）");

            Process.Start(new ProcessStartInfo(InitialSpotLog.Path) { UseShellExecute = true });
            _viewModel.StatusText = $"日志：{InitialSpotLog.Path}";
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开日志失败：{ex.Message}", "寻找初始光斑",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            if (MessageBox.Show(this, "正在找光斑，先停止再关闭吗？", "寻找初始光斑",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                _viewModel.CancelRun();

            e.Cancel = true;
            return;
        }

        if (_closeConfirmed || !_viewModel.IsDirty)
            return;

        var result = MessageBox.Show(this, "有未保存的修改，是否保存？", "寻找初始光斑",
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
