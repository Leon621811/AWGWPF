using System.Windows.Input;
using AwgWpf.Motion;
using AwgWpf.Motor;

namespace AwgWpf.ViewModels;

/// <summary>
/// 单个轴的控制模型：轴名、当前坐标、点动步距、速度、点动与回零命令。
/// 卡就绪时走真实运动服务（串行队列/单位换算/限位在服务层），否则为模拟模式。
/// </summary>
public sealed class AxisControlViewModel : ObservableObject
{
    private readonly Action<string> _statusSink;

    private double _position;
    private double _step;
    private int _speed;
    private AxisLimitState _limitState = AxisLimitState.Unknown;

    public AxisControlViewModel(string name, string unit, double position, double step, int speed,
        Action<string> statusSink)
    {
        Name = name;
        Unit = unit;
        _position = position;
        _step = step;
        _speed = speed;
        _statusSink = statusSink;

        MoveNegativeCommand = new RelayCommand(() => Jog(-1));
        MovePositiveCommand = new RelayCommand(() => Jog(+1));
        HomeCommand = new AsyncRelayCommand(HomeAsync);
    }

    /// 名称。
    public string Name { get; }

    /// 单位。
    public string Unit { get; }

    /// <summary>对应 Motor.ini 的轴段名（如 "Input X"）；为空则是界面占位轴。</summary>
    public string AxisKey { get; init; } = "";

    /// 是否Simulated。
    public bool IsSimulated => !MotionHub.Ready;

    public double Position
    {
        get => _position;
        set
        {
            if (SetProperty(ref _position, value))
                OnPropertyChanged(nameof(PositionText));
        }
    }

    /// Position 的显示文本。
    public string PositionText => _position.ToString("F3");

    /// <summary>点动步距（增量）。</summary>
    public double Step
    {
        get => _step;
        set => SetProperty(ref _step, value);
    }

    /// <summary>速度。</summary>
    public int Speed
    {
        get => _speed;
        set => SetProperty(ref _speed, value);
    }

    /// 「MoveNegative」命令。
    public ICommand MoveNegativeCommand { get; }

    /// 「MovePositive」命令。
    public ICommand MovePositiveCommand { get; }

    /// 「Home」命令。
    public ICommand HomeCommand { get; }

    /// <summary>当前硬件限位状态（主界面轮询刷新）。</summary>
    public AxisLimitState LimitState
    {
        get => _limitState;
        set
        {
            if (SetProperty(ref _limitState, value))
            {
                OnPropertyChanged(nameof(LimitText));
                OnPropertyChanged(nameof(LimitHint));
                OnPropertyChanged(nameof(HasLimit));
                OnPropertyChanged(nameof(PositiveLimitActive));
                OnPropertyChanged(nameof(NegativeLimitActive));
                OnPropertyChanged(nameof(PositiveJogHint));
                OnPropertyChanged(nameof(NegativeJogHint));
            }
        }
    }

    /// <summary>限位徽标文字；无限位时为空。</summary>
    public string LimitText => _limitState switch
    {
        AxisLimitState.Positive => "正限位",
        AxisLimitState.Negative => "负限位",
        AxisLimitState.Both => "正负限位异常",
        _ => ""
    };

    /// <summary>限位徽标提示（说明哪一侧触发、拦不拦、怎么排查）。</summary>
    public string LimitHint => _limitState switch
    {
        AxisLimitState.Positive => "正限位已触发：正向点动会被拒绝，可用 ◀ 负向点动脱离",
        AxisLimitState.Negative => "负限位已触发：负向点动会被拒绝，可用 ▶ 正向点动脱离",
        AxisLimitState.Both =>
            "正负限位同时有效（check_limit=2）：按原工程约定不拦截点动，方向保护由控制卡 EL 输入完成。" +
            "该状态多为限位开关常开/常闭或 EL 电平逻辑(ElLogic)与接线不匹配；若点动后轴不动，请查这两项。",
        _ => ""
    };

    /// <summary>是否有任一侧限位触发（XAML 用它控制徽标显隐）。</summary>
    public bool HasLimit => _limitState is AxisLimitState.Positive or AxisLimitState.Negative or AxisLimitState.Both;

    /// <summary>正限位单侧触发：正向点动会被拒绝（正负同时有效时不拦，见 LimitHint）。</summary>
    public bool PositiveLimitActive => _limitState == AxisLimitState.Positive;

    /// <summary>负限位单侧触发：负向点动会被拒绝（正负同时有效时不拦，见 LimitHint）。</summary>
    public bool NegativeLimitActive => _limitState == AxisLimitState.Negative;

    /// <summary>▶ 按钮提示：被限位挡住时直接告诉操作员该往哪边脱开。</summary>
    public string PositiveJogHint => PositiveLimitActive
        ? "正限位已触发：正向点动会被拒绝，可用 ◀ 负向点动脱离限位"
        : "正向点动（按住连续走）";

    /// <summary>◀ 按钮提示：被限位挡住时直接告诉操作员该往哪边脱开。</summary>
    public string NegativeJogHint => NegativeLimitActive
        ? "负限位已触发：负向点动会被拒绝，可用 ▶ 正向点动脱离限位"
        : "负向点动（按住连续走）";

    /// <summary>是否可真实下发（卡就绪 + 已关联配置）。</summary>
    public bool CanJog => !string.IsNullOrEmpty(AxisKey) && MotionHub.Ready;

