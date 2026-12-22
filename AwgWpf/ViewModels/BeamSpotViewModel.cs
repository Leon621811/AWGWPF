using System.Collections.ObjectModel;
using System.Windows.Input;
using AwgWpf.Beam;
using AwgWpf.Coupling;
using AwgWpf.Motion;

namespace AwgWpf.ViewModels;

/// <summary>找最小光斑表格里的一行。</summary>
public sealed class BeamSpotRow : ObservableObject
{
    public BeamSpotRow(BeamSpotProfile profile) => Model = profile;

    public BeamSpotProfile Model { get; }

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
            OnPropertyChanged(nameof(StateText));
        }
    }

    /// State 的显示文本。
    public string StateText => Model.Enabled ? "" : "已停用";

    public string Summary => Model.Describe();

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
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Tooltip));
    }
}

/// <summary>「找最小光斑设置」窗口的 ViewModel。</summary>
public sealed class BeamSpotViewModel : ObservableObject
{
    private BeamSpotRow? _selected;
    private string _statusText = "";
    private string _liveText = "—";
    private bool _isBusy;
    private bool _isDirty;
    private CancellationTokenSource? _cts;

    public BeamSpotViewModel()
    {
        foreach (var profile in BeamSpotHub.Profiles)
            Profiles.Add(new BeamSpotRow(profile));

        Selected = Profiles.FirstOrDefault();
        StatusText = Profiles.Count == 0
            ? "还没有方案：点「新增」，选扫描轴（一般 输入Z）和步距范围就能用（流程里用「找最小光斑」+ 方案名引用）。"
            : $"已载入 {Profiles.Count} 个方案（{BeamSpotHub.ConfigPath}）";
    }

    public ObservableCollection<BeamSpotRow> Profiles { get; } = new();

    public string ConfigPath => BeamSpotHub.ConfigPath;

