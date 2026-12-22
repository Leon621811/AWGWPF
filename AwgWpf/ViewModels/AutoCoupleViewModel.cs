using System.IO;
using System.Collections.ObjectModel;
using AwgWpf.Coupling;
using AwgWpf.Motion;

namespace AwgWpf.ViewModels;

/// <summary>自动耦合方案列表里的一行。</summary>
public sealed class AutoCoupleRow : ObservableObject
{
    public AutoCoupleRow(AutoCoupleProfile profile) => Model = profile;

    public AutoCoupleProfile Model { get; }

    public string Name
    {
        get => Model.Name;
        set
        {
            if (Model.Name == value)
                return;

            Model.Name = value ?? "";
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
        }
    }

    public string Summary => Model.Describe();

    public string Tooltip => Model.Tooltip;

    /// 刷新列表/状态。
    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Tooltip));
    }
}

/// <summary>爬山轴表格的一行（绑定用）。</summary>
public sealed class AutoCoupleAxisRow : ObservableObject
{
    private readonly AutoCoupleAxis _axis;

    public AutoCoupleAxisRow(AutoCoupleAxis axis) => _axis = axis;

    public AutoCoupleAxis Model => _axis;

    public string Name
    {
        get => _axis.Name;
        set
        {
            if (_axis.Name == value)
                return;

            _axis.Name = value ?? "";
            OnPropertyChanged();
        }
    }

    public bool Enabled
    {
        get => _axis.Enabled;
        set
        {
            if (_axis.Enabled == value)
                return;

            _axis.Enabled = value;
            OnPropertyChanged();
        }
    }

    public double Range
    {
        get => _axis.Range;
        set
        {
            if (Math.Abs(_axis.Range - value) < 1e-9)
                return;

            _axis.Range = value;
            OnPropertyChanged();
        }
    }

    public double Step
    {
        get => _axis.Step;
        set
        {
            if (Math.Abs(_axis.Step - value) < 1e-9)
                return;

            _axis.Step = value;
            OnPropertyChanged();
        }
    }

    public double MinStep
    {
        get => _axis.MinStep;
        set
        {
            if (Math.Abs(_axis.MinStep - value) < 1e-9)
                return;

            _axis.MinStep = value;
            OnPropertyChanged();
        }
    }
}

/// <summary>
/// 自动耦合（功率爬山）窗口的 ViewModel。
/// 参考原工程「爬山」流程，改成自适应步长爬山（粗扫 + 三点抛物线收缩）。
/// </summary>
public sealed class AutoCoupleViewModel : ObservableObject
{
    private AutoCoupleRow? _selected;
    private string _statusText = "";
    private string _resultText = "";
    private bool _isBusy;
    private bool _isDirty;
    private CancellationTokenSource? _cts;

    public AutoCoupleViewModel()
    {
        foreach (var profile in AutoCoupleHub.Profiles)
            Profiles.Add(new AutoCoupleRow(profile));

        if (Profiles.Count == 0)
            Profiles.Add(new AutoCoupleRow(AutoCoupleProfile.CreateDefault(1)));

        foreach (var row in Profiles)
            EnsureAxes(row.Model);

        Selected = Profiles[0];
        StatusText = $"已载入 {Profiles.Count} 个方案（{AutoCoupleHub.ConfigPath}）";
    }

    public ObservableCollection<AutoCoupleRow> Profiles { get; } = new();

    public ObservableCollection<AutoCoupleAxisRow> AxisRows { get; } = new();

    public ObservableCollection<AutoCoupleStep> Steps { get; } = new();

    public string ConfigPath => AutoCoupleHub.ConfigPath;

