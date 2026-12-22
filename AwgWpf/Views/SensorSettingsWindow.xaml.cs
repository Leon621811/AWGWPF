using System.Windows;
using AwgWpf.ViewModels;

namespace AwgWpf.Views;

/// <summary>
/// 传感器设置：类型 / 接口（模拟量、IO 输入、虚拟）/ 卡号通道 / 电压↔工程值换算 / 实时读数。
/// 保存到 <c>Configuration\Sensors.ini</c>。
/// </summary>
public partial class SensorSettingsWindow : Window
{
    private readonly SensorSettingsViewModel _viewModel;

    public SensorSettingsWindow()
    {
        InitializeComponent();
        _viewModel = new SensorSettingsViewModel();
        DataContext = _viewModel;

        var work = SystemParameters.WorkArea;
        MaxHeight = Math.Max(480, work.Height - 24);
        MinHeight = Math.Min(MinHeight, MaxHeight);
        if (Height > MaxHeight)
            Height = MaxHeight;
    }

    private void BtnAdd_Click(object sender, RoutedEventArgs e) => _viewModel.AddRow();

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
        => _viewModel.DeleteRow(SensorGrid.SelectedItem as SensorRow);

    private async void BtnReadOnce_Click(object sender, RoutedEventArgs e) => await _viewModel.ReadAllAsync();

    private void ChkAutoRead_Click(object sender, RoutedEventArgs e)
        => _viewModel.AutoRead = ChkAutoRead.IsChecked == true;

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Save())
        {
            MessageBox.Show(this, "已保存到：\n" + _viewModel.ConfigPath, "传感器设置",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show(this, _viewModel.StatusText, "传感器设置",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e) => _viewModel.Stop();
}
