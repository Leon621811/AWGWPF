using System.Collections.ObjectModel;
using AwgWpf.Coupling;
using AwgWpf.Motion;

namespace AwgWpf.ViewModels;

/// <summary>找光斑方案列表里的一行。</summary>
public sealed class BeamSpotFindRow : ObservableObject
{
    public BeamSpotFindRow(BeamSpotFindProfile profile) => Model = profile;

    public BeamSpotFindProfile Model { get; }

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

    public string Summary => Model.Describe();

    public string Tooltip => Model.Tooltip;

    /// 刷新列表/状态。
    public void Refresh()
    {
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(Tooltip));
    }
}

/// <summary>
/// 「多通道找最小光斑」窗口的 ViewModel：
/// 首/尾/首尾 × 输入/输出/双端 × 判据（功率/宽度/峰值），每端配 X/Y 扫描轴，
/// 扫完居中 + 再扫确认，参考通道保存耦合位置，首尾用 θZ 对齐。
/// </summary>
public sealed class BeamSpotFindViewModel : ObservableObject
{
    private BeamSpotFindRow? _selected;
    private string _statusText = "";
    private string _conclusionText = "还没有结果";
    private string _summaryText = "";
    private bool _isBusy;
    private bool _isDirty;
    private CancellationTokenSource? _cts;

    public BeamSpotFindViewModel()
    {
        foreach (var p in BeamSpotFindHub.Profiles)
            Profiles.Add(new BeamSpotFindRow(p));

        if (Profiles.Count == 0)
            Profiles.Add(new BeamSpotFindRow(BeamSpotFindProfile.CreateDefault(1)));

        foreach (var row in Profiles)
            EnsureAxes(row.Model);

        Selected = Profiles[0];
        StatusText = $"已载入 {Profiles.Count} 个方案（{BeamSpotFindHub.ConfigPath}）";
    }

    public ObservableCollection<BeamSpotFindRow> Profiles { get; } = new();

    /// 结果项集合（绑定到界面列表）。
    public ObservableCollection<ChannelFindResult> Results { get; } = new();

    /// <summary>θZ 扫角过程（每角度一行）。</summary>
    public ObservableCollection<ThetaSweepPoint> ThetaSweepPoints { get; } = new();

    public string ConfigPath => BeamSpotFindHub.ConfigPath;

