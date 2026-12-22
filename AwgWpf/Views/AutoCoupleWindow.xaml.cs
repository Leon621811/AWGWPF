using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using AwgWpf.Coupling;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// <summary>
/// 自动耦合（功率爬山）：逐轴找功率峰、回最佳、整轮收敛；参考原工程「爬山」，改为自适应步长。
/// </summary>
public partial class AutoCoupleWindow : Window
{
    private readonly AutoCoupleViewModel _viewModel;
    private bool _closeConfirmed;

    public AutoCoupleWindow()
    {
        _viewModel = new AutoCoupleViewModel();
        DataContext = _viewModel;

        InitializeComponent();
    }

    private void BtnAdd_Click(object sender, RoutedEventArgs e) => _viewModel.AddProfile();

    private void BtnDuplicate_Click(object sender, RoutedEventArgs e) => _viewModel.DuplicateSelected();

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        if (MessageBox.Show(this, $"删除方案「{_viewModel.Selected.Name}」？", "自动耦合",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        _viewModel.RemoveSelected();
    }

    private void BtnAddAxis_Click(object sender, RoutedEventArgs e) => _viewModel.AddAxis();

    private void BtnRemoveAxis_Click(object sender, RoutedEventArgs e)
    {
        var grid = FindName("AxisGrid") as System.Windows.Controls.DataGrid;
        _viewModel.RemoveAxis(grid?.SelectedItem as AutoCoupleAxisRow);
    }

    private async void BtnRun_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Selected is null)
            return;

        var p = _viewModel.Selected.Model;
        var msg = $"即将开始自动耦合：\n\n  {p.Describe()}\n\n" +
                  "会移动这些轴并读功率计，确认现场安全、光路里有光后继续？";

        if (MessageBox.Show(this, msg, "自动耦合", MessageBoxButton.YesNo, MessageBoxImage.Question)
            != MessageBoxResult.Yes)
            return;

        var result = await _viewModel.RunAsync();

        MessageBox.Show(this, result.Summary, "自动耦合",
            MessageBoxButton.OK,
            result.Ok ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void BtnStop_Click(object sender, RoutedEventArgs e)
    {
        _viewModel.CancelRun();
        _viewModel.StatusText = "已请求停止";
    }

    private void BtnOpenLog_Click(object sender, RoutedEventArgs e) => OpenFile(AutoCoupleLog.Path, "自动耦合日志");

    private void BtnOpenData_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.IO.Directory.CreateDirectory(AutoCoupleLog.DataDirectory);
            Process.Start(new ProcessStartInfo(AutoCoupleLog.DataDirectory) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开目录失败：{ex.Message}", "自动耦合",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenFile(string path, string title)
    {
        try
        {
            if (!System.IO.File.Exists(path))
                AutoCoupleLog.Write("（打开日志时文件不存在，已创建）");

            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开失败：{ex.Message}\n\n{path}", title,
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e) => SaveOrReport();

    private bool SaveOrReport()
    {
        if (_viewModel.Save())
        {
            MessageBox.Show(this, $"已保存到：\n{AutoCoupleHub.ConfigPath}", "自动耦合",
                MessageBoxButton.OK, MessageBoxImage.Information);
            return true;
        }

        MessageBox.Show(this, _viewModel.StatusText, "自动耦合", MessageBoxButton.OK, MessageBoxImage.Warning);
        return false;
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_viewModel.IsBusy)
        {
            if (MessageBox.Show(this, "正在爬山，先停止再关闭吗？", "自动耦合",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                _viewModel.CancelRun();

            e.Cancel = true;
            return;
        }

        if (_closeConfirmed || !_viewModel.IsDirty)
            return;

        var result = MessageBox.Show(this, "有未保存的修改，是否保存？", "自动耦合",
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
