using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AwgWpf.Coupling;
using AwgWpf.Motion;
using AwgWpf.Motor;

namespace AwgWpf.ViewModels;

/// <summary>耦合位置列表里的一行（对应一个 <see cref="CouplingPosition"/>）。</summary>
public sealed class CouplingPositionRow : ObservableObject
{
    private int _index;

    public CouplingPositionRow(CouplingPosition model) => Model = model;

    public CouplingPosition Model { get; }

    /// <summary>1 基序号 = 执行顺序。</summary>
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
            var text = value ?? "";
            if (Model.Name == text)
                return;

            Model.Name = text;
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
            OnPropertyChanged(nameof(StateText));
        }
    }

    public string Note
    {
        get => Model.Note;
        set
        {
            var text = value ?? "";
            if (Model.Note == text)
                return;

            Model.Note = text;
            OnPropertyChanged();
        }
    }

    public string AxisSummary
    {
        get
        {
            if (Model.IsEmpty)
                return "未配置轴";

            var steps = Model.StepCount;
            return steps > 1 ? $"{Model.AxisCount} 个轴 · {steps} 步" : $"{Model.AxisCount} 个轴";
        }
    }

    // ---------------- 运行速度 ----------------

    public IReadOnlyList<string> SpeedModeOptions { get; } = new[]
    {
        "常速（不加减速）",
        "梯形（加/减速）",
        "S 曲线（柔性启停）"
    };

    /// <summary>是否用各轴的 Motor.ini 默认速度（默认是，和以前一致）。</summary>
    public bool UseAxisDefaultSpeed
    {
        get => Model.UseAxisDefaultSpeed;
        set
        {
            if (Model.UseAxisDefaultSpeed == value)
                return;

            Model.UseAxisDefaultSpeed = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(UseCustomSpeed));
            OnPropertyChanged(nameof(SpeedSummary));
            OnPropertyChanged(nameof(IsProfileMode));
            OnPropertyChanged(nameof(IsSCurve));
        }
    }

    public bool UseCustomSpeed => !Model.UseAxisDefaultSpeed;

    public string SpeedModeText
    {
        get => Motion.MotionProfile.ModeText(Model.SpeedMode);
        set
        {
            var mode = Motion.MotionProfile.ParseMode(value);
            if (Model.SpeedMode == mode)
            {
                OnPropertyChanged();
                return;
            }

            Model.SpeedMode = mode;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsProfileMode));
            OnPropertyChanged(nameof(IsSCurve));
            OnPropertyChanged(nameof(SpeedSummary));
        }
    }

    /// <summary>是否需要加/减速参数（梯形、S 曲线）。</summary>
    public bool IsProfileMode => Model.SpeedMode != Motion.MotionSpeedMode.ConstSpeed;

    /// <summary>只有 S 曲线模式才用 S 段时长。</summary>
    public bool IsSCurve => Model.SpeedMode == Motion.MotionSpeedMode.SCurve;

    public string SpeedText
    {
        get => Format(Model.SpeedPps);
        set => SetSpeedNumber(value, v => Model.SpeedPps = v, nameof(SpeedText));
    }

    public string StartSpeedText
    {
        get => Format(Model.StartSpeedPps);
        set => SetSpeedNumber(value, v => Model.StartSpeedPps = v, nameof(StartSpeedText));
    }

    public string AccelText
    {
        get => Format(Model.AccelPps2);
        set => SetSpeedNumber(value, v => Model.AccelPps2 = v, nameof(AccelText));
    }

    public string DecelText
    {
        get => Format(Model.DecelPps2);
        set => SetSpeedNumber(value, v => Model.DecelPps2 = v, nameof(DecelText));
    }

    public string SCurveText
    {
        get => Format(Model.SCurveSeconds);
        set => SetSpeedNumber(value, v => Model.SCurveSeconds = v, nameof(SCurveText));
    }

    public string SpeedSummary => Model.SpeedSummary;

    private void SetSpeedNumber(string? text, Action<double> apply, string propertyName)
    {
        if (double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.CurrentCulture, out var value)
            || double.TryParse(text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out value))
        {
            apply(value);
            OnPropertyChanged(nameof(SpeedSummary));
        }

        OnPropertyChanged(propertyName);
    }

    private static string Format(double value)
        => value.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);

    /// State 的显示文本。
    public string StateText => Model.Enabled ? "" : "已停用";

    public string Tooltip
    {
        get
        {
            var axes = MotionHub.Axes;
            var detail = Model.Describe(axes);
            var steps = Model.DescribeSteps(axes);
            var stepText = string.IsNullOrEmpty(steps) ? "" : $"\n{steps}";
            var note = string.IsNullOrWhiteSpace(Model.Note) ? "" : $"\n备注：{Model.Note}";
            return $"{Model.Name}\n{detail}{stepText}{note}";
        }
    }

    /// <summary>位置内容变了（勾选/取值/改名/速度）后刷新界面。</summary>
    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(Note));
        OnPropertyChanged(nameof(AxisSummary));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(Tooltip));
        OnPropertyChanged(nameof(UseAxisDefaultSpeed));
        OnPropertyChanged(nameof(UseCustomSpeed));
        OnPropertyChanged(nameof(SpeedModeText));
        OnPropertyChanged(nameof(IsProfileMode));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(StartSpeedText));
        OnPropertyChanged(nameof(AccelText));
        OnPropertyChanged(nameof(DecelText));
        OnPropertyChanged(nameof(SCurveText));
        OnPropertyChanged(nameof(SpeedSummary));
    }
}

