using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using AwgWpf.Motion;
using AwgWpf.Motor;

namespace AwgWpf.ViewModels;

/// <summary>
/// 马达设置 → 「调试」页：只用来看/试不同速度模式的效果，**不参与实际耦合、不写任何配置**。
/// 每试一次都写 Logs\MotionDebug.log，方便现场对比“同一距离不同速度”的耗时与波形手感。
/// </summary>
public sealed class MotionDebugViewModel : ObservableObject
{
    private string _axisText = "";
    private string _modeText = "常速（不加减速）";
    private string _speedText = "20000";
    private string _startText = "2000";
    private string _accelText = "50000";
    private string _decelText = "50000";
    private string _sCurveText = "0.05";
    private string _moveKindText = "相对距离";
    private string _targetText = "1000";
    private string _positionText = "—";
    private string _rateText = "—";
    private string _profileText = "—";
    private string _statusText = "选择轴 → 选模式/速度 → 填距离或目标 → 点「执行测试」";
    private bool _busy;

    public MotionDebugViewModel()
    {
        var first = MotionHub.Axes.OrderBy(a => a.Channel).FirstOrDefault();
        if (first is not null)
            AxisText = Describe(first);
    }

    public IReadOnlyList<string> AxisOptions
        => MotionHub.Axes.OrderBy(a => a.Channel).Select(Describe).ToArray();

    public IReadOnlyList<string> ModeOptions { get; } = new[]
    {
        "常速（不加减速）",
        "梯形（加/减速）",
        "S 曲线（柔性启停）"
    };

    public IReadOnlyList<string> MoveKindOptions { get; } = new[] { "相对距离", "绝对定位" };

    public string AxisText
    {
        get => _axisText;
        set
        {
            if (SetProperty(ref _axisText, value ?? ""))
            {
                OnPropertyChanged(nameof(SelectedAxis));
                OnPropertyChanged(nameof(AxisConfigText));
            }
        }
    }

    public AxisConfig? SelectedAxis
        => MotionHub.Axes.FirstOrDefault(a => Describe(a) == _axisText)
           ?? MotionHub.Axes.FirstOrDefault(a => _axisText.EndsWith(a.DisplayName, StringComparison.Ordinal));

    /// <summary>该轴 Motor.ini 里的 5 组速度（参考用）。</summary>
    public string AxisConfigText
    {
        get
        {
            var axis = SelectedAxis;
            if (axis is null)
                return "（没有可选轴，请检查 Motor.ini）";

            var speeds = axis.Speeds;
            return $"Motor.ini 默认：点动 {speeds.StepHigh:0}/{speeds.StepLow:0}｜" +
                   $"定点 {speeds.MoveHigh:0}/{speeds.MoveLow:0}｜回零 {speeds.HomeHigh:0}/{speeds.HomeLow:0}｜" +
                   $"扫光 {speeds.ScanHigh:0}/{speeds.ScanLow:0}｜爬山 {speeds.ClimbHigh:0}/{speeds.ClimbLow:0}（pps）";
        }
    }

    public string ModeText
    {
        get => _modeText;
        set
        {
            if (!SetProperty(ref _modeText, string.IsNullOrWhiteSpace(value) ? "常速（不加减速）" : value))
                return;

            OnPropertyChanged(nameof(IsProfileMode));
            OnPropertyChanged(nameof(IsSCurve));
        }
    }

    /// 是否ProfileMode。
    public bool IsProfileMode => MotionProfile.ParseMode(_modeText) != MotionSpeedMode.ConstSpeed;

    /// 是否SCurve。
    public bool IsSCurve => MotionProfile.ParseMode(_modeText) == MotionSpeedMode.SCurve;

    public string SpeedText
    {
        get => _speedText;
        set => SetProperty(ref _speedText, value ?? "");
    }

    public string StartText
    {
        get => _startText;
        set => SetProperty(ref _startText, value ?? "");
    }

