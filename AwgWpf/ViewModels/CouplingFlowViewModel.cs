using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AwgWpf.Coupling;
using AwgWpf.Io;
using AwgWpf.Motion;
using AwgWpf.Sensor;

namespace AwgWpf.ViewModels;

/// <summary>流程列表里的一行。</summary>
public sealed class CouplingFlowRow : ObservableObject
{
    private int _index;

    public CouplingFlowRow(CouplingFlow flow) => Model = flow;

    public CouplingFlow Model { get; }

    public int Index
    {
        get => _index;
        set
        {
            if (SetProperty(ref _index, value))
                OnPropertyChanged(nameof(IndexText));
        }
    }

    /// Index 的显示文本。
    public string IndexText => _index > 0 ? $"{_index}." : "-";

    public string Name
    {
        get => Model.Name;
        set
        {
            if (Model.Name == value)
                return;

            Model.Name = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(Tooltip));
        }
    }

    public bool Enabled
    {
        get => Model.Enabled;
        set
        {
            if (Model.Enabled == value)
                return;

            Model.Enabled = value;
            OnPropertyChanged();
        }
    }

    public string Note
    {
        get => Model.Note;
        set
        {
            if (Model.Note == value)
                return;

            Model.Note = value ?? "";
            OnPropertyChanged();
        }
    }

    public string StepSummary => Model.IsEmpty ? "空流程" : $"{Model.Steps.Count} 步";

    /// State 的显示文本。
    public string StateText => Model.Enabled ? "" : "已停用";

    public string Tooltip
    {
        get
        {
            var note = string.IsNullOrWhiteSpace(Model.Note) ? "" : $"\n备注：{Model.Note}";
            return $"{Model.Name}{note}\n{Model.Describe()}";
        }
    }

    /// 刷新列表/状态。
    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(StepSummary));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(Tooltip));
    }
}

/// <summary>步骤清单里的一行（动作 + 参数）。</summary>
public sealed class FlowStepRow : ObservableObject
{
    private readonly CouplingFlowStep _step;
    private int _index;

    public FlowStepRow(CouplingFlowStep step) => _step = step;

    public CouplingFlowStep Model => _step;

    public int Index
    {
        get => _index;
        set
        {
            if (SetProperty(ref _index, value))
                OnPropertyChanged(nameof(IndexText));
        }
    }

    /// Index 的显示文本。
    public string IndexText => _index > 0 ? _index.ToString() : "-";

    public IReadOnlyList<string> ActionOptions => FlowActions.Names();

    public string ActionText
    {
        get => _step.Info.Name;
        set
        {
            var info = FlowActions.FindByName(value);
            if (info is null || info.Kind == _step.Kind)
            {
                OnPropertyChanged();
                return;
            }

            _step.Kind = info.Kind;
            _step.Param1 = "";
            _step.Param2 = "";
            _step.Param3 = "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(Param1));
            OnPropertyChanged(nameof(Param2));
            OnPropertyChanged(nameof(Param3));
            OnPropertyChanged(nameof(Param1Label));
            OnPropertyChanged(nameof(Param2Label));
            OnPropertyChanged(nameof(Param3Label));
            OnPropertyChanged(nameof(Hint));
            OnPropertyChanged(nameof(P1Options));
            OnPropertyChanged(nameof(Describe));
        }
    }

    /// <summary>参数1 的候选值（不同动作不一样，可自由输入）。</summary>
    public IReadOnlyList<string> P1Options
    {
        get
        {
            switch (_step.Kind)
            {
                case FlowActionKind.MoveToPosition:
                    return CouplingHub.Positions.Select(p => p.Name).ToArray();
                case FlowActionKind.AxisMoveTo:
                case FlowActionKind.AxisJog:
                case FlowActionKind.Home:
                    return MotionHub.Axes.Select(a => a.DisplayName).ToArray();
                case FlowActionKind.IoOutput:
                    return IoHub.Store.Load()
                        .Where(f => f.IsOutput)
                        .Select(f => f.Name)
                        .Distinct(StringComparer.OrdinalIgnoreCase)
                        .ToArray();
                case FlowActionKind.Uv:
                    return new[] { "点亮", "熄灭", "计时点亮" };
                case FlowActionKind.OpticalSwitch:
                    return new[] { "1", "2", "3", "4" };
                case FlowActionKind.PressureLoop:
                    return PressureLoopHub.Names();
                case FlowActionKind.ParallelAlign:
                    return ParallelAlignHub.Names();
                case FlowActionKind.BeamSpot:
                    return BeamSpotHub.Names();
                case FlowActionKind.BeamSpotXy:
                    return BeamSpotXyHub.Names();
                case FlowActionKind.Gripper:
                    return new[] { "夹持", "松开", "使能复位", "回零" };
                case FlowActionKind.WaitSensor:
                    return SensorHub.Sensors.Select(s => s.Name).ToArray();
                default:
                    return Array.Empty<string>();
            }
        }
    }

