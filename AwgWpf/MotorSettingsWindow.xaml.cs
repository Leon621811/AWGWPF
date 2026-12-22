using System.Windows;
using AwgWpf.Motion;
using AwgWpf.Motor;
using AwgWpf.ViewModels;

namespace AwgWpf;

/// <summary>马达设置窗口：轴号映射、型号/精度、回零方式、型号库、软限位与逻辑限位、调试。</summary>
public partial class MotorSettingsWindow : Window
{
    private readonly MotorSettingsViewModel _viewModel;

    public MotorSettingsWindow()
        : this(new MotorConfigStore(MotorConfigStore.DefaultPath))
    {
    }

    public MotorSettingsWindow(MotorConfigStore store)
    {
        InitializeComponent();

        // 工控机可能是 768 高 / 125% 缩放：限制在可用工作区内，保证底部「保存」可见
        var work = SystemParameters.WorkArea;
        MaxHeight = Math.Max(560, work.Height - 24);
        MinHeight = Math.Min(MinHeight, MaxHeight);
        if (Height > MaxHeight)
            Height = MaxHeight;

        MaxWidth = Math.Max(1000, work.Width - 16);
        if (Width > MaxWidth)
            Width = MaxWidth;

        _viewModel = new MotorSettingsViewModel(store);
        DataContext = _viewModel;

        // 显示构建时间：现场一眼能看出是不是最新编译的程序
        BuildText.Text = BuildStamp.Describe();
    }

    private void BtnAdd_Click(object sender, RoutedEventArgs e) => _viewModel.AddAxisCommand.Execute(null);

    private void BtnDelete_Click(object sender, RoutedEventArgs e) => _viewModel.DeleteAxisCommand.Execute(null);

    private void BtnReload_Click(object sender, RoutedEventArgs e) => _viewModel.Load();

    private void BtnRefreshPositions_Click(object sender, RoutedEventArgs e)
    {
        Coupling.CouplingHub.Reload();
        _viewModel.RefreshPositionChoices();
        _viewModel.ZLiftStatus = $"已重新载入系统位置（{Coupling.CouplingHub.Positions.Count} 个）";
    }

    private void BtnAddZLiftAxis_Click(object sender, RoutedEventArgs e)
        => _viewModel.AddZLiftAxisRow();

    private void BtnRemoveZLiftAxis_Click(object sender, RoutedEventArgs e)
    {
        var grid = FindName("ZAxisGrid") as System.Windows.Controls.DataGrid;
        _viewModel.RemoveZLiftAxisRow(grid?.SelectedItem as ZLiftAxisRow);
    }