/// <summary>轴清单里的一行：某个位置对某个轴的参与状态、设定位置与当前值。</summary>
public sealed class AxisTargetRow : ObservableObject
{
    private readonly CouplingPosition _position;
    private bool _isIncluded;
    private string _valueText = "";
    private string _stepText = "";
    private string _currentText = "—";

    public AxisTargetRow(CouplingPosition position, AxisConfig? axis, string key)
    {
        _position = position;
        Axis = axis;
        Key = key;
        _isIncluded = position.Includes(key);
        _valueText = position.ValueOf(key) is { } value ? Format(value) : "";
        _stepText = position.StepOf(key).ToString(CultureInfo.CurrentCulture);
    }

    public AxisConfig? Axis { get; }

    /// <summary>Motor.ini 的轴 Key。</summary>
    public string Key { get; }

    /// <summary>轴是否还在 Motor.ini 里（删轴后旧点位会保留并标成“轴已不存在”）。</summary>
    public bool Exists => Axis is not null;

    public string DisplayName => Axis?.DisplayName ?? Key;

    /// Channel 的显示文本。
    public string ChannelText => Axis is null ? "-" : Axis.Channel.ToString();

    /// Unit 的显示文本。
    public string UnitText => Axis?.UnitText ?? "";

    /// <summary>步序（1 起，可手填）：同一步的轴同时动，该步停稳后才走下一步。</summary>
    public string StepText
    {
        get => _stepText;
        set
        {
            var text = (value ?? "").Trim();
            if (_stepText == text)
                return;

            _stepText = text;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StepErrorText));
            OnPropertyChanged(nameof(StateText));

