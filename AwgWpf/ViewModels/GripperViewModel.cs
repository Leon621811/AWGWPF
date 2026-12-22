using System.Windows.Input;
using AwgWpf.Coupling;
using AwgWpf.Motion;

namespace AwgWpf.ViewModels;

/// <summary>「电爪设置」窗口的 ViewModel：一台设备一套参数（Gripper.ini 单段）。</summary>
public sealed class GripperViewModel : ObservableObject
{
    private GripperProfile _profile;
    private string _statusText = "";
    private string _stateText = "—";
    private bool _isBusy;
    private bool _isDirty;
    private bool _manualStep1;
    private bool _manualStep2;
    private bool _manualRun;
    private bool _manualReset;
    private bool _manualEnable;
    private bool _manualHome;
    private string _diagnoseReport = "";

    public GripperViewModel()
    {
        _profile = GripperHub.Profile;
        _statusText = $"已载入电爪设置（{GripperHub.ConfigPath}）";

        ResetCommand = new AsyncRelayCommand(() => RunAsync(GripperRunner.GripperAction.Reset),
            () => !IsBusy);
        ClampCommand = new AsyncRelayCommand(() => RunAsync(GripperRunner.GripperAction.Clamp),
            () => !IsBusy);
        ReleaseCommand = new AsyncRelayCommand(() => RunAsync(GripperRunner.GripperAction.Release),
            () => !IsBusy);
        HomeCommand = new AsyncRelayCommand(() => RunAsync(GripperRunner.GripperAction.Home),
            () => !IsBusy);
    }

    public GripperProfile Model => _profile;

    public string ConfigPath => GripperHub.ConfigPath;

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public string StateText
    {
        get => _stateText;
        set => SetProperty(ref _stateText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (!SetProperty(ref _isBusy, value))
                return;

            OnPropertyChanged(nameof(CanEdit));
            System.Windows.Input.CommandManager.InvalidateRequerySuggested();
        }
    }

    /// 是否可以Edit（用于命令 CanExecute）。
    public bool CanEdit => !_isBusy;

    public bool IsDirty
    {
        get => _isDirty;
        private set => SetProperty(ref _isDirty, value);
    }

    /// 「Reset」命令。
    public ICommand ResetCommand { get; }

    /// 「Clamp」命令。
    public ICommand ClampCommand { get; }

    /// 「Release」命令。
    public ICommand ReleaseCommand { get; }

    /// 「Home」命令。
    public ICommand HomeCommand { get; }

    /// <summary>输出功能名候选（来自 IO 设置）。</summary>
    public IReadOnlyList<string> OutputOptions => GripperRunner.OutputNames();

    /// <summary>输入功能名候选（来自 IO 设置）。</summary>
    public IReadOnlyList<string> InputOptions => GripperRunner.InputNames();

    public string Summary => _profile.Describe();

    /// <summary>步1/步2 实际落在哪个 IO 点（页面提示 + 排查“松开不动”用）。</summary>
    public string StepPointsHint
        => $"步1：{GripperRunner.DescribeOutput(_profile.OutStep1)}　步2：{GripperRunner.DescribeOutput(_profile.OutStep2)}";