    public string Param1
    {
        get => _step.Param1;
        set
        {
            if (_step.Param1 == value)
                return;

            _step.Param1 = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(Describe));
        }
    }

    public string Param2
    {
        get => _step.Param2;
        set
        {
            if (_step.Param2 == value)
                return;

            _step.Param2 = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(Describe));
        }
    }

    public string Param3
    {
        get => _step.Param3;
        set
        {
            if (_step.Param3 == value)
                return;

            _step.Param3 = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(Describe));
        }
    }

    public string Param1Label => _step.Info.Param1Label;

    public string Param2Label => _step.Info.Param2Label;

    public string Param3Label => _step.Info.Param3Label;

    public string Hint => _step.Info.Hint;

    public string Describe => _step.Describe();

    /// 刷新列表/状态。
    public void Refresh()
    {
        OnPropertyChanged(nameof(IndexText));
        OnPropertyChanged(nameof(ActionText));
        OnPropertyChanged(nameof(Param1));
        OnPropertyChanged(nameof(Param2));
        OnPropertyChanged(nameof(Param3));
        OnPropertyChanged(nameof(Param1Label));
        OnPropertyChanged(nameof(Param2Label));
        OnPropertyChanged(nameof(Param3Label));
        OnPropertyChanged(nameof(Hint));
        OnPropertyChanged(nameof(P1Options));
        OnPropertyChanged(nameof(Describe));
    }
}

/// <summary>耦合流程设置窗口的 ViewModel。</summary>
public sealed class CouplingFlowViewModel : ObservableObject
{
    private CouplingFlowRow? _selectedFlow;
    private FlowStepRow? _selectedStep;
    private string _statusText = "";
    private bool _isDirty;
    private bool _suspendDirty;

    public CouplingFlowViewModel() => LoadFromHub();

    public ObservableCollection<CouplingFlowRow> Flows { get; } = new();

    public ObservableCollection<FlowStepRow> Steps { get; } = new();

    public string ConfigPath => CouplingFlowHub.ConfigPath;

    public CouplingFlowRow? SelectedFlow
    {
        get => _selectedFlow;
        set
        {
            if (!SetProperty(ref _selectedFlow, value))
                return;

            OnPropertyChanged(nameof(HasSelection));
            RebuildSteps();
        }
    }

    public FlowStepRow? SelectedStep
    {
        get => _selectedStep;
        set => SetProperty(ref _selectedStep, value);
    }

    /// 是否有Selection。
    public bool HasSelection => _selectedFlow is not null;

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    public bool IsDirty
    {
        get => _isDirty;
        private set
        {
            if (SetProperty(ref _isDirty, value))
                OnPropertyChanged(nameof(DirtyText));
        }
    }

    /// Dirty 的显示文本。
    public string DirtyText => IsDirty ? "● 有未保存修改" : "";

    /// <summary>重新从 CouplingFlowHub 载入（主界面面板在设置窗口关闭后刷新用）。</summary>
    public void Reload()
    {
        var keep = _selectedFlow?.Name;
        LoadFromHub();
        if (keep is not null)
        {
            var row = Flows.FirstOrDefault(f =>
                string.Equals(f.Name, keep, StringComparison.OrdinalIgnoreCase));
            if (row is not null)
                SelectedFlow = row;
        }

        OnPropertyChanged(nameof(StatusText));
    }

    /// 加载FromHub。
    public void LoadFromHub()
    {
        _suspendDirty = true;
        try
        {
            Flows.Clear();
            foreach (var flow in CouplingFlowHub.Flows)
                Flows.Add(Track(new CouplingFlowRow(flow.Clone())));

            RefreshIndexes();
            _selectedFlow = null;
            SelectedFlow = Flows.FirstOrDefault();
            IsDirty = false;
            StatusText = Flows.Count == 0
                ? "还没有流程，点「新增流程」开始（例：上料流程 → 第一步 移动到位置「装料位置」）"
                : $"已载入 {Flows.Count} 个流程（{CouplingFlowHub.ConfigPath}）";
        }
        finally
        {
            _suspendDirty = false;
        }
    }