            if (TryParseStep(text, out var step))
                _position.SetStep(Key, step);
        }
    }

    public string StepErrorText
        => _isIncluded && !TryParseStep(_stepText, out _) ? "步序需为 1~99" : "";

    private static bool TryParseStep(string text, out int step)
        => int.TryParse(text, out step) && step is >= 1 and <= CouplingPosition.MaxStep;

    /// <summary>参与：勾选后该位置保存/移动到该轴。</summary>
    public bool IsIncluded
    {
        get => _isIncluded;
        set
        {
            if (_isIncluded == value)
                return;

            _isIncluded = value;
            if (value)
            {
                if (!_position.Includes(Key))
                {
                    // 勾选参与时取值优先级：已填写的设定值 → 刚读到的当前值 → 0
                    var parsed = TryParse(_valueText, out var typed)
                        ? typed
                        : TryParse(_currentText, out var current) ? current : 0;
                    _position.Set(Key, parsed);
                    ValueText = Format(parsed);
                }
            }
            else
            {
                _position.Remove(Key);
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(ValueErrorText));
            OnPropertyChanged(nameof(StepErrorText));
            OnPropertyChanged(nameof(StateText));
        }
    }

    /// <summary>设定位置（工程单位，可手填）。</summary>
    public string ValueText
    {
        get => _valueText;
        set
        {
            var text = value ?? "";
            if (_valueText == text)
                return;

            _valueText = text;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ValueErrorText));
            OnPropertyChanged(nameof(StateText));
            if (_isIncluded && TryParse(text, out var parsed))
                _position.Set(Key, parsed);
        }
    }

    /// <summary>当前值（只读，点「取当前」/「刷新当前值」更新）。</summary>
    public string CurrentText
    {
        get => _currentText;
        private set
        {
            if (SetProperty(ref _currentText, value))
                OnPropertyChanged(nameof(HasCurrent));
        }
    }

    /// 是否有Current。
    public bool HasCurrent => _currentText != "—";

    public string ValueErrorText
        => _isIncluded && !TryParse(_valueText, out _) ? "值格式错误" : "";

    /// <summary>状态列：轴已失效 / 值格式错误 / 步序错误（正常时为空）。</summary>
    public string StateText
    {
        get
        {
            if (!Exists)
                return "轴已不存在";

            var stepError = StepErrorText;
            if (stepError.Length > 0)
                return stepError;

            return ValueErrorText;
        }
    }

    /// <summary>把读到的当前值填入设定位置，并自动勾选参与。</summary>
    public void ApplyCurrent(double value)
    {
        CurrentText = Format(value);
        if (!IsIncluded)
            IsIncluded = true;

        ValueText = Format(value);
        _position.Set(Key, value);
        OnPropertyChanged(nameof(ValueErrorText));
        OnPropertyChanged(nameof(StateText));
    }

    /// <summary>读不到当前值（卡未就绪 / 轴无效）。</summary>
    public void ClearCurrent() => CurrentText = "—";

    /// <summary>只更新只读的“当前值”显示，不改设定位置。</summary>
    public void SetCurrentOnly(double value) => CurrentText = Format(value);

    /// 刷新列表/状态。
    public void Refresh()
    {
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(ChannelText));
        OnPropertyChanged(nameof(UnitText));
        OnPropertyChanged(nameof(IsIncluded));
        OnPropertyChanged(nameof(ValueText));
        OnPropertyChanged(nameof(ValueErrorText));
        OnPropertyChanged(nameof(StepText));
        OnPropertyChanged(nameof(StepErrorText));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(CurrentText));
    }

    private static string Format(double value) => value.ToString("0.###", CultureInfo.CurrentCulture);

    private static bool TryParse(string text, out double value)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            value = 0;
            return false;
        }

        if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value))
            return true;
        return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
    }
}

/// <summary>
/// 耦合位置设置窗口的数据：位置列表（增删改排序）+ 当前位置的轴清单（参与/设定位置）。
/// </summary>
public sealed class CouplingPositionViewModel : ObservableObject
{
    private CouplingPositionRow? _selected;
    private string _statusText = "";
    private bool _isDirty;
    private bool _suspendDirty;

    public CouplingPositionViewModel() => LoadFromHub();

    public ObservableCollection<CouplingPositionRow> Positions { get; } = new();

    public ObservableCollection<AxisTargetRow> AxisRows { get; } = new();

    /// <summary>每轴速度（只列出参与本位置的轴）。</summary>
    public ObservableCollection<AxisSpeedRow> AxisSpeedRows { get; } = new();

    public string ConfigPath => CouplingHub.ConfigPath;

