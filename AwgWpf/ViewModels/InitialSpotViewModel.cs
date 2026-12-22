using System.Collections.ObjectModel;
using AwgWpf.Coupling;
using AwgWpf.Motion;

namespace AwgWpf.ViewModels;

/// <summary>初始光斑方案列表里的一行。</summary>
public sealed class InitialSpotRow : ObservableObject
{
    public InitialSpotRow(InitialSpotProfile profile) => Model = profile;

    public InitialSpotProfile Model { get; }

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
            OnPropertyChanged(nameof(Tooltip));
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

/// <summary>
/// 「寻找初始光斑」窗口的 ViewModel：光斑仪停在初始光位置，不居中/不平移通道，
/// 切首通道找、再切尾通道找，用输入 X/Y 轴 + 高斯强度/直径判定，记录坐标供调 θZ 平衡。
/// </summary>
public sealed class InitialSpotViewModel : ObservableObject
{
    private InitialSpotRow? _selected;
    private string _statusText = "";
    private string _summaryText = "";
    private string _detailText = "";
    private bool _isBusy;
    private bool _isDirty;
    private CancellationTokenSource? _cts;

    public InitialSpotViewModel()
    {
        foreach (var p in InitialSpotHub.Profiles)
            Profiles.Add(new InitialSpotRow(p));

        if (Profiles.Count == 0)
            Profiles.Add(new InitialSpotRow(InitialSpotProfile.CreateDefault(1)));

        foreach (var row in Profiles)
            EnsureAxes(row.Model);

        // 现场 Motor.ini 很可能没配软限位：这种情况下「行程中点」算不出来，
        // 自动改用「回初始光位置」（如果这个位置存在），保证页面能直接用。
        foreach (var row in Profiles)
            AutoPickStageMode(row.Model);

        Selected = Profiles[0];
        RestoreLastResult();
        StatusText = $"已载入 {Profiles.Count} 个方案（{InitialSpotHub.ConfigPath}）";
    }

    public ObservableCollection<InitialSpotRow> Profiles { get; } = new();

    /// <summary>结果表：每个通道一行。</summary>
    public ObservableCollection<InitialSpotData> Results { get; } = new();

    public string ConfigPath => InitialSpotHub.ConfigPath;