    // ---------------- 流程增删排序 ----------------

    public CouplingFlowRow AddFlow(string? name = null)
    {
        var row = CreateFlowRow(name ?? NextDefaultFlowName());
        Flows.Add(row);
        RefreshIndexes();
        SelectedFlow = row;
        MarkDirty($"已新增流程「{row.Name}」，请添加步骤");
        return row;
    }

    public CouplingFlowRow? DuplicateSelectedFlow()
    {
        if (SelectedFlow is null)
            return null;

        var clone = CreateFlowRow(MakeUniqueFlowName($"{SelectedFlow.Name}-副本"));
        clone.Model.Enabled = SelectedFlow.Model.Enabled;
        clone.Model.Note = SelectedFlow.Model.Note;
        foreach (var step in SelectedFlow.Model.Steps)
            clone.Model.Steps.Add(step.Clone());

        var index = Flows.IndexOf(SelectedFlow);
        Flows.Insert(index + 1, clone);
        RefreshIndexes();
        SelectedFlow = clone;
        MarkDirty($"已复制为「{clone.Name}」");
        return clone;
    }

    public void RemoveSelectedFlow()
    {
        if (SelectedFlow is null)
            return;

        var removed = SelectedFlow;
        var index = Flows.IndexOf(removed);
        Flows.Remove(removed);
        RefreshIndexes();
        SelectedFlow = Flows.Count == 0 ? null : Flows[Math.Min(index, Flows.Count - 1)];
        MarkDirty($"已删除流程「{removed.Name}」");
    }

    public void MoveSelectedFlow(int delta)
    {
        if (SelectedFlow is null)
            return;

        var index = Flows.IndexOf(SelectedFlow);
        var target = index + delta;
        if (target < 0 || target >= Flows.Count)
            return;

        Flows.Move(index, target);
        RefreshIndexes();
        SelectedFlow = Flows[target];
        MarkDirty($"「{SelectedFlow.Name}」已移动到第 {target + 1} 位");
    }

    /// 刷新Indexes。
    public void RefreshIndexes()
    {
        for (var i = 0; i < Flows.Count; i++)
            Flows[i].Index = i + 1;
    }

    // ---------------- 步骤增删排序 ----------------

    public void RebuildSteps()
    {
        Steps.Clear();
        if (_selectedFlow is null)
            return;

        foreach (var step in _selectedFlow.Model.Steps)
            Steps.Add(new FlowStepRow(step));

        for (var i = 0; i < Steps.Count; i++)
            Steps[i].Index = i + 1;

        SelectedStep = Steps.FirstOrDefault();
    }

    public FlowStepRow AddStep()
    {
        if (_selectedFlow is null)
            return null!;

        var step = new CouplingFlowStep
        {
            Kind = CouplingFlowHub.Flows.Count == 0
                ? FlowActionKind.MoveToPosition
                : FlowActionKind.MoveToPosition
        };

        // 第一个候选值直接带上，省得手打
        var options = new FlowStepRow(step).P1Options;
        if (options.Count > 0)
            step.Param1 = options[0];

        _selectedFlow.Model.Steps.Add(step);
        RebuildSteps();
        SelectedStep = Steps.LastOrDefault();
        _selectedFlow.Refresh();
        MarkDirty("已新增一步，选动作并填参数");
        return SelectedStep!;
    }

    public void RemoveSelectedStep()
    {
        if (_selectedFlow is null || SelectedStep is null)
            return;

        var index = Steps.IndexOf(SelectedStep);
        _selectedFlow.Model.Steps.RemoveAt(index);
        RebuildSteps();
        SelectedStep = Steps.Count == 0 ? null : Steps[Math.Min(index, Steps.Count - 1)];
        _selectedFlow.Refresh();
        MarkDirty($"已删除第 {index + 1} 步");
    }

    public void MoveSelectedStep(int delta)
    {
        if (_selectedFlow is null || SelectedStep is null)
            return;

        var index = Steps.IndexOf(SelectedStep);
        var target = index + delta;
        if (target < 0 || target >= Steps.Count)
            return;

        var steps = _selectedFlow.Model.Steps;
        var step = steps[index];
        steps.RemoveAt(index);
        steps.Insert(target, step);

        RebuildSteps();
        SelectedStep = Steps[target];
        MarkDirty($"第 {index + 1} 步已移到第 {target + 1} 步");
    }