    public CouplingPositionRow? SelectedPosition
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value))
                return;

            OnPropertyChanged(nameof(HasSelection));
            RebuildAxisRows();
        }
    }

    /// 是否有Selection。
    public bool HasSelection => _selected is not null;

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

    /// <summary>从 <see cref="CouplingHub"/> 重新读取（未保存的修改会丢弃）。</summary>
    public void LoadFromHub()
    {
        _suspendDirty = true;
        try
        {
            Positions.Clear();
            foreach (var position in CouplingHub.Positions)
                Positions.Add(Track(new CouplingPositionRow(position.Clone())));

            RefreshIndexes();

            if (Positions.Count == 0)
            {
                // 首次使用给一行空位置，省得对着空白界面发呆（不点保存不会落盘）
                var row = CreateRow("位置1");
                Positions.Add(row);
                RefreshIndexes();
            }

            _selected = null;
            SelectedPosition = Positions[0];
            IsDirty = false;
            StatusText = Positions.Count == 0
                ? "还没有耦合位置，点「新增位置」开始"
                : $"已载入 {Positions.Count} 个位置（勾选参与的轴并填写设定位置后保存）";
        }
        finally
        {
            _suspendDirty = false;
        }
    }

    // ---------------- 位置增删排序 ----------------

    public CouplingPositionRow AddPosition(string? name = null)
    {
        var row = CreateRow(name ?? NextDefaultName());
        Positions.Add(row);
        RefreshIndexes();
        SelectedPosition = row;
        MarkDirty($"已新增「{row.Name}」，请勾选参与的轴并填写设定位置");
        return row;
    }

    public CouplingPositionRow? DuplicateSelected()
    {
        if (SelectedPosition is null)
            return null;

        var clone = CreateRow(MakeUniqueName($"{SelectedPosition.Name}-副本"));
        clone.Model.Enabled = SelectedPosition.Model.Enabled;
        clone.Model.Note = SelectedPosition.Model.Note;
        foreach (var pair in SelectedPosition.Model.AxisTargets)
            clone.Model.Set(pair.Key, pair.Value);

        var index = Positions.IndexOf(SelectedPosition);
        Positions.Insert(index + 1, clone);
        RefreshIndexes();
        SelectedPosition = clone;
        MarkDirty($"已复制为「{clone.Name}」");
        return clone;
    }

    public void RemoveSelected()
    {
        if (SelectedPosition is null)
            return;

        var removed = SelectedPosition;
        var index = Positions.IndexOf(removed);
        Positions.Remove(removed);
        RefreshIndexes();
        SelectedPosition = Positions.Count == 0 ? null : Positions[Math.Min(index, Positions.Count - 1)];
        MarkDirty($"已删除「{removed.Name}」");
    }

    /// <summary>上移 / 下移（delta = -1 / +1），调整执行顺序。</summary>
    public void MoveSelected(int delta)
    {
        if (SelectedPosition is null)
            return;

        var index = Positions.IndexOf(SelectedPosition);
        var target = index + delta;
        if (target < 0 || target >= Positions.Count)
            return;

        Positions.Move(index, target);
        RefreshIndexes();
        SelectedPosition = Positions[target];
        MarkDirty($"「{SelectedPosition.Name}」已移动到第 {target + 1} 位");
    }

    /// 刷新Indexes。
    public void RefreshIndexes()
    {
        for (var i = 0; i < Positions.Count; i++)
            Positions[i].Index = i + 1;
    }

    // ---------------- 轴清单 ----------------

    /// <summary>按当前选中位置重建轴清单（Motor.ini 的轴 + 位置上已失效的旧轴）。</summary>
    public void RebuildAxisRows()
    {
        AxisRows.Clear();
        if (_selected is null)
            return;

        var position = _selected.Model;
        var known = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var axis in MotionHub.Axes.OrderBy(a => a.Channel))
        {
            var row = new AxisTargetRow(position, axis, axis.Key);
            row.PropertyChanged += OnAxisRowChanged;
            AxisRows.Add(row);
            known.Add(axis.Key);
        }

        // 位置里存在、但 Motor.ini 里已经删掉的轴：也列出来，避免点位无声丢失
        foreach (var key in position.AxisTargets.Keys)
        {
            if (known.Contains(key))
                continue;

            var row = new AxisTargetRow(position, null, key);
            row.PropertyChanged += OnAxisRowChanged;
            AxisRows.Add(row);
        }

        RebuildSpeedRows();
        _selected.Refresh();
    }

    /// <summary>重建“每轴速度”表（只列参与本位置的轴）。</summary>
    public void RebuildSpeedRows()
    {
        AxisSpeedRows.Clear();
        if (_selected is null)
            return;

        var position = _selected.Model;
        foreach (var axis in MotionHub.Axes.OrderBy(a => a.Channel))
        {
            if (!position.Includes(axis.Key))
                continue;

            var row = new AxisSpeedRow(position, axis);
            row.PropertyChanged += OnSpeedRowChanged;
            AxisSpeedRows.Add(row);
        }
    }

    private void OnSpeedRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suspendDirty || e.PropertyName is null)
            return;

        if (e.PropertyName is nameof(AxisSpeedRow.UsePositionSpeed)
            or nameof(AxisSpeedRow.ModeText)
            or nameof(AxisSpeedRow.SpeedText)
            or nameof(AxisSpeedRow.StartText)
            or nameof(AxisSpeedRow.AccelText)
            or nameof(AxisSpeedRow.DecelText)
            or nameof(AxisSpeedRow.SCurveText))
        {
            _selected?.Refresh();
            MarkDirty();
        }
    }

    /// <summary>全部轴参与 / 全部不参与。</summary>
    public void SetAllIncluded(bool included)
    {
        foreach (var row in AxisRows)
            row.IsIncluded = included;

        _selected?.Refresh();
        MarkDirty(included ? "已勾选全部轴" : "已取消全部轴");
    }

    /// <summary>全部同一步（所有参与的轴一起动），等价于取消分步。</summary>
    public void SetAllSameStep()
    {
        foreach (var row in AxisRows)
            row.StepText = "1";

        _selected?.Refresh();
        MarkDirty("已改为「全部同一步」（同时动作）");
    }

    /// <summary>
    /// 按当前行的顺序给参与的轴依次编号 1、2、3…，即“一根一根动”。
    /// 行顺序就是轴号顺序（列表按轴号排序）。
    /// </summary>
    public void NumberStepsInOrder()
    {
        var step = 0;
        foreach (var row in AxisRows)
        {
            if (!row.IsIncluded)
                continue;

            step++;
            row.StepText = Math.Min(step, CouplingPosition.MaxStep).ToString(CultureInfo.CurrentCulture);
        }

        _selected?.Refresh();
        MarkDirty(step > 0
            ? $"已按列表顺序编号：{step} 步（一根一根动）"
            : "没有参与的轴，未编号");
    }

    /// <summary>只刷新“当前值”列，不改设定位置。</summary>
    public async Task RefreshCurrentAsync()
    {
        if (AxisRows.Count == 0)
        {
            StatusText = "Motor.ini 里没有配置任何轴";
            return;
        }

        var ok = 0;
        var fail = 0;
        foreach (var row in AxisRows.ToList())
        {
            if (!row.Exists)
            {
                row.ClearCurrent();
                continue;
            }

            var (success, value) = await Task.Run(() => MotionHub.Service.ReadPositionAsync(row.Key));
            if (success)
            {
                // 只回显当前值：不能走 ApplyCurrent，否则会把设定位置改掉
                row.SetCurrentOnly(value);
                ok++;
            }
            else
            {
                row.ClearCurrent();
                fail++;
            }
        }

        StatusText = fail == 0
            ? $"已刷新 {ok} 个轴的当前值"
            : $"刷新完成：成功 {ok} 个，失败 {fail} 个（运动控制卡未就绪或轴号无效）";
    }

    /// <summary>把当前值填成设定位置：axisKey=null 表示全部轴。</summary>
    public async Task CaptureAsync(string? axisKey = null)
    {
        var rows = axisKey is null
            ? AxisRows.ToList()
            : AxisRows.Where(r => string.Equals(r.Key, axisKey, StringComparison.OrdinalIgnoreCase)).ToList();

        if (rows.Count == 0)
        {
            StatusText = "没有可读取的轴";
            return;
        }

        var ok = 0;
        var fail = 0;
        foreach (var row in rows)
        {
            if (!row.Exists)
            {
                row.ClearCurrent();
                fail++;
                continue;
            }

            var (success, value) = await Task.Run(() => MotionHub.Service.ReadPositionAsync(row.Key));
            if (success)
            {
                row.ApplyCurrent(value);
                ok++;
            }
            else
            {
                row.ClearCurrent();
                fail++;
            }
        }

        _selected?.Refresh();
        if (ok > 0)
            MarkDirty();
        StatusText = fail == 0
            ? $"已把 {ok} 个轴的当前值填入设定位置"
            : $"取当前完成：成功 {ok} 个，失败 {fail} 个（运动控制卡未就绪或轴号无效）";
    }

    // ---------------- 移动 ----------------

    public async Task MoveSelectedAsync(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        if (SelectedPosition is null)
        {
            StatusText = "请先选择一个位置";
            return;
        }

        var result = await CouplingPositionRunner.MoveToAsync(SelectedPosition.Model, progress, ct);
        StatusText = result.Success ? result.Message : $"移动失败：{result.Message}";
    }

    // ---------------- 校验 / 保存 ----------------

    /// 校验当前配置。
    public bool Validate(out string message)
    {
        if (Positions.Count == 0)
        {
            message = "至少需要一个耦合位置";
            return false;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Positions)
        {
            var name = (row.Name ?? "").Trim();
            if (name.Length == 0)
            {
                message = $"第 {row.Index} 行的位置名称为空";
                return false;
            }

            if (!names.Add(name))
            {
                message = $"位置名称重复：「{name}」（流程按名称引用，必须唯一）";
                return false;
            }

            // 速度校验：只有“不用轴默认速度”时才检查
            if (!row.Model.UseAxisDefaultSpeed)
            {
                var model = row.Model;
                if (!(model.SpeedPps > 0))
                {
                    message = $"「{name}」最高速度必须大于 0（pps）";
                    return false;
                }

                if (model.StartSpeedPps < 0 || model.StartSpeedPps > model.SpeedPps)
                {
                    message = $"「{name}」起始速度需在 0 ~ 最高速度（{model.SpeedPps:0}）之间";
                    return false;
                }

                if (model.SpeedMode != Motion.MotionSpeedMode.ConstSpeed)
                {
                    if (!(model.AccelPps2 > 0) || !(model.DecelPps2 > 0))
                    {
                        message = $"「{name}」用梯形/S 曲线时，加速度、减速度必须大于 0（pps/s）";
                        return false;
                    }

                    if (model.SCurveSeconds < 0)
                    {
                        message = $"「{name}」S 曲线段时长不能为负数";
                        return false;
                    }
                }
            }

            // 每轴单独速度（只校验当前选中位置的行；其它位置保存过就是合法的）
            if (ReferenceEquals(row, _selected))
            {
                foreach (var speedRow in AxisSpeedRows)
                {
                    if (speedRow.UsePositionSpeed || speedRow.Custom is not { } custom)
                        continue;

                    if (!(custom.SpeedPps > 0))
                    {
                        message = $"「{name}」轴 {speedRow.AxisName} 的最高速度必须大于 0（pps）";
                        return false;
                    }

                    if (custom.StartSpeedPps < 0 || custom.StartSpeedPps > custom.SpeedPps)
                    {
                        message = $"「{name}」轴 {speedRow.AxisName} 的起始速度需在 0 ~ 最高速度（{custom.SpeedPps:0}）之间";
                        return false;
                    }

                    if (custom.Mode != Motion.MotionSpeedMode.ConstSpeed
                        && (!(custom.AccelPps2 > 0) || !(custom.DecelPps2 > 0)))
                    {
                        message = $"「{name}」轴 {speedRow.AxisName} 用梯形/S 曲线时，加速度、减速度必须大于 0";
                        return false;
                    }
                }
            }
        }

        foreach (var row in AxisRows)
        {
            if (row.IsIncluded && row.ValueErrorText.Length > 0)
            {
                message = $"「{_selected?.Name}」的轴「{row.DisplayName}」设定位置格式错误";
                return false;
            }

            if (row.IsIncluded && row.StepErrorText.Length > 0)
            {
                message = $"「{_selected?.Name}」的轴「{row.DisplayName}」步序错误（需为 1~{CouplingPosition.MaxStep}）";
                return false;
            }
        }

        message = "";
        return true;
    }

    /// 保存数据/结果。
    public string Save()
    {
        if (!Validate(out var message))
        {
            StatusText = message;
            return message;
        }

        foreach (var row in Positions)
        {
            row.Name = row.Name.Trim();
            row.Refresh();
        }

        var models = Positions.Select(r => r.Model.Clone()).ToList();
        CouplingHub.Update(models);
        IsDirty = false;

        var lost = models
            .SelectMany(p => p.AxisTargets.Keys)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Count(key => MotionHub.Axes.All(a => !string.Equals(a.Key, key, StringComparison.OrdinalIgnoreCase)));

        StatusText = lost > 0
            ? $"已保存 {models.Count} 个位置；其中 {lost} 个轴在 Motor.ini 中已不存在，请检查"
            : $"已保存 {models.Count} 个位置到 {CouplingHub.ConfigPath}";
        return "";
    }

    // ---------------- 内部 ----------------

    private CouplingPositionRow CreateRow(string name)
    {
        var position = CouplingPosition.CreateDefault(Positions.Count + 1);
        position.Name = name;
        return Track(new CouplingPositionRow(position));
    }

    private CouplingPositionRow Track(CouplingPositionRow row)
    {
        row.PropertyChanged += OnPositionRowChanged;
        return row;
    }

    private void OnPositionRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suspendDirty || e.PropertyName is null)
            return;

        // 只关心会影响保存内容的字段；Index/摘要等纯显示字段不标脏
        if (e.PropertyName is nameof(CouplingPositionRow.Name)
            or nameof(CouplingPositionRow.Note)
            or nameof(CouplingPositionRow.Enabled))
        {
            MarkDirty();
        }
    }

    private void OnAxisRowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_suspendDirty || e.PropertyName is null)
            return;

        if (e.PropertyName is nameof(AxisTargetRow.IsIncluded)
            or nameof(AxisTargetRow.ValueText)
            or nameof(AxisTargetRow.StepText))
        {
            _selected?.Refresh();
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

    private string NextDefaultName()
    {
        var index = 1;
        while (Positions.Any(p => string.Equals(p.Name, $"位置{index}", StringComparison.OrdinalIgnoreCase)))
            index++;
        return $"位置{index}";
    }

    private string MakeUniqueName(string baseName)
    {
        if (!Positions.Any(p => string.Equals(p.Name, baseName, StringComparison.OrdinalIgnoreCase)))
            return baseName;

        var index = 2;
        while (Positions.Any(p => string.Equals(p.Name, $"{baseName}{index}", StringComparison.OrdinalIgnoreCase)))
            index++;
        return $"{baseName}{index}";
    }
}