    public AutoCoupleRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value))
                return;

            RebuildAxisRows();
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(Summary));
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

    public string ResultText
    {
        get => _resultText;
        private set => SetProperty(ref _resultText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public bool IsDirty
    {
        get => _isDirty;
        private set => SetProperty(ref _isDirty, value);
    }

    public IReadOnlyList<string> AxisOptions => MotionHub.Axes
        .Where(a => a.Enabled)
        .Select(a => a.DisplayName)
        .ToList();

    public IReadOnlyList<string> PositionOptions => CouplingHub.Positions.Select(p => p.Name).ToList();

    private void RebuildAxisRows()
    {
        AxisRows.Clear();
        if (_selected is null)
            return;

        foreach (var axis in _selected.Model.Axes)
            AxisRows.Add(new AutoCoupleAxisRow(axis));
    }

    public void AddAxis()
    {
        if (_selected is null)
            return;

        var axis = AutoCoupleAxis.Create(AxisOptions.FirstOrDefault() ?? "输入X", 20, 4, 0.5);
        _selected.Model.Axes.Add(axis);
        AxisRows.Add(new AutoCoupleAxisRow(axis));
        NotifyEdited();
    }

    public void RemoveAxis(AutoCoupleAxisRow? row)
    {
        if (_selected is null || row is null)
            return;

        _selected.Model.Axes.Remove(row.Model);
        AxisRows.Remove(row);
        NotifyEdited();
    }

    public void AddProfile()
    {
        var profile = AutoCoupleProfile.CreateDefault(Profiles.Count + 1);
        EnsureAxes(profile);
        var row = new AutoCoupleRow(profile);
        Profiles.Add(row);
        Selected = row;
        NotifyEdited();
    }

    public void DuplicateSelected()
    {
        if (_selected is null)
            return;

        var clone = _selected.Model.Clone();
        clone.Name = $"{clone.Name}-副本";
        var row = new AutoCoupleRow(clone);
        Profiles.Insert(Profiles.IndexOf(_selected) + 1, row);
        Selected = row;
        NotifyEdited();
    }

    public void RemoveSelected()
    {
        if (_selected is null)
            return;

        var removed = _selected;
        Profiles.Remove(removed);
        Selected = Profiles.FirstOrDefault();
        StatusText = $"已删除「{removed.Name}」";
        IsDirty = true;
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
            AutoCoupleHub.Update(Profiles.Select(p => p.Model));
            IsDirty = false;
            StatusText = $"已保存 {Profiles.Count} 个方案到 {AutoCoupleHub.ConfigPath}";
            foreach (var row in Profiles)
                row.Refresh();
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

        foreach (var row in Profiles)
        {
            var p = row.Model;
            var name = string.IsNullOrWhiteSpace(p.Name) ? "（未命名）" : p.Name.Trim();

            if (string.IsNullOrWhiteSpace(p.Name))
            {
                error = "有方案没填名称";
                return false;
            }

            if (!p.EnabledAxes.Any())
            {
                error = $"方案「{name}」没有启用任何爬山轴";
                return false;
            }

            foreach (var axis in p.EnabledAxes)
            {
                if (MotionHub.Service.FindAxis(axis.Name) is null)
                {
                    error = $"方案「{name}」的轴「{axis.Name}」不在系统里（用下拉选系统轴名）";
                    return false;
                }

                if (axis.Range < 0 || axis.Step <= 0 || axis.MinStep <= 0)
                {
                    error = $"方案「{name}」轴「{axis.Name}」的范围/步距/最小步距不合法";
                    return false;
                }
            }

            if (p.Samples < 1 || p.MaxRounds < 1)
            {
                error = $"方案「{name}」的采样次数/最大轮数必须 ≥ 1";
                return false;
            }

            if (p.UseCouplingPosition && CouplingHub.Find(p.CouplingPositionName) is null)
            {
                error = $"方案「{name}」的耦合位置「{p.CouplingPositionName}」不存在";
                return false;
            }
        }

        return true;
    }

    public void NotifyEdited()
    {
        IsDirty = true;
        OnPropertyChanged(nameof(Summary));
        _selected?.Refresh();
    }

    public async Task<AutoCoupleResult> RunAsync()
    {
        if (_selected is null || IsBusy)
            return new AutoCoupleResult(false, "没有选中方案或正在运行", 0, 0, 0,
                Array.Empty<AutoCoupleStep>(), new Dictionary<string, double>(), "");

        if (!Validate(out var error))
        {
            StatusText = error;
            return new AutoCoupleResult(false, error, 0, 0, 0, Array.Empty<AutoCoupleStep>(),
                new Dictionary<string, double>(), "");
        }

        var profile = _selected.Model;
        _cts = new CancellationTokenSource();
        IsBusy = true;
        Steps.Clear();
        ResultText = "";
        StatusText = $"正在自动耦合「{profile.Name}」…";

        var progress = new Progress<string>(text => StatusText = text);

        try
        {
            var result = await Task.Run(() => AutoCoupleRunner.RunAsync(profile, progress, _cts.Token))
                .ConfigureAwait(true);

            foreach (var step in result.Steps)
                Steps.Add(step);

            ResultText = result.Summary;
            StatusText = result.Summary;
            return result;
        }
        catch (Exception ex)
        {
            StatusText = $"运行异常：{ex.GetType().Name} - {ex.Message}";
            return new AutoCoupleResult(false, StatusText, 0, 0, 0, Array.Empty<AutoCoupleStep>(),
                new Dictionary<string, double>(), "");
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    public void CancelRun() => _cts?.Cancel();

    private static void EnsureAxes(AutoCoupleProfile profile)
    {
        static string First(params string[] names)
        {
            foreach (var name in names)
            {
                var axis = MotionHub.Axes.FirstOrDefault(a =>
                    a.Enabled && string.Equals(a.DisplayName, name, StringComparison.OrdinalIgnoreCase));
                if (axis is not null)
                    return axis.DisplayName;
            }

            return "";
        }

        for (var i = 0; i < profile.Axes.Count; i++)
        {
            if (!string.IsNullOrWhiteSpace(profile.Axes[i].Name))
                continue;

            profile.Axes[i].Name = i switch
            {
                0 => First("输入X"),
                1 => First("输入Y"),
                2 => First("输入Z"),
                _ => First("输入θZ")
            };
        }

        var positions = CouplingHub.Positions;
        if (positions.Count > 0 && CouplingHub.Find(profile.CouplingPositionName) is null)
            profile.CouplingPositionName = (positions.FirstOrDefault(p => p.Name.Contains("光斑")) ?? positions[0]).Name;
    }
}
