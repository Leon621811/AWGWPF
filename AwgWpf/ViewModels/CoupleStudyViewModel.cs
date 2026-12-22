using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using AwgWpf.Coupling;
using AwgWpf.Motion;

namespace AwgWpf.ViewModels;

/// <summary>采集方案列表里的一行。</summary>
public sealed class CoupleStudyRow : ObservableObject
{
    public CoupleStudyRow(CoupleStudyProfile profile) => Model = profile;

    public CoupleStudyProfile Model { get; }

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
/// 「耦合数据采集（调试研究）」窗口的 ViewModel：
/// 在输入 X/Y/θZ 不同坐标下采出光数据与发散角，导出 CSV 供自动耦合算法研究。
/// </summary>
public sealed class CoupleStudyViewModel : ObservableObject
{
    private CoupleStudyRow? _selected;
    private string _statusText = "";
    private string _summaryText = "";
    private bool _isBusy;
    private bool _isDirty;
    private CancellationTokenSource? _cts;

    public CoupleStudyViewModel()
    {
        foreach (var p in CoupleStudyHub.Profiles)
            Profiles.Add(new CoupleStudyRow(p));

        if (Profiles.Count == 0)
            Profiles.Add(new CoupleStudyRow(CoupleStudyProfile.CreateDefault(1)));

        foreach (var row in Profiles)
            EnsureAxes(row.Model);

        Selected = Profiles[0];
        StatusText = $"已载入 {Profiles.Count} 个方案（{CoupleStudyHub.ConfigPath}）";
    }

    public ObservableCollection<CoupleStudyRow> Profiles { get; } = new();

    /// 结果项集合（绑定到界面列表）。
    public ObservableCollection<CoupleStudyPoint> Results { get; } = new();

    public string ConfigPath => CoupleStudyHub.ConfigPath;