/// <summary>「每轴速度」表的一行：某根轴在这个位置单独用的速度参数。</summary>
public sealed class AxisSpeedRow : ObservableObject
{
    private readonly CouplingPosition _position;
    private readonly AxisConfig _axis;
    private bool _usePositionSpeed;

    public AxisSpeedRow(CouplingPosition position, AxisConfig axis)
    {
        _position = position;
        _axis = axis;
        _usePositionSpeed = !position.HasAxisSpeed(axis.Key);
    }

    public IReadOnlyList<string> SpeedModeOptions { get; } = new[]
    {
        "常速（不加减速）",
        "梯形（加/减速）",
        "S 曲线（柔性启停）"
    };

    public string AxisName => $"#{_axis.Channel}  {_axis.DisplayName}";

    /// Unit 的显示文本。
    public string UnitText => _axis.UnitText;

    /// <summary>true = 用位置统一速度（不单独配）。取消勾选后本轴参数才生效。</summary>
    public bool UsePositionSpeed
    {
        get => _usePositionSpeed;
        set
        {
            if (_usePositionSpeed == value)
                return;

            _usePositionSpeed = value;
            if (value)
            {
                _position.RemoveAxisSpeed(_axis.Key);
            }
            else
            {
                // 关闭“用位置速度”时，把位置当前参数抄一份作为起点
                _position.SetAxisSpeed(_axis.Key, new AxisSpeedOverride
                {
                    Mode = _position.SpeedMode,
                    SpeedPps = _position.SpeedPps,
                    StartSpeedPps = _position.StartSpeedPps,
                    AccelPps2 = _position.AccelPps2,
                    DecelPps2 = _position.DecelPps2,
                    SCurveSeconds = _position.SCurveSeconds
                });
            }

            OnPropertyChanged();
            OnPropertyChanged(nameof(CanEdit));
            OnPropertyChanged(nameof(ModeText));
            OnPropertyChanged(nameof(SpeedText));
            OnPropertyChanged(nameof(StartText));
            OnPropertyChanged(nameof(AccelText));
            OnPropertyChanged(nameof(DecelText));
            OnPropertyChanged(nameof(SCurveText));
            OnPropertyChanged(nameof(IsProfileMode));
            OnPropertyChanged(nameof(IsSCurve));
            OnPropertyChanged(nameof(Summary));
        }
    }

