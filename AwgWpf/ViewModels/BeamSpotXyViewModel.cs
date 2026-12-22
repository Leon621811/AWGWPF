using System.Collections.ObjectModel;
using AwgWpf.Beam;
using AwgWpf.Coupling;
using AwgWpf.Motion;

namespace AwgWpf.ViewModels;

public sealed class BeamSpotXyRow : ObservableObject
{
    public BeamSpotXyRow(BeamSpotXyProfile profile) => Model = profile;

    public BeamSpotXyProfile Model { get; }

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

/// <summary>XY 轴找最小光斑方案与运行窗口的 ViewModel。</summary>
public sealed class BeamSpotXyViewModel : ObservableObject
{
    private BeamSpotXyRow? _selected;
    private string _statusText = "";
    private string _resultText = "";
    private string _liveText = "—";
    private bool _isBusy;
    private bool _isDirty;
    private CancellationTokenSource? _cts;
    private bool _liveBusy;

    public BeamSpotXyViewModel()
    {
        foreach (var profile in BeamSpotXyHub.Profiles)
            Profiles.Add(new BeamSpotXyRow(profile));

        Selected = Profiles.FirstOrDefault();
        StatusText = Profiles.Count == 0
            ? "还没有 XY 找光斑方案：点「新增」，配置 X/Y 轴、范围和步距后即可试运行。"
            : $"已载入 {Profiles.Count} 个方案（{BeamSpotXyHub.ConfigPath}）";
        ResultText = BeamSpotXyResultHub.Last?.Message ?? "尚未运行 XY 找最小光斑。";
    }

    public ObservableCollection<BeamSpotXyRow> Profiles { get; } = new();
    public string ConfigPath => BeamSpotXyHub.ConfigPath;
    public string LogPath => BeamSpotXyLog.Path;