    public BeamSpotRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value))
                return;

            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(MetricOptions));
            OnPropertyChanged(nameof(AxisOptions));
            OnPropertyChanged(nameof(SelectedMetricText));
            OnPropertyChanged(nameof(SelectedAxisName));
            OnPropertyChanged(nameof(SelectedAxis2Name));
            OnPropertyChanged(nameof(SelectedDirectionText));
        }
    }

    /// 是否有Selection。
    public bool HasSelection => _selected is not null;

    public string Summary => _selected?.Model.Describe() ?? "";

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    /// <summary>实时读数（窗口定时刷新）：当前光斑宽度 / 峰值。</summary>
    public string LiveText
    {
        get => _liveText;
        set => SetProperty(ref _liveText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
                OnPropertyChanged(nameof(CanEdit));
        }
    }

    /// 是否可以Edit（用于命令 CanExecute）。
    public bool CanEdit => !_isBusy;

    public bool IsDirty
    {
        get => _isDirty;
        private set => SetProperty(ref _isDirty, value);
    }

    // ---------------- 下拉选项 ----------------

    public IReadOnlyList<string> MetricOptions => BeamSpotMetrics.All;

    /// <summary>扫描轴候选：全部已标定的轴（显示名）。</summary>
    public IReadOnlyList<string> AxisOptions => MotionHub.Axes
        .Where(a => a.Enabled)
        .Select(a => a.DisplayName)
        .ToList();

    public string SelectedMetricText
    {
        get => _selected?.Model.MetricText ?? BeamSpotMetrics.ClipText;
        set
        {
            if (_selected is null)
                return;
            var metric = BeamSpotMetrics.Parse(value);
            if (_selected.Model.Metric == metric)
                return;
            _selected.Model.Metric = metric;
            MarkDirty();
        }
    }

    public string SelectedAxisName
    {
        get => _selected?.Model.AxisName ?? "";
        set
        {
            if (_selected is null)
                return;
            if (_selected.Model.AxisName == value)
                return;
            _selected.Model.AxisName = value ?? "";
            MarkDirty();
        }
    }

    public IReadOnlyList<string> DirectionOptions { get; } = new[] { "先往正方向", "先往负方向" };

    public string SelectedDirectionText
    {
        get => (_selected?.Model.Direction ?? 1) >= 0 ? DirectionOptions[0] : DirectionOptions[1];
        set
        {
            if (_selected is null)
                return;
            var direction = string.Equals(value, DirectionOptions[1], StringComparison.Ordinal) ? -1 : 1;
            if (_selected.Model.Direction == direction)
                return;
            _selected.Model.Direction = direction;
            OnPropertyChanged();
            MarkDirty();
        }
    }

    public string SelectedAxis2Name
    {
        get => _selected?.Model.Axis2Name ?? "";
        set
        {
            if (_selected is null)
                return;
            if (_selected.Model.Axis2Name == value)
                return;
            _selected.Model.Axis2Name = value ?? "";
            MarkDirty();
        }
    }

    // ---------------- 增删改 ----------------

    public BeamSpotRow AddProfile(string? name = null)
    {
        var profile = BeamSpotProfile.CreateDefault(Profiles.Count + 1);
        profile.Name = UniqueName(string.IsNullOrWhiteSpace(name) ? profile.Name : name!);

        // 默认扫描轴：优先 Z（调焦），其次最后一根直线轴
        var zAxis = MotionHub.Axes.FirstOrDefault(a => a.DisplayName.Contains('Z') && !a.DisplayName.Contains('θ'));
        if (zAxis is not null)
            profile.AxisName = zAxis.DisplayName;

        // 默认速度按分辨率给：让 1mm 大约 3 秒（脉冲/mm × 3）—— 太慢会让扫描拖很久
        if (zAxis is { ModelFactor: > 0 })
            profile.SpeedPps = Math.Clamp(zAxis.ModelFactor * 1000.0, 500, 200000);
        if (profile.SpeedPps <= 0)
            profile.SpeedPps = 3000;

        var row = new BeamSpotRow(profile);
        Profiles.Add(row);
        Selected = row;
        MarkDirty($"已新增「{profile.Name}」，确认扫描轴/范围/步距后保存");
        return row;
    }

    public void DuplicateSelected()
    {
        if (_selected is null)
            return;

        var clone = _selected.Model.Clone();
        clone.Name = UniqueName($"{clone.Name}-副本");
        var row = new BeamSpotRow(clone);
        var index = Profiles.IndexOf(_selected);
        Profiles.Insert(index + 1, row);
        Selected = row;
        MarkDirty($"已复制为「{clone.Name}」");
    }

    public void RemoveSelected()
    {
        if (_selected is null)
            return;

        var removed = _selected;
        var index = Profiles.IndexOf(removed);
        Profiles.Remove(removed);
        Selected = Profiles.Count == 0 ? null : Profiles[Math.Min(index, Profiles.Count - 1)];
        MarkDirty($"已删除「{removed.Name}」");
    }

    public void MoveSelected(int delta)
    {
        if (_selected is null)
            return;

        var index = Profiles.IndexOf(_selected);
        var target = index + delta;
        if (target < 0 || target >= Profiles.Count)
            return;

        Profiles.Move(index, target);
        Selected = Profiles[target];
        MarkDirty();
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
            BeamSpotHub.Update(Profiles.Select(p => p.Model));
            IsDirty = false;
            StatusText = $"已保存 {Profiles.Count} 个方案到 {BeamSpotHub.ConfigPath}（流程里立即可用）";
            foreach (var row in Profiles)
                row.Refresh();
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

        if (Profiles.Count == 0)
        {
            error = "至少要有一个方案";
            return false;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Profiles)
        {
            var p = row.Model;
            var name = string.IsNullOrWhiteSpace(p.Name) ? "（未命名）" : p.Name.Trim();

            if (string.IsNullOrWhiteSpace(p.Name))
            {
                error = "有方案没填名称：流程里靠名字引用，必须唯一";
                return false;
            }

            if (!names.Add(name))
            {
                error = $"方案名「{name}」重复了：流程里靠名字找方案，必须唯一";
                return false;
            }

            if (BeamSpotRunner.FindAxis(p.AxisName) is null)
            {
                error = $"方案「{name}」的扫描轴「{p.AxisName}」不在 Motor.ini 里";
                return false;
            }

            if (p.HasAxis2 && BeamSpotRunner.FindAxis(p.Axis2Name) is null)
            {
                error = $"方案「{name}」的第二扫描轴「{p.Axis2Name}」不在 Motor.ini 里";
                return false;
            }

            if (p.HasAxis2 && string.Equals(p.Axis2Name.Trim(), p.AxisName.Trim(), StringComparison.Ordinal))
            {
                error = $"方案「{name}」的扫描轴和扫描轴2 是同一根：改成两根不同的轴，或把扫描轴2 留空";
                return false;
            }

            if (p.Range <= 0 || p.Step <= 0)
            {
                error = $"方案「{name}」的扫描范围 / 扫描步距必须大于 0";
                return false;
            }

            if (p.Step > p.Range * 2)
            {
                error = $"方案「{name}」的扫描步距({p.Step:0.###})比整个扫描范围(±{p.Range:0.###})还大：只会测到 2~3 个点";
                return false;
            }

            if (p.FineRange <= 0 || p.FineStep <= 0)
            {
                error = $"方案「{name}」的细扫范围 / 细扫步距必须大于 0";
                return false;
            }

            if (p.FineStep > p.FineRange * 2)
            {
                error = $"方案「{name}」的细扫步距({p.FineStep:0.###})比细扫范围(±{p.FineRange:0.###})还大";
                return false;
            }

            if (p.StepCount > 2001)
            {
                error = $"方案「{name}」按这个步距要扫 {p.StepCount} 点（上限 2001）：把范围改小或步距改大";
                return false;
            }

            if (p.SpeedPps <= 0)
            {
                error = $"方案「{name}」的扫描速度必须大于 0（pps）";
                return false;
            }

            if (p.SettleMs is < 0 or > 3000)
            {
                error = $"方案「{name}」的停留时间需在 0~3000ms";
                return false;
            }

            if (p.Frames is < 1 or > 9)
            {
                error = $"方案「{name}」的取帧数需在 1~9";
                return false;
            }

            if (p.Tolerance < 0)
            {
                error = $"方案「{name}」的收敛值不能是负数（0 = 不提前停）";
                return false;
            }

            if (p.MaxWidth < 0)
            {
                error = $"方案「{name}」的最大宽度不能是负数（0 = 不判）";
                return false;
            }

            if (p.TimeoutSeconds < 10)
            {
                error = $"方案「{name}」的超时至少 10 秒（一次扫描 + 光斑仪读数需要时间）";
                return false;
            }

            if (p.HasAxis2 && p.Rounds is < 1 or > 4)
            {
                error = $"方案「{name}」的轮数需在 1~4";
                return false;
            }
        }

        return true;
    }

    // ---------------- 试调 ----------------

    /// <summary>当前是否连了光斑仪。</summary>
    public bool BeamConnected => BeamProfilerHub.Service.IsConnected;

    /// BeamState 的显示文本。
    public string BeamStateText => BeamProfilerHub.Service.IsConnected
        ? $"光斑仪 {BeamProfilerHub.Settings.SlitWidthMicrons}μm 狭缝已连接"
        : "光斑仪未连接（到「光束分析」页或设备设置里连接 BP209）";

    public async Task TestAsync()
    {
        if (_selected is null || IsBusy)
            return;

        // 试调前就地校验这一个方案
        if (!Validate(out var error))
        {
            StatusText = error;
            return;
        }

        var profile = _selected.Model;
        _cts = new CancellationTokenSource();
        IsBusy = true;
        StatusText = $"正在按「{profile.Name}」试调…";
        MarkDirty(keepDirty: true);

        var progress = new Progress<string>(text => LiveText = text);

        try
        {
            var result = await Task.Run(() => BeamSpotRunner.RunPlanAsync(profile, progress, _cts.Token))
                .ConfigureAwait(true);

            StatusText = result.Message;
            OnPropertyChanged(nameof(Summary));
            _selected.Refresh();
        }
        catch (Exception ex)
        {
            StatusText = $"试调异常：{ex.GetType().Name} - {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    public void CancelTest() => _cts?.Cancel();

    // ---------------- 辅助 ----------------

    private string UniqueName(string baseName)
    {
        var name = baseName.Trim();
        if (!Profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            return name;

        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{name}{i}";
            if (!Profiles.Any(p => string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }

        return $"{name}{Guid.NewGuid():N}"[..12];
    }

    private void MarkDirty(string? status = null, bool keepDirty = false)
    {
        IsDirty = true;
        if (status is not null)
            StatusText = status;
        OnPropertyChanged(nameof(Summary));
        _selected?.Refresh();
    }

    /// <summary>界面改完参数后调用（刷新摘要/脏标记）。</summary>
    public void NotifyEdited() => MarkDirty();
}