    // ---------------- 执行 ----------------

    public async Task<MotionResult> RunSelectedAsync(
        Func<string, bool>? confirm,
        IProgress<FlowProgress>? progress,
        CancellationToken ct)
    {
        if (SelectedFlow is null)
            return MotionResult.Fail("请先选择一个流程");

        return await CouplingFlowRunner.RunAsync(SelectedFlow.Model, confirm, progress, ct);
    }

    // ---------------- 校验 / 保存 ----------------

    /// 校验当前配置。
    public bool Validate(out string message)
    {
        if (Flows.Count == 0)
        {
            message = "至少需要一个流程";
            return false;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var flow in Flows)
        {
            var name = (flow.Name ?? "").Trim();
            if (name.Length == 0)
            {
                message = $"第 {flow.Index} 个流程名称为空";
                return false;
            }

            if (!names.Add(name))
            {
                message = $"流程名称重复：「{name}」";
                return false;
            }

            for (var i = 0; i < flow.Model.Steps.Count; i++)
            {
                var error = ValidateStep(flow.Model.Steps[i], i, name);
                if (error is not null)
                {
                    message = error;
                    return false;
                }
            }
        }

        message = "";
        return true;
    }

    private static string? ValidateStep(CouplingFlowStep step, int index, string flowName)
    {
        var prefix = $"流程「{flowName}」第 {index + 1} 步（{step.Info.Name}）";

        switch (step.Kind)
        {
            case FlowActionKind.MoveToPosition:
                return string.IsNullOrWhiteSpace(step.Param1) ? prefix + "：没有选位置名" : null;

            case FlowActionKind.AxisMoveTo:
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return prefix + "：没有选轴";
                return IsNumber(step.Param2) ? null : prefix + $"：目标值「{step.Param2}」不是数字";

            case FlowActionKind.AxisJog:
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return prefix + "：没有选轴";
                return IsNumber(step.Param2) ? null : prefix + $"：距离「{step.Param2}」不是数字";

            case FlowActionKind.Delay:
                return IsNumber(step.Param1) ? null : prefix + $"：秒数「{step.Param1}」不是数字";

            case FlowActionKind.IoOutput:
                return string.IsNullOrWhiteSpace(step.Param1) ? prefix + "：没有选 IO 功能" : null;

            case FlowActionKind.Uv:
                return string.IsNullOrWhiteSpace(step.Param1)
                    ? prefix + "：没有选 点亮/熄灭/计时点亮"
                    : null;

            case FlowActionKind.OpticalSwitch:
                return int.TryParse(step.Param1, out var channel) && channel >= 1
                    ? null
                    : prefix + $"：通道「{step.Param1}」无效";

            case FlowActionKind.Home:
                return string.IsNullOrWhiteSpace(step.Param1) ? prefix + "：没有选轴" : null;

            case FlowActionKind.PressureLoop:
            {
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return prefix + "：没有选压胶方案";

                var profile = PressureLoopHub.Find(step.Param1);
                if (profile is null)
                    return prefix + $"：压胶方案「{step.Param1}」不存在";
                if (!profile.Enabled)
                    return prefix + $"：压胶方案「{step.Param1}」已停用";

                if (!string.IsNullOrWhiteSpace(step.Param2) && !IsNumber(step.Param2))
                    return prefix + $"：目标压力「{step.Param2}」不是数字";
                if (!string.IsNullOrWhiteSpace(step.Param3) && !IsNumber(step.Param3))
                    return prefix + $"：保压秒「{step.Param3}」不是数字";
                return null;
            }

            case FlowActionKind.Gripper:
            {
                var action = GripperRunner.ParseAction(step.Param1);
                return action is null
                    ? $"{prefix}：动作「{step.Param1}」无法识别（夹持/松开/使能复位/回零）"
                    : $"{prefix}：{GripperRunner.ActionText(action.Value)}";
            }

            case FlowActionKind.BeamSpot:
            {
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return prefix + "：没有选找最小光斑方案";

                var spot = BeamSpotHub.Find(step.Param1);
                return spot is null
                    ? $"{prefix}：候选「{step.Param1}」（方案不存在）"
                    : $"{prefix}：{spot.Name}（{spot.AxisName}±{spot.Range:0.###}，判据 {spot.MetricText}）";
            }

            case FlowActionKind.BeamSpotXy:
            {
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return prefix + "：没有选 XY 找最小光斑方案";
                var spot = BeamSpotXyHub.Find(step.Param1);
                if (spot is null)
                    return prefix + $"：XY 找光斑方案「{step.Param1}」不存在";
                if (!spot.Enabled)
                    return prefix + $"：XY 找光斑方案「{step.Param1}」已停用";
                return $"{prefix}：{spot.Name}（X {spot.XAxisName}±{spot.XRange:0.###}，Y {spot.YAxisName}±{spot.YRange:0.###}，{spot.MetricText}）";
            }

            case FlowActionKind.ParallelAlign:
            {
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return prefix + "：没有选调平方案";

                var alignProfile = ParallelAlignHub.Find(step.Param1);
                if (alignProfile is null)
                {
                    // 兼容旧写法：参数1 填的是压胶方案名
                    if (PressureLoopHub.Find(step.Param1) is null)
                        return prefix + $"：调平方案「{step.Param1}」不存在（耦合设置 → 调平方案设置）";
                    if (string.IsNullOrWhiteSpace(step.Param2))
                        return prefix + "：用压胶方案名做调平时，必须填 θ 轴名";
                    return null;
                }

                if (!alignProfile.Enabled)
                    return prefix + $"：调平方案「{step.Param1}」已停用";
                if (alignProfile.Axes.Count == 0 && string.IsNullOrWhiteSpace(step.Param2))
                    return prefix + "：调平方案里没有 θ 轴，也没有在参数2 里指定";
                if (!string.IsNullOrWhiteSpace(step.Param3) && !IsNumber(step.Param3))
                    return prefix + $"：扫描半角「{step.Param3}」不是数字";
                return null;
            }

            case FlowActionKind.WaitSensor:
            {
                if (string.IsNullOrWhiteSpace(step.Param1))
                    return prefix + "：没有选传感器";
                if (SensorHub.Find(step.Param1) is null)
                    return prefix + $"：传感器「{step.Param1}」不存在";
                if (!SensorCondition.TryParse(step.Param2, out _, out var conditionError))
                    return prefix + "：" + conditionError;
                if (!string.IsNullOrWhiteSpace(step.Param3) && !IsNumber(step.Param3))
                    return prefix + $"：超时秒「{step.Param3}」不是数字";
                return null;
            }

            default:
                return null;
        }
    }

