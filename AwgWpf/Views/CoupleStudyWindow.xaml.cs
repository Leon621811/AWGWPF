using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using AwgWpf.Coupling;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// <summary>
/// 耦合数据采集（调试研究）：在输入 X/Y/θZ 不同坐标下采出光数据与发散角，导出 CSV 供自动耦合算法研究。
/// </summary>
public partial class CoupleStudyWindow : Window
{
    private readonly CoupleStudyViewModel _viewModel;
    private bool _closeConfirmed;

    public CoupleStudyWindow()
    {
        _viewModel = new CoupleStudyViewModel();
        DataContext = _viewModel;

        InitializeComponent();
    }

    private void BtnAdd_Click(object sender, RoutedEventArgs e) => _viewModel.AddProfile();

    private void BtnDuplicate_Click(object sender, RoutedEventArgs e) => _viewModel.DuplicateSelected();

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        if (MessageBox.Show(this, $"删除方案「{_viewModel.Selected.Name}」？", "耦合数据采集",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _viewModel.RemoveSelected();
    }

    private async void BtnRun_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        var p = _viewModel.Selected.Model;
        var msg = $"即将开始采集：\n\n  {p.Describe()}\n\n" +
                  "会移动输入轴（和发散角用的远场轴），确认现场安全后继续？";

        if (MessageBox.Show(this, msg, "耦合数据采集", MessageBoxButton.YesNo, MessageBoxImage.Question)
            != MessageBoxResult.Yes)
            return;

        var result = await _viewModel.RunAsync();

        if (result.Ok)
        {
            MessageBox.Show(this,
                $"采集完成：{result.Points.Count} 点\n\nCSV 已保存：\n{result.CsvPath}",
                "耦合数据采集", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show(this, result.Message, "耦合数据采集", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.CancelRun();
        _viewModel.StatusText = "已请求停止";
    }

    private void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Results.Count == 0)
        {
            MessageBox.Show(this, "还没有采集数据。", "导出 CSV", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var dialog = new Microsoft.Win32.SaveFileDialog
        {
            Title = "导出采集数据（CSV）",
            Filter = "CSV 文件 (*.csv)|*.csv|所有文件 (*.*)|*.*",
            FileName = $"耦合采集-{DateTime.Now:yyyyMMdd-HHmmss}.csv",
            InitialDirectory = CoupleStudyCsv.DataDirectory
        };

        if (dialog.ShowDialog(this) != true)
            return;

        MessageBox.Show(this, _viewModel.ExportCsv(dialog.FileName), "导出 CSV",
            MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnOpenData_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(CoupleStudyCsv.DataDirectory);
            Process.Start(new ProcessStartInfo(CoupleStudyCsv.DataDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开数据目录失败：{ex.Message}", "耦合数据采集",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!System.IO.File.Exists(CoupleStudyLog.Path))
                CoupleStudyLog.Write("（打开日志时文件不存在，已创建）");

            Process.Start(new ProcessStartInfo(CoupleStudyLog.Path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开日志失败：{ex.Message}", "耦合数据采集",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e) => SaveOrReport();

    private bool SaveOrReport()
    {
        if (_viewModel.Save())
        {
            MessageBox.Show(this, $"已保存到：\n{CoupleStudyHub.ConfigPath}", "耦合数据采集",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        MessageBox.Show(this, _viewModel.StatusText, "耦合数据采集",
            MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            if (MessageBox.Show(this, "正在采集，先停止再关闭吗？", "耦合数据采集",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                _viewModel.CancelRun();

            e.Cancel = true;
            return;
        }

        if (_closeConfirmed || !_viewModel.IsDirty)
            return;

        var result = MessageBox.Show(this, "有未保存的修改，是否保存？", "耦合数据采集",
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