    public BeamSpotXyRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value))
                return;
            OnPropertyChanged(null);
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
        set => SetProperty(ref _resultText, value);
    }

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

    public IReadOnlyList<string> AxisOptions => MotionHub.Axes
        .Where(a => a.Enabled)
        .Select(a => a.DisplayName)
        .ToList();

    public IReadOnlyList<string> MetricOptions => BeamSpotXyMetrics.All;

    public string SelectedName
    {
        get => _selected?.Model.Name ?? "";
        set
        {
            if (_selected is null || _selected.Model.Name == (value ?? ""))
                return;
            _selected.Model.Name = value ?? "";
            _selected.Refresh();
            MarkEdited(nameof(SelectedName));
        }
    }

    public bool SelectedEnabled
    {
        get => _selected?.Model.Enabled ?? false;
        set
        {
            if (_selected is null || _selected.Model.Enabled == value)
                return;
            _selected.Model.Enabled = value;
            _selected.Refresh();
            MarkEdited(nameof(SelectedEnabled));
        }
    }

    public string SelectedNote
    {
        get => _selected?.Model.Note ?? "";
        set
        {
            if (_selected is null || _selected.Model.Note == (value ?? ""))
                return;
            _selected.Model.Note = value ?? "";
            _selected.Refresh();
            MarkEdited(nameof(SelectedNote));
        }
    }

    public string SelectedXAxis
    {
        get => _selected?.Model.XAxisName ?? "";
        set
        {
            if (_selected is null || _selected.Model.XAxisName == (value ?? ""))
                return;
            _selected.Model.XAxisName = value ?? "";
            _selected.Refresh();
            MarkEdited(nameof(SelectedXAxis));
        }
    }

    public string SelectedYAxis
    {
        get => _selected?.Model.YAxisName ?? "";
        set
        {
            if (_selected is null || _selected.Model.YAxisName == (value ?? ""))
                return;
            _selected.Model.YAxisName = value ?? "";
            _selected.Refresh();
            MarkEdited(nameof(SelectedYAxis));
        }
    }

    public double XRange { get => _selected?.Model.XRange ?? 0; set => SetDouble(value, p => p.XRange = value, () => XRange); }
    public double XStep { get => _selected?.Model.XStep ?? 0; set => SetDouble(value, p => p.XStep = value, () => XStep); }
    public double XSpeedPps { get => _selected?.Model.XSpeedPps ?? 0; set => SetDouble(value, p => p.XSpeedPps = value, () => XSpeedPps); }
    public double YRange { get => _selected?.Model.YRange ?? 0; set => SetDouble(value, p => p.YRange = value, () => YRange); }
    public double YStep { get => _selected?.Model.YStep ?? 0; set => SetDouble(value, p => p.YStep = value, () => YStep); }
    public double YSpeedPps { get => _selected?.Model.YSpeedPps ?? 0; set => SetDouble(value, p => p.YSpeedPps = value, () => YSpeedPps); }
    public double Tolerance { get => _selected?.Model.Tolerance ?? 0; set => SetDouble(value, p => p.Tolerance = value, () => Tolerance); }
    public double MinFitPercent { get => _selected?.Model.MinFitPercent ?? 0; set => SetDouble(value, p => p.MinFitPercent = value, () => MinFitPercent); }
    public double StopAtOrBelowUm { get => _selected?.Model.StopAtOrBelowUm ?? 0; set => SetDouble(value, p => p.StopAtOrBelowUm = value, () => StopAtOrBelowUm); }
    public double TimeoutSeconds { get => _selected?.Model.TimeoutSeconds ?? 0; set => SetDouble(value, p => p.TimeoutSeconds = value, () => TimeoutSeconds); }

    public int SettleMs { get => _selected?.Model.SettleMs ?? 0; set => SetInt(value, p => p.SettleMs = value, () => SettleMs); }
    public int Frames { get => _selected?.Model.Frames ?? 0; set => SetInt(value, p => p.Frames = value, () => Frames); }
    public int Rounds { get => _selected?.Model.Rounds ?? 0; set => SetInt(value, p => p.Rounds = value, () => Rounds); }
    public int EdgeExtendRounds { get => _selected?.Model.EdgeExtendRounds ?? 0; set => SetInt(value, p => p.EdgeExtendRounds = value, () => EdgeExtendRounds); }

    public bool RestoreStart
    {
        get => _selected?.Model.RestoreStart ?? false;
        set
        {
            if (_selected is null || _selected.Model.RestoreStart == value)
                return;
            _selected.Model.RestoreStart = value;
            _selected.Refresh();
            MarkEdited(nameof(RestoreStart));
        }
    }

    public string SelectedMetricText
    {
        get => _selected?.Model.MetricText ?? BeamSpotXyMetrics.MeanText;
        set
        {
            if (_selected is null)
                return;
            var metric = BeamSpotXyMetrics.Parse(value);
            if (_selected.Model.Metric == metric)
                return;
            _selected.Model.Metric = metric;
            _selected.Refresh();
            MarkEdited(nameof(SelectedMetricText));
        }
    }

    public BeamSpotXyRow AddProfile(string? name = null)
    {
        var profile = BeamSpotXyProfile.CreateDefault(Profiles.Count + 1);
        profile.Name = UniqueName(string.IsNullOrWhiteSpace(name) ? profile.Name : name!);

        var xAxis = FindDefaultAxis('X', "输入X");
        var yAxis = FindDefaultAxis('Y', "输入Y");
        if (xAxis is not null)
        {
            profile.XAxisName = xAxis.DisplayName;
            if (xAxis.ModelFactor > 0)
                profile.XSpeedPps = Math.Clamp(xAxis.ModelFactor * 1000, 500, 200000);
        }
        if (yAxis is not null)
        {
            profile.YAxisName = yAxis.DisplayName;
            if (yAxis.ModelFactor > 0)
                profile.YSpeedPps = Math.Clamp(yAxis.ModelFactor * 1000, 500, 200000);
        }

        var row = new BeamSpotXyRow(profile);
        Profiles.Add(row);
        Selected = row;
        MarkDirty($"已新增「{profile.Name}」，确认 X/Y 轴、范围和步距后保存");
        return row;
    }

    public void DuplicateSelected()
    {
        if (_selected is null)
            return;
        var clone = _selected.Model.Clone();
        clone.Name = UniqueName($"{clone.Name}-副本");
        var row = new BeamSpotXyRow(clone);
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
            BeamSpotXyHub.Update(Profiles.Select(p => p.Model));
            IsDirty = false;
            foreach (var row in Profiles)
                row.Refresh();
            StatusText = $"已保存 {Profiles.Count} 个 XY 找光斑方案到 {BeamSpotXyHub.ConfigPath}";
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
            error = "至少要有一个 XY 找最小光斑方案";
            return false;
        }

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in Profiles)
        {
            var p = row.Model;
            var name = string.IsNullOrWhiteSpace(p.Name) ? "（未命名）" : p.Name.Trim();
            if (string.IsNullOrWhiteSpace(p.Name))
            {
                error = "有方案没填名称";
                return false;
            }
            if (!names.Add(name))
            {
                error = $"方案名「{name}」重复了";
                return false;
            }
            if (!ValidateProfile(p, out var one))
            {
                error = $"方案「{name}」：{one}";
                return false;
            }
        }
        return true;
    }

    public static bool ValidateProfile(BeamSpotXyProfile p, out string error)
    {
        error = "";
        if (string.IsNullOrWhiteSpace(p.XAxisName) || string.IsNullOrWhiteSpace(p.YAxisName))
        {
            error = "必须同时选择 X 轴和 Y 轴";
            return false;
        }
        if (string.Equals(p.XAxisName.Trim(), p.YAxisName.Trim(), StringComparison.OrdinalIgnoreCase))
        {
            error = "X 轴和 Y 轴不能是同一根轴";
            return false;
        }
        if (BeamSpotRunner.FindAxis(p.XAxisName) is null)
        {
            error = $"X 轴「{p.XAxisName}」不在 Motor.ini 中";
            return false;
        }
        if (BeamSpotRunner.FindAxis(p.YAxisName) is null)
        {
            error = $"Y 轴「{p.YAxisName}」不在 Motor.ini 中";
            return false;
        }
        if (p.XRange <= 0 || p.XStep <= 0 || p.XSpeedPps <= 0)
        {
            error = "X 范围、步距、速度都必须大于 0";
            return false;
        }
        if (p.YRange <= 0 || p.YStep <= 0 || p.YSpeedPps <= 0)
        {
            error = "Y 范围、步距、速度都必须大于 0";
            return false;
        }
        if (p.XStepCount > BeamSpotXyProfile.MaxAllowedPointsPerAxis)
        {
            error = $"X 轴要扫 {p.XStepCount} 点，超过上限 {BeamSpotXyProfile.MaxAllowedPointsPerAxis}";
            return false;
        }
        if (p.YStepCount > BeamSpotXyProfile.MaxAllowedPointsPerAxis)
        {
            error = $"Y 轴要扫 {p.YStepCount} 点，超过上限 {BeamSpotXyProfile.MaxAllowedPointsPerAxis}";
            return false;
        }
        if (p.Rounds is < 1 or > 6)
        {
            error = "轮数必须在 1~6 之间";
            return false;
        }
        if (p.Frames is < 1 or > 15)
        {
            error = "每点取帧数必须在 1~15 之间";
            return false;
        }
        if (p.EdgeExtendRounds is < 0 or > 3)
        {
            error = "边缘扩展次数必须在 0~3 之间";
            return false;
        }
        if (p.SettleMs is < 0 or > 3000)
        {
            error = "每点停留时间必须在 0~3000ms 之间";
            return false;
        }
        if (p.Tolerance < 0 || p.MinFitPercent is < 0 or > 100 || p.StopAtOrBelowUm < 0 || p.TimeoutSeconds < 30)
        {
            error = "收敛/拟合度/阈值/超时参数超出合法范围";
            return false;
        }
        return true;
    }

    public async Task TestAsync()
    {
        if (_selected is null || IsBusy)
            return;
        if (!ValidateProfile(_selected.Model, out var error))
        {
            StatusText = error;
            return;
        }

        var profile = _selected.Model.Clone();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        IsBusy = true;
        StatusText = $"开始 XY 找最小光斑：{profile.Name}…";
        try
        {
            var progress = new Progress<string>(message => StatusText = message);
            var result = await BeamSpotXyRunner.RunAsync(profile, progress, _cts.Token).ConfigureAwait(true);
            ResultText = result.Message;
            StatusText = result.Ok ? "XY 找最小光斑完成" : result.Message;
        }
        catch (Exception ex)
        {
            ResultText = $"运行异常：{ex.GetType().Name} - {ex.Message}";
            StatusText = ResultText;
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    public void CancelTest()
    {
        try
        {
            _cts?.Cancel();
        }
        catch
        {
            // 忽略
        }
        _ = MotionStopCoordinator.StopAllImmediateAsync(emergency: false);
    }

    /// 刷新LiveAsync。
    public async Task RefreshLiveAsync()
    {
        if (_liveBusy || IsBusy)
            return;
        var service = BeamProfilerHub.Service;
        if (!service.IsConnected)
        {
            LiveText = "—（光斑仪未连接）";
            return;
        }

        _liveBusy = true;
        try
        {
            var slit = Math.Max(1, BeamProfilerHub.Settings.SlitWidthMicrons);
            var frame = await service.AcquireAsync(CancellationToken.None).ConfigureAwait(true);
            var px = frame?.FindProfile(slit, 0);
            var py = frame?.FindProfile(slit, 1);
            if (frame is not { Valid: true } || px is null || !px.HasData || py is null || !py.HasData)
            {
                LiveText = "—（读不到光斑）";
                return;
            }

            var dx = px.Calculation.GaussianFitDiameter;
            var dy = py.Calculation.GaussianFitDiameter;
            var fx = NormalizeFit(px.Calculation.GaussianFitPercentage);
            var fy = NormalizeFit(py.Calculation.GaussianFitPercentage);
            LiveText = $"高斯直径 X={dx:0.##} μm，Y={dy:0.##} μm，均值={(dx + dy) / 2:0.##} μm｜拟合 {fx:0.#}% / {fy:0.#}%";
        }
        catch
        {
            LiveText = "—（读取失败）";
        }
        finally
        {
            _liveBusy = false;
        }
    }

    public void NotifyEdited(string message)
    {
        MarkDirty(message);
    }

    private void SetDouble(double value, Action<BeamSpotXyProfile> set, Func<double> get, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (_selected is null || Math.Abs(get() - value) < 1e-9)
            return;
        set(_selected.Model);
        _selected.Refresh();
        MarkEdited(property);
    }

    private void SetInt(int value, Action<BeamSpotXyProfile> set, Func<int> get, [System.Runtime.CompilerServices.CallerMemberName] string? property = null)
    {
        if (_selected is null || get() == value)
            return;
        set(_selected.Model);
        _selected.Refresh();
        MarkEdited(property);
    }

    private void MarkEdited(string? property = null)
    {
        _isDirty = true;
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(Summary));
        if (!string.IsNullOrEmpty(property))
            OnPropertyChanged(property);
    }

    private void MarkDirty(string? message = null)
    {
        MarkEdited();
        if (!string.IsNullOrWhiteSpace(message))
            StatusText = message;
    }

    private string UniqueName(string baseName)
    {
        var name = baseName.Trim();
        if (Profiles.All(p => !string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)))
            return name;
        for (var i = 2; i < 1000; i++)
        {
            var candidate = $"{name}{i}";
            if (Profiles.All(p => !string.Equals(p.Name, candidate, StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }
        return $"{name}-{Guid.NewGuid():N}";
    }

    private static Motor.AxisConfig? FindDefaultAxis(char axisName, string fallback)
    {
        return MotionHub.Axes.FirstOrDefault(a =>
                   a.Enabled
                   && !a.DisplayName.Contains('θ')
                   && a.DisplayName.Contains(axisName, StringComparison.OrdinalIgnoreCase))
               ?? MotionHub.Axes.FirstOrDefault(a =>
                   string.Equals(a.DisplayName, fallback, StringComparison.OrdinalIgnoreCase));
    }

    private static double NormalizeFit(double raw)
        => double.IsFinite(raw) && raw > 0 ? (raw <= 1.0 ? raw * 100 : raw) : 0;
}