    public CoupleStudyRow? Selected
    {
        get => _selected;
        set
        {
            if (!SetProperty(ref _selected, value))
                return;

            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(Summary));
            OnPropertyChanged(nameof(ModeText));
            OnPropertyChanged(nameof(ScanAxisText));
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

    public IReadOnlyList<string> ModeOptions { get; } = new[] { "单点采集", "一维扫描", "二维网格（X×Y）" };

    public IReadOnlyList<string> ScanAxisOptions { get; } = new[] { "输入X", "输入Y", "输入θZ" };

    public IReadOnlyList<string> AxisOptions => MotionHub.Axes
        .Where(a => a.Enabled)
        .Select(a => a.DisplayName)
        .ToList();

    public IReadOnlyList<string> PositionOptions => CouplingHub.Positions.Select(p => p.Name).ToList();

    public string ModeText
    {
        get => _selected?.Model.ModeText ?? "单点采集";
        set
        {
            if (_selected is null)
                return;

            var mode = value switch
            {
                "一维扫描" => 1,
                "二维网格（X×Y）" => 2,
                _ => 0
            };

            if (_selected.Model.Mode == mode)
                return;

            _selected.Model.Mode = mode;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
            NotifyEdited();
        }
    }

    public string ScanAxisText
    {
        get => _selected?.Model.ScanAxisText ?? "输入X";
        set
        {
            if (_selected is null)
                return;

            var index = value switch
            {
                "输入Y" => 1,
                "输入θZ" => 2,
                _ => 0
            };

            if (_selected.Model.ScanAxis == index)
                return;

            _selected.Model.ScanAxis = index;
            OnPropertyChanged();
            OnPropertyChanged(nameof(Summary));
            NotifyEdited();
        }
    }

    // ---------------- 增删保存 ----------------

    public void AddProfile()
    {
        var profile = CoupleStudyProfile.CreateDefault(Profiles.Count + 1);
        EnsureAxes(profile);
        var row = new CoupleStudyRow(profile);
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
        var row = new CoupleStudyRow(clone);
        Profiles.Insert(Profiles.IndexOf(_selected) + 1, row);
        Selected = row;
        NotifyEdited();
    }

    public void RemoveSelected()
    {
        if (_selected is null)
            return;

        var row = _selected;
        Profiles.Remove(row);
        Selected = Profiles.FirstOrDefault();
        StatusText = $"已删除「{row.Name}」";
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
            CoupleStudyHub.Update(Profiles.Select(p => p.Model));
            IsDirty = false;
            StatusText = $"已保存 {Profiles.Count} 个方案到 {CoupleStudyHub.ConfigPath}";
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

        foreach (var row in Profiles)
        {
            var p = row.Model;
            var name = string.IsNullOrWhiteSpace(p.Name) ? "（未命名）" : p.Name.Trim();

            if (string.IsNullOrWhiteSpace(p.Name))
            {
                error = "有方案没填名称";
                return false;
            }

            if (p.Mode != 0 && (p.XStep <= 0 || p.YStep <= 0 || p.ThetaStep <= 0))
            {
                error = $"方案「{name}」的步距必须大于 0";
                return false;
            }

            foreach (var axis in new[] { p.InputXAxis, p.InputYAxis, p.ThetaZAxis })
            {
                if (string.IsNullOrWhiteSpace(axis))
                    continue;

                if (MotionHub.Axes.All(a =>
                        !string.Equals(a.DisplayName, axis, StringComparison.OrdinalIgnoreCase) &&
                        !string.Equals(a.Key, axis, StringComparison.OrdinalIgnoreCase)))
                {
                    error = $"方案「{name}」的轴「{axis}」不在系统里";
                    return false;
                }
            }

            if (p.MeasureDivergence && string.IsNullOrWhiteSpace(p.FarAxis))
            {
                error = $"方案「{name}」勾了采发散角，但没填远场轴";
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

    // ---------------- 执行 ----------------

    public async Task<CoupleStudyRunner.RunResult> RunAsync()
    {
        if (_selected is null || IsBusy)
            return new CoupleStudyRunner.RunResult(false, "没有选中方案或正在运行", Array.Empty<CoupleStudyPoint>(), "");

        if (!Validate(out var error))
        {
            StatusText = error;
            return new CoupleStudyRunner.RunResult(false, error, Array.Empty<CoupleStudyPoint>(), "");
        }

        var profile = _selected.Model;
        _cts = new CancellationTokenSource();
        IsBusy = true;
        Results.Clear();
        ResultSummary = "";
        StatusText = $"正在采集「{profile.Name}」…";

        var progress = new Progress<string>(t => StatusText = t);

        try
        {
            var result = await Task.Run(() => CoupleStudyRunner.RunAsync(profile, progress, _cts.Token))
                .ConfigureAwait(true);

            foreach (var point in result.Points)
                Results.Add(point);

            ResultSummary = result.Message + (result.CsvPath.Length > 0 ? $"\nCSV：{result.CsvPath}" : "");
            StatusText = result.Message;
            return result;
        }
        catch (Exception ex)
        {
            StatusText = $"运行异常：{ex.GetType().Name} - {ex.Message}";
            return new CoupleStudyRunner.RunResult(false, StatusText, Array.Empty<CoupleStudyPoint>(), "");
        }
        finally
        {
            IsBusy = false;
            _cts?.Dispose();
            _cts = null;
        }
    }

    public void CancelRun() => _cts?.Cancel();

    /// <summary>导出当前结果到 CSV（用户选路径）。返回说明。</summary>
    public string ExportCsv(string path)
    {
        if (Results.Count == 0)
            return "没有数据可导出（先采集一次）";

        try
        {
            var count = CoupleStudyCsv.Export(path, Results);
            StatusText = $"已导出 {count} 点到 {path}";
            return StatusText;
        }
        catch (Exception ex)
        {
            StatusText = $"导出失败：{ex.Message}";
            return StatusText;
        }
    }

    /// <summary>再来一次（保留当前参数）。</summary>
    public Task<CoupleStudyRunner.RunResult> RerunAsync() => RunAsync();

    private static void EnsureAxes(CoupleStudyProfile p)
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
        if (string.IsNullOrWhiteSpace(p.ThetaZAxis))
            p.ThetaZAxis = First("输入θZ", "输入θz");
        if (string.IsNullOrWhiteSpace(p.FarAxis))
            p.FarAxis = First("输出X");

        var positions = CouplingHub.Positions;
        if (positions.Count > 0 && CouplingHub.Find(p.CouplingPositionName) is null)
            p.CouplingPositionName = (positions.FirstOrDefault(x => x.Name.Contains("光斑")) ?? positions[0]).Name;
    }
}