    private void BtnSaveSafety_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SaveSafety())
            MessageBox.Show(this, _viewModel.ZLiftStatus, "安全设置", MessageBoxButton.OK, MessageBoxImage.Information);
        else
            MessageBox.Show(this, _viewModel.ZLiftStatus, "安全设置", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private async void BtnRaiseZ_Click(object sender, RoutedEventArgs e)
    {
        var result = await MotionHub.Service.RaiseZSafelyAsync();
        MessageBox.Show(this, result.Success ? "已把 Z 轴抬到安全高度" : result.Message,
            "现在抬到安全高度", MessageBoxButton.OK,
            result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
    }

    private void BtnOpenSafetyLog_Click(object sender, RoutedEventArgs e)
    {
        var path = System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "MotorSafety.log");
        try
        {
            if (!System.IO.File.Exists(path))
                MotorSafetyHub.WriteLog("（打开日志时文件不存在，已创建）");

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"打开失败：{ex.Message}\n\n路径：{path}", "安全日志",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.Save())
        {
            // 立即让运动服务用上新配置（回零方式/方向/速度/软限位等），无需重启程序
            MotionHub.Initialize(MotionHub.CardReady);

            MessageBox.Show(this, "已保存到：\n" + _viewModel.ConfigPath, "马达设置",
                MessageBoxButton.OK, MessageBoxImage.Information);
            DialogResult = true;
        }
        else
        {
            MessageBox.Show(this, "存在配置错误，未保存。请先修正轴号范围/重复等问题。", "马达设置",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------- 型号设置 ----------------

    private void BtnAddModel_Click(object sender, RoutedEventArgs e) => _viewModel.AddModelRow();

    private void BtnDeleteModel_Click(object sender, RoutedEventArgs e) => _viewModel.DeleteModelRow();

    private void BtnResetModels_Click(object sender, RoutedEventArgs e)
    {
        var result = MessageBox.Show(this,
            "把型号表恢复成内置默认（原工程型号分支）？\n（只改界面，点「保存型号」后才写文件）",
            "型号设置", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (result == MessageBoxResult.Yes)
            _viewModel.ResetModelRows();
    }

    private void BtnSaveModels_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SaveModels())
        {
            MessageBox.Show(this, "已保存型号库到：\n" + AxisModelCatalog.ConfigPath, "型号设置",
                MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show(this, _viewModel.ModelStatusText, "型号设置",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------- 逻辑限位 ----------------

    private void BtnAddInterlock_Click(object sender, RoutedEventArgs e) => _viewModel.AddInterlockRow();

    private void BtnDeleteInterlock_Click(object sender, RoutedEventArgs e) => _viewModel.DeleteInterlockRow();

    private void BtnAddCondition_Click(object sender, RoutedEventArgs e) => _viewModel.AddCondition();

    private void BtnDeleteCondition_Click(object sender, RoutedEventArgs e)
        => _viewModel.RemoveCondition(ConditionGrid.SelectedItem as InterlockConditionRow);

    private void BtnConditionUp_Click(object sender, RoutedEventArgs e)
        => _viewModel.MoveCondition(ConditionGrid.SelectedItem as InterlockConditionRow, -1);

    private void BtnConditionDown_Click(object sender, RoutedEventArgs e)
        => _viewModel.MoveCondition(ConditionGrid.SelectedItem as InterlockConditionRow, 1);

    private void BtnSaveInterlocks_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.SaveInterlocks())
        {
            MessageBox.Show(this,
                "已保存逻辑限位到：\n" + AxisInterlockHub.ConfigPath + "\n\n" +
                "规则立即生效：条件不满足时，对应的 IO 输出/轴运动会被拦下并提示原因。",
                "限位设置", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            MessageBox.Show(this, _viewModel.InterlockStatusText, "限位设置",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    // ---------------- 调试（只试速度，不写配置） ----------------

    private async void BtnDebugRead_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.Debug.RefreshAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "读取状态失败：" + ex.Message, "调试", MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private async void BtnDebugStop_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            await _viewModel.Debug.StopAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "停止失败：" + ex.Message, "调试", MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
    }

    private async void BtnDebugRun_Click(object sender, RoutedEventArgs e)
    {
        var axis = _viewModel.Debug.SelectedAxis;
        if (axis is null)
        {
            MessageBox.Show(this, "请先选择要调试的轴。", "调试", MessageBoxButton.OK,
                MessageBoxImage.Information);
            return;
        }

        if (!MotionHub.Ready)
        {
            MessageBox.Show(this,
                "运动卡未就绪，无法执行测试。\n请先确认控制卡已连接并加载成功。",
                "调试", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var answer = MessageBox.Show(this,
            $"即将对「{axis.DisplayName}」(#{axis.Channel}) 真实下发运动：\n" +
            $"{_viewModel.Debug.MoveKindText}  {_viewModel.Debug.TargetText}\n" +
            $"模式：{_viewModel.Debug.ModeText}\n\n" +
            "请确认该轴周围安全、不会撞到针/相机等部件。继续吗？",
            "调试 · 确认动作", MessageBoxButton.YesNo, MessageBoxImage.Warning,
            MessageBoxResult.No);

        if (answer != MessageBoxResult.Yes)
            return;

        BtnDebugRun.IsEnabled = false;
        try
        {
            await _viewModel.Debug.ExecuteAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "执行失败：" + ex.Message, "调试", MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }
        finally
        {
            BtnDebugRun.IsEnabled = true;
        }
    }
}