    /// <summary>
    /// 步位诊断：把 4 种步位编码各试一遍（选位 → 运行脉冲 → 读反馈），结果写日志并显示在状态栏。
    /// 用来找出“哪种组合能让电爪张开/夹住”。
    /// </summary>
    public async Task DiagnoseAsync()
    {
        if (IsBusy)
            return;

        IsBusy = true;
        StatusText = "步位诊断中：4 种组合各试一次（会真的动，注意安全）…";

        var report = new System.Text.StringBuilder();
        report.AppendLine("=== 步位诊断开始：4 种编码各做一次「选位 → 运行脉冲 → 等 1.2 秒」 ===");
        report.AppendLine($"   步1={GripperRunner.DescribeOutput(_profile.OutStep1)}");
        report.AppendLine($"   步2={GripperRunner.DescribeOutput(_profile.OutStep2)}");
        report.AppendLine($"   运行={GripperRunner.DescribeOutput(_profile.OutRun)}");

        try
        {
            for (var code = 0; code < 4; code++)
            {
                var step = await GripperRunner.SetStepAsync(_profile, code).ConfigureAwait(true);
                await Task.Delay(300).ConfigureAwait(true);

                await GripperRunner.SetOutputByNameAsync(_profile.OutRun, false).ConfigureAwait(true);
                await Task.Delay(60).ConfigureAwait(true);
                await GripperRunner.SetOutputByNameAsync(_profile.OutRun, true).ConfigureAwait(true);
                await Task.Delay(Math.Clamp(_profile.RunPulseMs, 50, 500)).ConfigureAwait(true);
                await GripperRunner.SetOutputByNameAsync(_profile.OutRun, false).ConfigureAwait(true);

                var beforeRun = await GripperRunner.ReadInputAsync(_profile.InRun).ConfigureAwait(true);
                var beforeDone = await GripperRunner.ReadInputAsync(_profile.InDone).ConfigureAwait(true);

                await Task.Delay(1200).ConfigureAwait(true);

                var run = await GripperRunner.ReadInputAsync(_profile.InRun).ConfigureAwait(true);
                var done = await GripperRunner.ReadInputAsync(_profile.InDone).ConfigureAwait(true);
                var alarm = await GripperRunner.ReadInputAsync(_profile.InAlarm).ConfigureAwait(true);

                var line = $"   编码 {code}（{GripperProfile.CodeText(code)}）：选位{(step.Success ? "OK" : "失败")}，" +
                           $"脉冲前 运行={F(beforeRun)} 到位={F(beforeDone)} → 1.2s 后 运行={F(run)} 到位={F(done)} 报警={F(alarm)}";
                GripperLog.Write(line);
                report.AppendLine(line);

                var maskText = await GripperRunner.ReadOutputMaskTextAsync(_profile).ConfigureAwait(true);
                GripperLog.Write("      " + maskText);
                report.AppendLine("      " + maskText);
            }

            report.AppendLine("=== 步位诊断结束：看哪一行「到位」从 有效→无效 再回来，或哪一种能让夹爪动 ===");
        }
        catch (Exception ex)
        {
            report.AppendLine($"诊断异常：{ex.GetType().Name} - {ex.Message}");
        }
        finally
        {
            // 恢复原来的步位
            try
            {
                await GripperRunner.SetStepAsync(_profile, _profile.ClampCode).ConfigureAwait(true);
            }
            catch
            {
                // 恢复失败不影响结果
            }

            IsBusy = false;
            StatusText = "步位诊断完成：结果在 Logs\\Gripper.log（也见下面的清单）";
        }

        GripperLog.Write(report.ToString());
        DiagnoseReport = report.ToString();
    }

    /// <summary>诊断结果（页面显示）。</summary>
    public string DiagnoseReport
    {
        get => _diagnoseReport;
        private set => SetProperty(ref _diagnoseReport, value);
    }

    private static string F(bool? value) => value is null ? "_" : value.Value ? "有效" : "无效";

    // ---------------- 步位编码 ----------------

    public IReadOnlyList<string> CodeOptions { get; } = new[] { "都不选", "步1", "步2", "步1+步2" };