    private System.Windows.Threading.DispatcherTimer? _holdTimer;
    private Task? _continuousStartTask;
    private int _holdDirection;
    private bool _continuousStarted;

    /// <summary>本次是否真的按下了点动按钮（用于区分“松开鼠标”和“鼠标只是划过按钮”）。</summary>
    private bool _jogPressed;

    /// <summary>
    /// 按下箭头：
    ///   250ms 内松开 → 走**一个步距**（界面输入框的值，如 10000 → 1cm）
    ///   按住超过 250ms → 启动**连续运动**，松手缓停
    /// </summary>
    public void BeginJog(int direction)
    {
        if (!CanJog)
        {
            Jog(direction);
            return;
        }

        _jogPressed = true;
        _holdDirection = direction;
        _continuousStarted = false;

        _holdTimer?.Stop();
        _holdTimer = new System.Windows.Threading.DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(250)
        };
        _holdTimer.Tick += async (_, _) =>
        {
            _holdTimer?.Stop();
            _continuousStarted = true;

            var capturedDirection = _holdDirection;
            _continuousStartTask = StartContinuousJogAsync(capturedDirection);
            await _continuousStartTask;
        };
        _holdTimer.Start();
    }

    /// <summary>
    /// 结束点动。
    /// completed=true：鼠标在按钮上松开 → 没进入连续运动就走一个步距；
    /// completed=false：鼠标移出按钮 / 在按钮外松开 → 只停止连续运动，不补步距。
    /// 注意必须先判断“确实按下过”（_jogPressed），否则单纯把鼠标划过按钮也会触发相对运动。
    /// </summary>
    public void EndJog(bool completed)
    {
        if (!_jogPressed)
            return;

        _jogPressed = false;
        _holdTimer?.Stop();

        if (_continuousStarted)
        {
            _continuousStarted = false;
            var startTask = _continuousStartTask;
            _continuousStartTask = null;
            _ = startTask is { IsCompleted: false }
                ? StopJogAfterStartAsync(startTask)
                : StopJogAsync();
        }
        else if (completed && _holdDirection != 0)
        {
            // 快速单击 → 走一个步距（= 界面输入的步距）
            _ = RealJogAsync(Step * _holdDirection);
        }

        _holdDirection = 0;
    }

    private void Jog(int direction)
    {
        var delta = Step * direction;

        // 未关联配置 / 卡未就绪 → 模拟模式（只更新显示，不调 DLL）
        if (string.IsNullOrEmpty(AxisKey) || !MotionHub.Ready)
        {
            Position += delta;
            _statusSink?.Invoke($"{Name} 点动 {delta:+0.000;-0.000} {Unit}（模拟模式，未下发到控制卡）");
            return;
        }

        _ = RealJogAsync(delta);
    }

    private async Task RealJogAsync(double delta)
    {
        try
        {
            var result = await MotionHub.Service.JogAsync(AxisKey, delta, Speed);
            if (result.Success)
            {
                Position += delta; // 立即反馈；精确位置由后续轮询校正
                _statusSink?.Invoke($"{Name} {result.Message}");
            }
            else
            {
                _statusSink?.Invoke($"{Name} 点动被拒绝：{result.Message}");
            }
        }
        catch (Exception ex)
        {
            _statusSink?.Invoke($"{Name} 点动异常：{ex.Message}");
        }
    }

    private async Task StopJogAsync()
    {
        try
        {
            var result = await MotionHub.Service.StopAsync(AxisKey, emergency: false);
            if (!result.Success)
                _statusSink?.Invoke($"{Name} 停止点动失败：{result.Message}");
        }
        catch (Exception ex)
        {
            _statusSink?.Invoke($"{Name} 停止点动异常：{ex.Message}");
        }
    }

    private async Task StartContinuousJogAsync(int direction)
    {
        try
        {
            // 连续点动同样会被服务层按方向拦限位，这里必须把拒绝原因回显到状态栏。
            var result = await MotionHub.Service.StartJogAsync(AxisKey, direction, Speed);
            _statusSink?.Invoke(result.Success
                ? $"{Name} {result.Message}"
                : $"{Name} 连续点动被拒绝：{result.Message}");
            if (!result.Success)
                _continuousStarted = false;
        }
        catch (Exception ex)
        {
            _continuousStarted = false;
            _statusSink?.Invoke($"{Name} 连续点动异常：{ex.Message}");
        }
    }

    private async Task StopJogAfterStartAsync(Task startTask)
    {
        await startTask;
        await StopJogAsync();
    }

    private async Task HomeAsync()
    {
        if (string.IsNullOrEmpty(AxisKey) || !MotionHub.Ready)
        {
            _statusSink?.Invoke($"{Name} 回零（模拟模式，未下发）");
            return;
        }

        var config = MotionHub.Service.Get(AxisKey);
        var method = config?.HomeMethodText ?? "原点";
        var hint = config?.HomeMethod == HomeMethod.Origin ? "，没找到会自动反向再找" : "";
        _statusSink?.Invoke($"{Name} 回零中…（{method}{hint}）");

        var result = await MotionHub.Service.HomeAsync(AxisKey);
        if (result.Success)
        {
            Position = 0; // 回零后坐标清零，后续轮询再校正
            _statusSink?.Invoke($"{Name} {result.Message}");
        }
        else
        {
            _statusSink?.Invoke($"{Name} 回零失败：{result.Message}");
        }
    }
}