    public BeamSpotFindRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value))
                return;

            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(ChannelText));
            OnPropertyChanged(nameof(SideText));
            OnPropertyChanged(nameof(MetricText));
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

    public string ConclusionText
    {
        get => _conclusionText;
        private set => SetProperty(ref _conclusionText, value);
    }

    public string ResultSummary
    {
        get => _summaryText;
        private set => SetProperty(ref _summaryText, value);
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

    // ---------------- 下拉 ----------------

    public IReadOnlyList<string> ChannelOptions => SpotFindTexts.ChannelOptions;

    public IReadOnlyList<string> SideOptions => SpotFindTexts.SideOptions;

    public IReadOnlyList<string> MetricOptions => SpotFindMetrics.All;

    // ---------------- 首/尾通道最好位置 ----------------

    public string BestFirstSummary
    {
        get
        {
            var first = _selected?.Model.FirstChannel ?? 0;
            var record = SpotBestPositionHub.Get(first);
            return record is null ? $"CH{first}：还没有保存最好位置" : $"{record.Summary}（{record.Time:MM-dd HH:mm}）";
        }
    }

    public string BestLastSummary
    {
        get
        {
            var last = _selected?.Model.LastChannel ?? 0;
            var record = SpotBestPositionHub.Get(last);
            return record is null ? $"CH{last}：还没有保存最好位置" : $"{record.Summary}（{record.Time:MM-dd HH:mm}）";
        }
    }

    /// <summary>回到首/尾通道最好位置。which: 0=首通道, 1=尾通道。</summary>
    public async Task<string> MoveToBestAsync(int which)
    {
        if (_selected is null)
            return "没有选中方案";

        var channel = which == 0 ? _selected.Model.FirstChannel : _selected.Model.LastChannel;
        var record = SpotBestPositionHub.Get(channel);
        if (record is null)
            return $"CH{channel} 还没有保存过最好位置（先跑一次找光斑，或勾上「保存最好位置」）";

        StatusText = $"正在回到 CH{channel} 最好位置…";
        var progress = new Progress<string>(text => StatusText = text);
        var (ok, message) = await SpotBestPositionMover.MoveToAsync(record, progress, CancellationToken.None)
            .ConfigureAwait(true);

        OnPropertyChanged(nameof(BestFirstSummary));
        OnPropertyChanged(nameof(BestLastSummary));
        StatusText = message;
        return ok ? message : message;
    }

    /// 刷新BestPositions。
    public void RefreshBestPositions()
    {
        OnPropertyChanged(nameof(BestFirstSummary));
        OnPropertyChanged(nameof(BestLastSummary));
    }

    public IReadOnlyList<string> FitScaleOptions { get; } = new[] { "自动", "×100（小数→%）", "就是百分比" };

    /// <summary>拟合度刻度（跟着方案走）。</summary>
    public IReadOnlyList<string> ScanAxisOptions { get; } = new[] { "先 X 后 Y", "只扫 X", "只扫 Y" };

    public string ScanAxisModeText
    {
        get => _selected?.Model.ScanAxisModeText ?? "先 X 后 Y";
        set
        {
            if (_selected is null)
                return;

            var mode = value switch
            {
                "只扫 X" => 1,
                "只扫 Y" => 2,
                _ => 0
            };

            if (_selected.Model.ScanAxisMode == mode)
                return;

            _selected.Model.ScanAxisMode = mode;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    public string FitScaleText
    {
        get => _selected?.Model.GaussFitScaleText ?? "自动";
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

            if (_selected.Model.GaussFitScale == scale)
                return;

            _selected.Model.GaussFitScale = scale;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    public IReadOnlyList<string> AxisOptions => MotionHub.Axes
        .Where(a => a.Enabled)
        .Select(a => a.DisplayName)
        .ToList();

    public IReadOnlyList<string> PositionOptions
        => CouplingHub.Positions.Select(p => p.Name).ToList();

    public string ChannelText
    {
        get => _selected?.Model.ChannelsText ?? "首尾都找";
        set
        {
            if (_selected is null)
                return;
            var channels = SpotFindTexts.ParseChannels(value);
            if (_selected.Model.Channels == channels)
                return;
            _selected.Model.Channels = channels;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    public string SideText
    {
        get => _selected?.Model.SidesText ?? "输入输出都找";
        set
        {
            if (_selected is null)
                return;
            var sides = SpotFindTexts.ParseSides(value);
            if (_selected.Model.Sides == sides)
                return;
            _selected.Model.Sides = sides;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    public string MetricText
    {
        get => _selected?.Model.MetricText ?? SpotFindMetrics.PowerText;
        set
        {
            if (_selected is null)
                return;
            var metric = SpotFindMetrics.Parse(value);
            if (_selected.Model.Metric == metric)
                return;
            _selected.Model.Metric = metric;
            OnPropertyChanged();
            NotifyEdited();
        }
    }

    // ---------------- 增删改 ----------------

    public BeamSpotFindRow AddProfile(string? name = null)
    {
        var profile = BeamSpotFindProfile.CreateDefault(Profiles.Count + 1);
        if (!string.IsNullOrWhiteSpace(name))
            profile.Name = name!;

        EnsureAxes(profile);

        var row = new BeamSpotFindRow(profile);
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
        var row = new BeamSpotFindRow(clone);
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
            BeamSpotFindHub.Update(Profiles.Select(p => p.Model));
            IsDirty = false;
            StatusText = $"已保存 {Profiles.Count} 个方案到 {BeamSpotFindHub.ConfigPath}";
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

            if (p.ScanStep <= 0 || p.FineStep <= 0)
            {
                error = $"方案「{name}」的扫描步距必须大于 0";
                return false;
            }

            if (p.ScanRange <= 0 || p.FineRange <= 0)
            {
                error = $"方案「{name}」的扫描范围必须大于 0";
                return false;
            }

            if (p.FineStep > p.ScanStep)
            {
                error = $"方案「{name}」的精扫步距应小于粗扫步距";
                return false;
            }

            if (p.SpeedPps <= 0)
            {
                error = $"方案「{name}」的扫描速度必须大于 0";
                return false;
            }

            // 轴存在性
            var axes = new List<(string Label, string Value)>();
            if (p.Sides is SpotFindSides.Input or SpotFindSides.Both)
            {
                axes.Add(("输入端X轴", p.InputXAxis));
                axes.Add(("输入端Y轴", p.InputYAxis));
            }

            if (p.Sides is SpotFindSides.Output or SpotFindSides.Both)
            {
                axes.Add(("输出端X轴", p.OutputXAxis));
                axes.Add(("输出端Y轴", p.OutputYAxis));
            }

            if (p.CenterAfterScan)
            {
                axes.Add(("居中轴1", p.CenterAxis1));
                axes.Add(("居中轴2", p.CenterAxis2));
            }

            if (string.IsNullOrWhiteSpace(p.ChannelAxisName))
                axes.Add(("通道轴", p.ChannelStepMicrons.ToString()));

            foreach (var (label, value) in axes)
            {
                if (BeamSpotRunner.FindAxis(value) is null)
                {
                    error = $"方案「{name}」的{label}「{value}」不在 Motor.ini 里";
                    return false;
                }
            }

            if (p.Channels == SpotFindChannels.Both && p.AlignChannels)
            {
                var theta = p.AlignSide == SpotFindSides.Output ? p.OutputThetaZAxis : p.InputThetaZAxis;
                if (BeamSpotRunner.FindAxis(theta) is null)
                {
                    error = $"方案「{name}」的对齐 θZ 轴「{theta}」不在 Motor.ini 里";
                    return false;
                }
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

    // ---------------- 执行 ----------------

    public async Task RunAsync()
    {
        if (_selected is null || IsBusy)
            return;

        if (!Validate(out var error))
        {
            StatusText = error;
            return;
        }

        var profile = _selected.Model;
        _cts = new CancellationTokenSource();
        IsBusy = true;
        Results.Clear();
        ConclusionText = "";
        StatusText = $"正在找最小光斑「{profile.Name}」…";

        var progress = new Progress<string>(t => StatusText = t);

        try
        {
            var result = await Task.Run(() => BeamSpotFindRunner.RunAsync(profile, progress, _cts.Token))
                .ConfigureAwait(true);

            foreach (var c in result.Channels)
                Results.Add(c);

            ResultSummary = result.Summary;
            StatusText = result.Message;

            if (result.Ok)
            {
                var lines = new List<string>();
                foreach (var c in result.Channels)
                    lines.Add($"{c.ChannelText}：{c.Detail}");

                if (result.AlignDeltaBefore is not null)
                    lines.Add($"首尾对齐：ΔX {result.AlignDeltaBefore:0.###}μm → {result.AlignDeltaAfter:0.###}μm" +
                              $"（θZ {result.ThetaZDeltaDeg:+0.####;-0.####}°）");

                ConclusionText = string.Join("\n", lines);
            }
            else
            {
                ConclusionText = result.Message;
            }
        }
        catch (Exception ex)
        {
            StatusText = $"运行异常：{ex.GetType().Name} - {ex.Message}";
            ConclusionText = StatusText;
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

    private static void EnsureAxes(BeamSpotFindProfile p)
    {
        // 只给空白字段填默认值（按系统配置名）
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
        if (string.IsNullOrWhiteSpace(p.OutputXAxis))
            p.OutputXAxis = First("输出X");
        if (string.IsNullOrWhiteSpace(p.OutputYAxis))
            p.OutputYAxis = First("输出Y", "输出y");
        if (string.IsNullOrWhiteSpace(p.OutputThetaZAxis))
            p.OutputThetaZAxis = First("输出θZ", "输出θz");
        if (string.IsNullOrWhiteSpace(p.CenterAxis1))
            p.CenterAxis1 = First("输出Y", "输出y");
        if (string.IsNullOrWhiteSpace(p.CenterAxis2))
            p.CenterAxis2 = First("输出Z");
        if (string.IsNullOrWhiteSpace(p.ChannelAxisName))
            p.ChannelAxisName = First("输出Y", "输出y");

        var positions = CouplingHub.Positions;
        if (positions.Count > 0 && CouplingHub.Find(p.CouplingPositionName) is null)
            p.CouplingPositionName = (positions.FirstOrDefault(x => x.Name.Contains("光斑")) ?? positions[0]).Name;
    }
}