    private static bool IsNumber(string? text)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out _)
           || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    /// 保存数据/结果。
    public string Save()
    {
        if (!Validate(out var message))
        {
            StatusText = message;
            return message;
        }

        foreach (var flow in Flows)
        {
            flow.Name = flow.Name.Trim();
            flow.Refresh();
        }

        var models = Flows.Select(f => f.Model.Clone()).ToList();
        CouplingFlowHub.Update(models);
        IsDirty = false;
        StatusText = $"已保存 {models.Count} 个流程到 {CouplingFlowHub.ConfigPath}";
        return "";
    }

    // ---------------- 内部 ----------------

    private CouplingFlowRow CreateFlowRow(string name)
    {
        var flow = CouplingFlow.CreateDefault(Flows.Count + 1);
        flow.Name = name;
        return Track(new CouplingFlowRow(flow));
    }

    private CouplingFlowRow Track(CouplingFlowRow row)
    {
        row.PropertyChanged += OnFlowRowChanged;
        return row;
    }

    private void OnFlowRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suspendDirty || e.PropertyName is null)
            return;

        if (e.PropertyName is nameof(CouplingFlowRow.Name)
            or nameof(CouplingFlowRow.Enabled)
            or nameof(CouplingFlowRow.Note))
        {
            MarkDirty();
        }
    }

    private void MarkDirty(string? status = null)
    {
        if (_suspendDirty)
            return;

        IsDirty = true;
        if (!string.IsNullOrWhiteSpace(status))
            StatusText = status;
    }

    private string NextDefaultFlowName()
    {
        var index = 1;
        while (Flows.Any(f => string.Equals(f.Name, $"流程{index}", StringComparison.OrdinalIgnoreCase)))
            index++;
        return $"流程{index}";
    }

    private string MakeUniqueFlowName(string baseName)
    {
        if (!Flows.Any(f => string.Equals(f.Name, baseName, StringComparison.OrdinalIgnoreCase)))
            return baseName;

        var index = 2;
        while (Flows.Any(f => string.Equals(f.Name, $"{baseName}{index}", StringComparison.OrdinalIgnoreCase)))
            index++;
        return $"{baseName}{index}";
    }
}