    /// <summary>只有取消“用位置速度”后，这一行的参数才可编辑。</summary>
    public bool CanEdit => !_usePositionSpeed;

    /// <summary>该轴单独配的参数（null = 用位置速度）。</summary>
    public AxisSpeedOverride? Custom => _position.SpeedOf(_axis.Key);

    /// <summary>实际生效的参数（没单独配就是位置统一参数）。</summary>
    private AxisSpeedOverride Effective
        => Custom ?? new AxisSpeedOverride
        {
            Mode = _position.SpeedMode,
            SpeedPps = _position.SpeedPps,
            StartSpeedPps = _position.StartSpeedPps,
            AccelPps2 = _position.AccelPps2,
            DecelPps2 = _position.DecelPps2,
            SCurveSeconds = _position.SCurveSeconds
        };

    public string ModeText
    {
        get => Motion.MotionProfile.ModeText(Effective.Mode);
        set
        {
            var target = Custom;
            if (target is null)
                return;

            var mode = Motion.MotionProfile.ParseMode(value);
            if (target.Mode == mode)
            {
                OnPropertyChanged();
                return;
            }

            target.Mode = mode;
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsProfileMode));
            OnPropertyChanged(nameof(IsSCurve));
            OnPropertyChanged(nameof(Summary));
        }
    }

    /// 是否ProfileMode。
    public bool IsProfileMode => Effective.Mode != Motion.MotionSpeedMode.ConstSpeed;

    /// 是否SCurve。
    public bool IsSCurve => Effective.Mode == Motion.MotionSpeedMode.SCurve;

    public string SpeedText
    {
        get => Format(Effective.SpeedPps);
        set
        {
            if (Custom is not { } target || !TryParse(value, out var number))
            {
                OnPropertyChanged();
                return;
            }

            target.SpeedPps = number;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
        }
    }

    public string StartText
    {
        get => Format(Effective.StartSpeedPps);
        set
        {
            if (Custom is not { } target || !TryParse(value, out var number))
            {
                OnPropertyChanged();
                return;
            }

            target.StartSpeedPps = number;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
        }
    }

    public string AccelText
    {
        get => Format(Effective.AccelPps2);
        set
        {
            if (Custom is not { } target || !TryParse(value, out var number))
            {
                OnPropertyChanged();
                return;
            }

            target.AccelPps2 = number;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
        }
    }

    public string DecelText
    {
        get => Format(Effective.DecelPps2);
        set
        {
            if (Custom is not { } target || !TryParse(value, out var number))
            {
                OnPropertyChanged();
                return;
            }

            target.DecelPps2 = number;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
        }
    }

    public string SCurveText
    {
        get => Format(Effective.SCurveSeconds);
        set
        {
            if (Custom is not { } target || !TryParse(value, out var number))
            {
                OnPropertyChanged();
                return;
            }

            target.SCurveSeconds = number;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
        }
    }

    public string Summary => _usePositionSpeed ? "用位置速度" : $"轴单独：{Effective.Describe()}";

    /// 刷新列表/状态。
    public void Refresh()
    {
        OnPropertyChanged(nameof(UsePositionSpeed));
        OnPropertyChanged(nameof(CanEdit));
        OnPropertyChanged(nameof(ModeText));
        OnPropertyChanged(nameof(SpeedText));
        OnPropertyChanged(nameof(StartText));
        OnPropertyChanged(nameof(AccelText));
        OnPropertyChanged(nameof(DecelText));
        OnPropertyChanged(nameof(SCurveText));
        OnPropertyChanged(nameof(IsProfileMode));
        OnPropertyChanged(nameof(IsSCurve));
        OnPropertyChanged(nameof(Summary));
    }

    private static string Format(double value)
        => value.ToString("0.###", System.Globalization.CultureInfo.CurrentCulture);

    private static bool TryParse(string? text, out double value)
        => double.TryParse(text, System.Globalization.NumberStyles.Float,
               System.Globalization.CultureInfo.CurrentCulture, out value)
           || double.TryParse(text, System.Globalization.NumberStyles.Float,
               System.Globalization.CultureInfo.InvariantCulture, out value);
}