    public InitialSpotRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value))
                return;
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

    public string ResultSummary
    {
        get => _summaryText;
        private set => SetProperty(ref _summaryText, value);
    }

    public string DetailText
    {
        get => _detailText;
        private set => SetProperty(ref _detailText, value);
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

    public IReadOnlyList<int> ChannelOptions { get; } = new[] { 1, 2, 3, 4 };

    public IReadOnlyList<string> AxisOptions => MotionHub.Axes
        .Where(a => a.Enabled)
        .Select(a => a.DisplayName)
        .ToList();

    public IReadOnlyList<string> PositionOptions
        => CouplingHub.Positions.Select(p => p.Name).ToList();

    public IReadOnlyList<string> StageModeOptions { get; } = new[] { "移到行程中点（推荐）", "回初始光位置", "不动（用当前位置）" };

    /// <summary>找光前怎么定位光斑仪（跟方案走）。</summary>
    public string StageModeText
    {
        get => InitialSpotProfile.StageModeText(_selected?.Model.StageCenterMode ?? 0);
        set
        {
            if (_selected is null)
                return;

            var mode = value switch
            {
                "回初始光位置" => 1,
                "不动（用当前位置）" => 2,
                _ => 0
            };

            if (_selected.Model.StageCenterMode == mode)
                return;

            _selected.Model.StageCenterMode = mode;
            OnPropertyChanged();
            OnPropertyChanged(nameof(StageModeHint));
            NotifyEdited();
        }
    }

    public string StageModeHint => _selected?.Model.StageCenterMode switch
    {
        1 => "回到 CouplingPositions.ini 里的命名位置",
        2 => "用当前位置，不做任何归中",
        _ => "按软限位算行程中点 + 位置回读验证，能确认真的在中间"
    };

    public IReadOnlyList<string> FitScaleOptions { get; } = new[] { "自动", "×100（小数→%）", "就是百分比" };

    public string FitScaleText
    {
        get => _selected?.Model.FitScaleText ?? "自动";
        set
        {
            if (_selected is null)
                return;

            var scale = value switch
            {
                "×100（小数→%）" => 1,
                "就是百分比" => 2,
                _ => 0
            };

            if (_selected.Model.FitScale == scale)
                return;

            _selected.Model.FitScale = scale;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    // ---------------- 增删改 ----------------

    public InitialSpotRow AddProfile()
    {
        var profile = InitialSpotProfile.CreateDefault(Profiles.Count + 1);
        EnsureAxes(profile);
        var row = new InitialSpotRow(profile);
        Profiles.Add(row);
        Selected = row;
        NotifyEdited();
        return row;
    }

    public void DuplicateSelected()
    {
        if (_selected is null)
            return;

        var clone = _selected.Model.Clone();
        clone.Name = $"{clone.Name}-副本";
        var row = new InitialSpotRow(clone);
        Profiles.Insert(Profiles.IndexOf(_selected) + 1, row);
        Selected = row;
        NotifyEdited();
    }

    public void RemoveSelected()
    {
        if (_selected is null)
            return;

        var index = Profiles.IndexOf(_selected);
        var removed = _selected;
        Profiles.Remove(removed);
        Selected = Profiles.Count == 0 ? null : Profiles[Math.Min(index, Profiles.Count - 1)];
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
            InitialSpotHub.Update(Profiles.Select(p => p.Model));
            IsDirty = false;
            StatusText = $"已保存 {Profiles.Count} 个方案到 {InitialSpotHub.ConfigPath}";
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

            if (p.XStep <= 0 || p.YStep <= 0)
            {
                error = $"方案「{name}」的 X/Y 步距必须大于 0";
                return false;
            }

            if (p.XRange <= 0 || p.YRange <= 0)
            {
                error = $"方案「{name}」的 X/Y 范围必须大于 0";
                return false;
            }

            if (BeamSpotRunner.FindAxis(p.InputXAxis) is null)
            {
                error = $"方案「{name}」的输入 X 轴「{p.InputXAxis}」不在 Motor.ini 里";
                return false;
            }

            if (BeamSpotRunner.FindAxis(p.InputYAxis) is null)
            {
                error = $"方案「{name}」的输入 Y 轴「{p.InputYAxis}」不在 Motor.ini 里";
                return false;
            }

            if (p.FirstChannel <= 0 && p.LastChannel <= 0)
            {
                error = $"方案「{name}」至少要配一个通道";
                return false;
            }

            if (p.StageCenterMode == 0)
            {
                foreach (var axisName in new[] { p.StageAxis1, p.StageAxis2 })
                {
                    if (string.IsNullOrWhiteSpace(axisName))
                        continue;

                    var axis = BeamSpotRunner.FindAxis(axisName);
                    if (axis is null)
                    {
                        error = $"方案「{name}」的归中轴「{axisName}」不在 Motor.ini 里";
                        return false;
                    }

                    if (!axis.Limit.Enabled)
                    {
                        error = $"方案「{name}」的归中轴「{axis.DisplayName}」没配软限位，算不出行程中点（去「马达参数」填软限位，或把定位方式改成「回初始光位置」）";
                        return false;
                    }
                }
            }

            if (p.StageCenterMode == 1 && CouplingHub.Find(p.StartPositionName) is null)
            {
                error = $"方案「{name}」的初始光位置「{p.StartPositionName}」不在 CouplingPositions.ini 里";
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

    /// <summary>
    /// 把光斑仪当前位置记成一个耦合位置（当作「中间位」）。
    /// 没有软限位、算不出行程中点时，用这个也能保证「每次找光前回到同一个中间位置」。
    /// </summary>
    public async Task<string> SaveCurrentAsMiddlePositionAsync(string? name)
    {
        if (_selected is null)
            return "没有选中方案";

        var positionName = string.IsNullOrWhiteSpace(name) ? "光斑仪中间位" : name.Trim();
        var p = _selected.Model;

        var axisNames = new List<string> { p.StageAxis1, p.StageAxis2 };
        if (p.CenterStageZ && !string.IsNullOrWhiteSpace(p.StageAxis3))
            axisNames.Add(p.StageAxis3);

        var targets = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);
        var missing = new List<string>();

        foreach (var axisName in axisNames.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var axis = BeamSpotRunner.FindAxis(axisName)
                       ?? MotionHub.Axes.FirstOrDefault(a =>
                           string.Equals(a.DisplayName, axisName, StringComparison.OrdinalIgnoreCase));

            if (axis is null)
            {
                missing.Add($"{axisName}（不在 Motor.ini）");
                continue;
            }

            var (ok, value) = await MotionHub.Service.ReadPositionAsync(axis.Key).ConfigureAwait(true);
            if (ok)
                targets[axis.Key] = value;
            else
                missing.Add(axis.DisplayName);
        }

        if (targets.Count == 0)
            return $"记中间位失败：一个轴的位置都读不到（{string.Join("，", missing)}）";

        var existing = CouplingHub.Find(positionName)?.Clone();
        var position = existing ?? new CouplingPosition { Name = positionName };
        foreach (var pair in targets)
            position.Set(pair.Key, pair.Value);

        var list = CouplingHub.Positions.Select(x => x.Clone()).ToList();
        var index = list.FindIndex(x => string.Equals(x.Name, positionName, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
            list[index] = position;
        else
            list.Add(position);

        CouplingHub.Update(list);

        // 顺手把方案切到「回初始光位置」并指向这个中间位
        p.StageCenterMode = 1;
        p.StartPositionName = positionName;
        OnPropertyChanged(nameof(StageModeText));
        OnPropertyChanged(nameof(Summary));
        NotifyEdited();

        var detail = string.Join("，", targets.Select(t => $"{t.Key}={t.Value:0.###}"));
        var warn = missing.Count > 0 ? $"\n（没记上的轴：{string.Join("，", missing)}）" : "";
        return $"已把当前位置记为「{positionName}」：{detail}{warn}\n方案已切到「回初始光位置」并使用这个位置。";
    }

    // ---------------- 执行 ----------------

    /// <summary>跑一次；返回结果（窗口用来弹窗提醒）。</summary>
    public async Task<InitialSpotResult> RunAsync()
    {
        if (_selected is null || IsBusy)
            return new InitialSpotResult(false, "没有选中方案或正在运行", null, null, "");

        if (!Validate(out var error))
        {
            StatusText = error;
            return new InitialSpotResult(false, error, null, null, "");
        }

        var profile = _selected.Model;
        _cts = new CancellationTokenSource();
        IsBusy = true;
        Results.Clear();
        ResultSummary = "";
        DetailText = "";
        StatusText = $"正在寻找初始光斑「{profile.Name}」…";

        var progress = new Progress<string>(t => StatusText = t);

        try
        {
            var result = await Task.Run(() => InitialSpotRunner.RunAsync(profile, progress, _cts.Token))
                .ConfigureAwait(true);

            if (result.First is not null)
                Results.Add(result.First);
            if (result.Last is not null)
                Results.Add(result.Last);

            ResultSummary = result.Message;
            DetailText = result.Detail;
            StatusText = result.Message;

            if (result.First is not null && result.Last is not null)
            {
                var dx = result.Last.InputX - result.First.InputX;
                var dy = result.Last.InputY - result.First.InputY;
                DetailText += $"\n首尾 ΔX={dx:+0.###;-0.###}μm，ΔY={dy:+0.###;-0.###}μm（调 θZ 时用这个）";
            }

            return result;
        }
        catch (Exception ex)
        {
            StatusText = $"运行异常：{ex.GetType().Name} - {ex.Message}";
            DetailText = StatusText;
            return new InitialSpotResult(false, StatusText, null, null, StatusText);
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    public void CancelRun() => _cts?.Cancel();

    // ---------------- 内部 ----------------

    private void RestoreLastResult()
    {
        var last = InitialSpotHub.LastResult;
        if (last is null)
            return;

        if (last.First is not null)
            Results.Add(last.First);
        if (last.Last is not null)
            Results.Add(last.Last);

        ResultSummary = $"上次记录：{last.Message}";
        DetailText = last.Detail;
    }

    /// <summary>没软限位时算不出行程中点：自动切成「回初始光位置」（位置存在的话）。</summary>
    private static void AutoPickStageMode(InitialSpotProfile p)
    {
        if (p.StageCenterMode != 0)
            return;

        static bool HasLimit(string? name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return false;

            var axis = BeamSpotRunner.FindAxis(name);
            return axis?.Limit.Enabled == true && Math.Abs(axis.Limit.Max - axis.Limit.Min) > 1e-6;
        }

        if (HasLimit(p.StageAxis1) && HasLimit(p.StageAxis2))
            return;

        if (CouplingHub.Find(p.StartPositionName) is not null)
            p.StageCenterMode = 1;
    }

    private static void EnsureAxes(InitialSpotProfile p)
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

        if (string.IsNullOrWhiteSpace(p.InputXAxis))
            p.InputXAxis = First("输入X");
        if (string.IsNullOrWhiteSpace(p.InputYAxis))
            p.InputYAxis = First("输入Y");
        if (string.IsNullOrWhiteSpace(p.InputThetaZAxis))
            p.InputThetaZAxis = First("输入θZ", "输入θz");
        if (string.IsNullOrWhiteSpace(p.StageAxis1))
            p.StageAxis1 = First("输出Y", "输出y");
        if (string.IsNullOrWhiteSpace(p.StageAxis2))
            p.StageAxis2 = First("输出Z");
        if (string.IsNullOrWhiteSpace(p.StageAxis3))
            p.StageAxis3 = First("输出X");

        var positions = CouplingHub.Positions;
        if (positions.Count > 0 && CouplingHub.Find(p.StartPositionName) is null)
            p.StartPositionName = (positions.FirstOrDefault(x => x.Name.Contains("光斑")) ?? positions[0]).Name;
    }
}