    public string AccelText
    {
        get => _accelText;
        set => SetProperty(ref _accelText, value ?? "");
    }

    public string DecelText
    {
        get => _decelText;
        set => SetProperty(ref _decelText, value ?? "");
    }

    public string SCurveText
    {
        get => _sCurveText;
        set => SetProperty(ref _sCurveText, value ?? "");
    }

    public string MoveKindText
    {
        get => _moveKindText;
        set
        {
            if (SetProperty(ref _moveKindText, value == "绝对定位" ? "绝对定位" : "相对距离"))
                OnPropertyChanged(nameof(TargetLabel));
        }
    }

    /// 是否Absolute。
    public bool IsAbsolute => _moveKindText == "绝对定位";

    public string TargetLabel => IsAbsolute ? "目标位置" : "相对距离(正负=方向)";

    public string TargetText
    {
        get => _targetText;
        set => SetProperty(ref _targetText, value ?? "");
    }

    /// <summary>当前位置（读回）。</summary>
    public string PositionText
    {
        get => _positionText;
        private set => SetProperty(ref _positionText, value);
    }

    /// <summary>当前实际速度 get_rate。</summary>
    public string RateText
    {
        get => _rateText;
        private set => SetProperty(ref _rateText, value);
    }

    /// <summary>卡里当前的速度参数（常速 + 梯形四参数）。</summary>
    public string ProfileText
    {
        get => _profileText;
        private set => SetProperty(ref _profileText, value);
    }

    public string StatusText
    {
        get => _statusText;
        private set => SetProperty(ref _statusText, value);
    }

    public bool IsBusy
    {
        get => _busy;
        private set => SetProperty(ref _busy, value);
    }

    /// <summary>读一次当前位置 / 实际速度 / 卡内速度参数。</summary>
    public async Task RefreshAsync()
    {
        var axis = SelectedAxis;
        if (axis is null)
        {
            StatusText = "请先选择轴";
            return;
        }

        var (ok, position) = await MotionHub.Service.ReadPositionAsync(axis.Key);
        PositionText = ok ? $"{position:0.###} {axis.UnitText}" : "读取失败（卡未就绪？）";

        var state = await MotionHub.Service.ReadSpeedStateAsync(axis.Key);
        RateText = state.Ok ? $"{state.Rate:0} pps" : "—";
        ProfileText = state.Describe();
        StatusText = state.Ok
            ? $"已读取「{axis.DisplayName}」当前状态"
            : $"读取失败：{state.Error}";
    }

    /// <summary>执行一次测试运动（不写配置，只动这一次 + 记日志）。</summary>
    public async Task ExecuteAsync()
    {
        var axis = SelectedAxis;
        if (axis is null)
        {
            StatusText = "请先选择轴";
            return;
        }

        if (!TryReadNumbers(out var mode, out var speed, out var start, out var accel, out var decel, out var sSec, out var target))
            return;

        var profile = mode == MotionSpeedMode.ConstSpeed
            ? null
            : new MotionProfile(mode, speed, start, accel, decel, sSec);

        var watch = Stopwatch.StartNew();
        MotionDebugLog.Write($"=== 测试 {axis.DisplayName}(#{axis.Channel}) " +
                             $"{(IsAbsolute ? "绝对定位" : "相对距离")} 目标={target:0.###}{axis.UnitText}；" +
                             $"{(profile is null ? $"常速 {speed:0} pps" : profile.Describe())} ===");

        IsBusy = true;
        StatusText = "执行中…";
        try
        {
            // 调试也走完整前置检查（报警/运动中/软限位/逻辑限位），限位已触发时直接拒绝，
            // 顺便能用来验证限位接线是否正常。
            var result = IsAbsolute
                ? await MotionHub.Service.MoveToAsync(axis.Key, target, Math.Max(speed, 1000),
                    CancellationToken.None, blockOnLimit: true, profile: profile)
                : await MotionHub.Service.MoveRelativeAsync(axis.Key, target, Math.Max(speed, 1000),
                    CancellationToken.None, blockOnLimit: true, invertDirection: true, profile: profile);

            if (!result.Success)
            {
                MotionDebugLog.Write($"下发失败（{watch.ElapsedMilliseconds} ms）：{result.Message}");
                StatusText = $"下发失败：{result.Message}";
                return;
            }

            var stopped = await WaitStoppedAsync(axis.Key, TimeSpan.FromSeconds(60));
            var elapsed = watch.ElapsedMilliseconds;
            MotionDebugLog.Write($"完成（{elapsed} ms，停稳={stopped}）：{result.Message}");
            StatusText = $"完成：{result.Message}｜耗时 {elapsed:0} ms{(stopped ? "" : "（等待停稳超时）")}";
        }
        catch (Exception ex)
        {
            MotionDebugLog.Write($"异常：{ex.GetType().Name} - {ex.Message}");
            StatusText = $"异常：{ex.GetType().Name} - {ex.Message}";
        }
        finally
        {
            IsBusy = false;
            await RefreshAsync();
        }
    }

