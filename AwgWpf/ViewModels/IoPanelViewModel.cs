using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using AwgWpf.Io;
using AwgWpf.Motion;

namespace AwgWpf.ViewModels;

/// <summary>单路 IO 行（输出可切换，输入只读）。</summary>
public sealed class IoBitViewModel : ObservableObject
{
    private bool _on;

    public IoBitViewModel(int channel, string name, bool isOutput)
    {
        Channel = channel;
        Name = name;
        IsOutput = isOutput;
    }

    public int Channel { get; }
    /// 名称。
    public string Name { get; }
    /// 是否Output。
    public bool IsOutput { get; }

    /// <summary>true = 有效（输出导通 / 输入低电平有效）。</summary>
    public bool On
    {
        get => _on;
        set
        {
            if (SetProperty(ref _on, value))
                OnPropertyChanged(nameof(StateText));
        }
    }

    /// State 的显示文本。
    public string StateText => _on ? "ON" : "OFF";
}

/// <summary>IO 面板 ViewModel：输出切换 + 输入轮询。</summary>
public sealed class IoPanelViewModel : ObservableObject
{
    private readonly IIoService _io;
    private readonly DispatcherTimer _poll;
    private int _card = 1;
    private string _statusText = "就绪";
    private string _readyText;
    private int _refreshBusy;
    private bool _pollingStopped;

    public IoPanelViewModel(IIoService? io = null)
    {
        _io = io ?? new MotionIoService(() => MotionHub.Ready);
        _readyText = _io.IsReady ? "控制卡就绪" : "模拟模式（未连接控制卡）";

        ToggleOutputCommand = new AsyncRelayCommand(async p =>
        {
            if (p is IoBitViewModel bit)
                await ToggleAsync(bit);
        });
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);

        BuildRows();

        _poll = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(500)
        };
        _poll.Tick += async (_, _) => await RefreshAsync();
        _poll.Start();
    }

    public void StopPolling()
    {
        _pollingStopped = true;
        _poll.Stop();
    }

    public ObservableCollection<IoBitViewModel> Outputs { get; } = new();
    public ObservableCollection<IoBitViewModel> Inputs { get; } = new();

    public IReadOnlyList<int> Cards { get; } = new[] { 1, 2, 3, 4 };

    /// Ready 的显示文本。
    public string ReadyText => _readyText;

    public int Card
    {
        get => _card;
        set
        {
            if (!SetProperty(ref _card, value) || value < 1)
                return;

            BuildRows();
            StatusText = $"已切换到卡 {value}";
        }
    }

    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    /// 「ToggleOutput」命令。
    public ICommand ToggleOutputCommand { get; }
    /// 「Refresh」命令。
    public ICommand RefreshCommand { get; }

    private int BaseChannel => (_card - 1) * _io.PointsPerCard;

    private void BuildRows()
    {
        Outputs.Clear();
        Inputs.Clear();

        for (var i = 1; i <= _io.PointsPerCard; i++)
            Outputs.Add(new IoBitViewModel(BaseChannel + i, $"输出{i}", true));

        for (var i = 1; i <= _io.PointsPerCard; i++)
            Inputs.Add(new IoBitViewModel(BaseChannel + i, $"输入{i}", false));
    }

    private async Task ToggleAsync(IoBitViewModel bit)
    {
        var target = !bit.On;
        var result = await _io.SetOutputAsync(bit.Channel, target);

        if (result.Success)
        {
            bit.On = target;
            StatusText = result.Message;
        }
        else
        {
            StatusText = $"失败：{result.Message}";
        }
    }

    /// 刷新Async。
    public async Task RefreshAsync()
    {
        if (_pollingStopped || Interlocked.Exchange(ref _refreshBusy, 1) != 0)
            return;

        var card = _card;
        var inputs = Inputs.ToArray();
        var outputs = Outputs.ToArray();
        try
        {
            if (!_io.IsReady)
            {
                StatusText = "模拟模式：未连接控制卡，不读取 IO";
                return;
            }

            var (okIn, maskIn) = await _io.ReadInputsAsync(card);
            if (_pollingStopped || card != _card)
                return;
            if (okIn)
            {
                // 输入低电平为有效（与原工程 GetDOValue 一致）
                for (var i = 0; i < inputs.Length; i++)
                    inputs[i].On = (maskIn & (1 << i)) == 0;
            }

            var (okOut, maskOut) = await _io.ReadOutputsAsync(card);
            if (_pollingStopped || card != _card)
                return;
            if (okOut)
            {
                for (var i = 0; i < outputs.Length; i++)
                    outputs[i].On = (maskOut & (1 << i)) != 0;
            }

            StatusText = okIn || okOut
                ? $"卡 {card}：输入 0x{maskIn:X3} / 输出 0x{maskOut:X3}"
                : $"卡 {card}：读取 IO 失败";
        }
        catch (Exception ex)
        {
            if (!_pollingStopped)
                StatusText = $"卡 {card}：读取 IO 异常（{ex.Message}）";
        }
        finally
        {
            Interlocked.Exchange(ref _refreshBusy, 0);
        }
    }
}