    public string ClampCodeText
    {
        get => _profile.ClampCodeText;
        set
        {
            var code = GripperProfile.ParseCode(value);
            if (_profile.ClampCode == code)
                return;
            _profile.ClampCode = code;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    public string ReleaseCodeText
    {
        get => _profile.OpenCodeText;
        set
        {
            var code = GripperProfile.ParseCode(value);
            if (_profile.ReleaseCode == code)
                return;
            _profile.ReleaseCode = code;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    // ---------------- 手动 IO 测试台 ----------------

    public bool ManualStep1
    {
        get => _manualStep1;
        set { if (SetProperty(ref _manualStep1, value)) _ = SetManualAsync(_profile.OutStep1, value, "步1"); }
    }

    public bool ManualStep2
    {
        get => _manualStep2;
        set { if (SetProperty(ref _manualStep2, value)) _ = SetManualAsync(_profile.OutStep2, value, "步2"); }
    }

    public bool ManualRun
    {
        get => _manualRun;
        set { if (SetProperty(ref _manualRun, value)) _ = SetManualAsync(_profile.OutRun, value, "运行"); }
    }

    public bool ManualReset
    {
        get => _manualReset;
        set { if (SetProperty(ref _manualReset, value)) _ = SetManualAsync(_profile.OutReset, value, "复位"); }
    }

    public bool ManualEnable
    {
        get => _manualEnable;
        set { if (SetProperty(ref _manualEnable, value)) _ = SetManualAsync(_profile.OutEnable, value, "使能"); }
    }

    public bool ManualHome
    {
        get => _manualHome;
        set { if (SetProperty(ref _manualHome, value)) _ = SetManualAsync(_profile.OutHome, value, "回零"); }
    }

    private async Task SetManualAsync(string? name, bool on, string label)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            StatusText = $"「{label}」没配输出功能名";
            return;
        }

        var result = await GripperRunner.SetOutputByNameAsync(name, on).ConfigureAwait(true);
        StatusText = $"{label}「{name}」→ {(on ? "开" : "关")}：{result.Message}";
    }

    public string ConflictHint
    {
        get
        {
            var p = _profile;
            var issues = new List<string>();

            if (string.Equals(p.OutStep1, p.OutStep2, StringComparison.OrdinalIgnoreCase))
                issues.Add("步1 和步2 填了同一个功能");
            if (string.IsNullOrWhiteSpace(p.OutRun))
                issues.Add("没配「运行输出」——电爪不会动");

            return issues.Count == 0 ? "" : "⚠ " + string.Join("；", issues);
        }
    }

    /// <summary>界面改过参数后调用。</summary>
    public void NotifyEdited()
    {
        IsDirty = true;
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(ConflictHint));
        OnPropertyChanged(nameof(StepPointsHint));
        StatusText = "参数已修改，记得点「保存」";
    }

    /// 保存数据/结果。
    public bool Save()
    {
        if (!Validate(out var error))
        {
            StatusText = error;
            return false;
        }

        try
        {
            GripperHub.Update(_profile);
            IsDirty = false;
            StatusText = $"已保存到 {GripperHub.ConfigPath}（流程里「电爪」动作立即可用）";
            OnPropertyChanged(nameof(Summary));
            return true;
        }
        catch (Exception ex)
        {
            StatusText = $"保存失败：{ex.Message}";
            return false;
        }
    }

    /// 校验当前配置。
    public bool Validate(out string error)
    {
        error = "";

        if (string.IsNullOrWhiteSpace(_profile.Name))
        {
            error = "电爪名称不能为空";
            return false;
        }

        if (string.IsNullOrWhiteSpace(_profile.OutRun))
        {
            error = "必须配置「运行输出」：电爪靠脉冲这个输出执行动作";
            return false;
        }

        var step1Empty = string.IsNullOrWhiteSpace(_profile.OutStep1);
        var step2Empty = string.IsNullOrWhiteSpace(_profile.OutStep2);
        if (step1Empty != step2Empty)
        {
            error = "「步1」和「步2」要么都配，要么都留空（只留一个的话位置选择不完整）";
            return false;
        }

        if (!step1Empty && string.Equals(_profile.OutStep1.Trim(), _profile.OutStep2.Trim(),
                StringComparison.OrdinalIgnoreCase))
        {
            error = $"「步1」和「步2」填了同一个输出「{_profile.OutStep1}」：两个位置没法区分，请分别选不同的 IO 点";
            return false;
        }

        if (_profile.EnableWaitMs is < 0 or > 60000)
        {
            error = "使能等待需在 0~60000ms";
            return false;
        }

        if (_profile.ResetPulseMs is < 20 or > 5000)
        {
            error = "复位/回零脉冲宽度需在 20~5000ms";
            return false;
        }

        if (_profile.RunPulseMs is < 20 or > 5000)
        {
            error = "运行脉冲宽度需在 20~5000ms";
            return false;
        }

        if (_profile.RunGapMs is < 0 or > 5000)
        {
            error = "运行脉冲前的间隔需在 0~5000ms";
            return false;
        }

        if (_profile.MoveTimeoutMs is < 500 or > 120000)
        {
            error = "到位超时需在 500~120000ms";
            return false;
        }

        if (_profile.HomeTimeoutMs is < 500 or > 180000)
        {
            error = "回零超时需在 500~180000ms";
            return false;
        }

        if (_profile.SettleMs is < 0 or > 10000)
        {
            error = "动作后等待需在 0~10000ms";
            return false;
        }

        if ((_profile.ClampCode & 3) == (_profile.ReleaseCode & 3))
        {
            error = "「夹持步位」和「松开步位」用了同一个编码：电爪分不出两个位置，请改成不同组合";
            return false;
        }

        if (_profile.StartTimeoutMs is < 200 or > 10000)
        {
            error = "启动超时需在 200~10000ms";
            return false;
        }

        if (_profile.NoDoneWaitMs is < 50 or > 60000)
        {
            error = "无到位信号时的固定等待需在 50~60000ms";
            return false;
        }

        if (_profile.AlarmGraceMs is < 0 or > 5000)
        {
            error = "报警宽限需在 0~5000ms（0 = 脉冲后立刻判报警，容易误报）";
            return false;
        }

        if (_profile.AlarmConfirmCount is < 1 or > 20)
        {
            error = "报警确认次数需在 1~20";
            return false;
        }

        return true;
    }

    public async Task RunAsync(GripperRunner.GripperAction action)
    {
        if (IsBusy)
            return;

        if (!Validate(out var error))
        {
            StatusText = error;
            return;
        }

        IsBusy = true;
        StatusText = $"正在执行「{GripperRunner.ActionText(action)}」…";

        try
        {
            var result = await Task.Run(() => GripperRunner.RunAsync(_profile, action)).ConfigureAwait(true);
            StatusText = result.Message;
        }
        catch (Exception ex)
        {
            StatusText = $"执行异常：{ex.GetType().Name} - {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            await RefreshStateAsync().ConfigureAwait(true);
        }
    }

    /// <summary>刷新一次硬件状态（页面定时调用）。</summary>
    public async Task RefreshStateAsync()
    {
        try
        {
            var state = await GripperRunner.ReadStateAsync(_profile).ConfigureAwait(true);
            StateText = state.Detail;
        }
        catch
        {
            StateText = "—";
        }
    }
}