    /// <summary>缓停当前轴（急停请用主界面「软件急停」）。</summary>
    public async Task StopAsync()
    {
        var axis = SelectedAxis;
        if (axis is null)
            return;

        try
        {
            var result = await MotionHub.Service.StopAsync(axis.Key, emergency: false);
            MotionDebugLog.Write($"停止 {axis.DisplayName}：{result.Message}");
            StatusText = result.Message;
        }
        catch (Exception ex)
        {
            StatusText = $"停止异常：{ex.Message}";
        }
        finally
        {
            await RefreshAsync();
        }
    }

    private bool TryReadNumbers(out MotionSpeedMode mode, out double speed, out double start,
        out double accel, out double decel, out double sSec, out double target)
    {
        mode = MotionProfile.ParseMode(_modeText);
        speed = start = accel = decel = sSec = target = 0;

        if (!TryParse(_speedText, out speed) || speed <= 0)
        {
            StatusText = "最高速度必须是大于 0 的数字（pps）";
            return false;
        }

        if (!TryParse(_startText, out start) || start < 0 || start > speed)
        {
            StatusText = "起始速度需在 0 ~ 最高速度之间";
            return false;
        }

        if (mode != MotionSpeedMode.ConstSpeed)
        {
            if (!TryParse(_accelText, out accel) || accel <= 0 || !TryParse(_decelText, out decel) || decel <= 0)
            {
                StatusText = "梯形/S 曲线的加速度、减速度必须大于 0（pps/s）";
                return false;
            }

            if (!TryParse(_sCurveText, out sSec) || sSec < 0)
            {
                StatusText = "S 段时长必须 ≥ 0 秒";
                return false;
            }
        }

        if (!TryParse(_targetText, out target) || Math.Abs(target) < 1e-9)
        {
            StatusText = IsAbsolute ? "目标位置必须是数字" : "相对距离必须是非 0 数字";
            return false;
        }

        return true;
    }

    private async Task<bool> WaitStoppedAsync(string axisKey, TimeSpan timeout)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < timeout)
        {
            var moving = await Task.Run(() => MotionHub.Service.IsMovingAsync(axisKey));
            if (moving is null)
                return true;
            if (!moving.Value)
                return true;

            await Task.Delay(100);
        }

        return false;
    }

    private static string Describe(AxisConfig axis)
        => $"#{axis.Channel}  {axis.DisplayName}";

    private static bool TryParse(string? text, out double value)
        => double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out value)
           || double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}

/// <summary>调试页日志（Logs\MotionDebug.log）。</summary>
public static class MotionDebugLog
{
    private static readonly AwgWpf.Infrastructure.Logging.ILog Log = AwgWpf.Infrastructure.Logging.Log.For("MotionDebug");

    public static string Path => System.IO.Path.Combine(AppContext.BaseDirectory, "Logs", "MotionDebug.log");

    public static void Write(string message) => Log.Info(message);
}
