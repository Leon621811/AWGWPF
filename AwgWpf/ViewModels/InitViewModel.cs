using System.Collections.ObjectModel;
using AwgWpf.Services;

namespace AwgWpf.ViewModels;

/// <summary>
/// 初始化界面 ViewModel：执行运动控制卡初始化并展示结果。
/// </summary>
public sealed class InitViewModel : ObservableObject
{
    private readonly IMotionCardService _motion;

    private string _statusText = "正在初始化运动控制卡…";
    private string _resultText = string.Empty;
    private string _boardText = "—";
    private string _axisText = "—";
    private string _versionText = "—";
    private string _cardModelText = "—";
    private string _firmwareText = "—";
    private string _axesPerCardText = "—";
    private string _cardTypeText = "—";
    private string _errorText = string.Empty;
    private bool _isBusy = true;
    private bool _canContinue;
    private bool _success;

    public InitViewModel(IMotionCardService motion)
    {
        _motion = motion;
        DeviceName = motion.DisplayName;
    }

    public string DeviceName { get; }

    public ObservableCollection<string> Log { get; } = new();

    public MotionCardInitResult? Result { get; private set; }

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

    public string BoardText
    {
        get => _boardText;
        set => SetProperty(ref _boardText, value);
    }

    public string AxisText
    {
        get => _axisText;
        set => SetProperty(ref _axisText, value);
    }

    public string VersionText
    {
        get => _versionText;
        set => SetProperty(ref _versionText, value);
    }

    /// <summary>控制卡型号（由每卡轴数推断）。</summary>
    public string CardModelText
    {
        get => _cardModelText;
        set => SetProperty(ref _cardModelText, value);
    }

    /// <summary>控制卡固件版本。</summary>
    public string FirmwareText
    {
        get => _firmwareText;
        set => SetProperty(ref _firmwareText, value);
    }

    /// <summary>每卡轴数。</summary>
    public string AxesPerCardText
    {
        get => _axesPerCardText;
        set => SetProperty(ref _axesPerCardText, value);
    }

    /// <summary>卡型代码（get_card_ver 的 type）。</summary>
    public string CardTypeText
    {
        get => _cardTypeText;
        set => SetProperty(ref _cardTypeText, value);
    }

    /// <summary>错误码说明（含原始错误码，供现场排障）。</summary>
    public string ErrorText
    {
        get => _errorText;
        set => SetProperty(ref _errorText, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        set => SetProperty(ref _isBusy, value);
    }

    public bool CanContinue
    {
        get => _canContinue;
        set => SetProperty(ref _canContinue, value);
    }

    public bool Success
    {
        get => _success;
        set => SetProperty(ref _success, value);
    }

    public async Task RunAsync()
    {
        IsBusy = true;
        CanContinue = false;
        StatusText = "正在初始化运动控制卡…";

        var result = await _motion.InitializeAsync();
        Result = result;

        Log.Clear();
        foreach (var line in result.Log)
            Log.Add(line);
        if (Log.Count == 0)
            Log.Add($"[{DateTime.Now:HH:mm:ss}] 初始化结束，无日志输出。");

        VersionText = string.IsNullOrWhiteSpace(result.LibraryVersion) ? "—" : result.LibraryVersion;
        BoardText = result.Success ? result.BoardCount.ToString() : "—";
        AxisText = result.Success ? result.AxisCount.ToString() : "—";
        CardModelText = string.IsNullOrWhiteSpace(result.CardModel) ? "—" : result.CardModel;
        FirmwareText = string.IsNullOrWhiteSpace(result.FirmwareVersion) ? "—" : result.FirmwareVersion;
        AxesPerCardText = result.AxesPerCard > 0 ? result.AxesPerCard.ToString() : "—";
        CardTypeText = result.CardType >= 0 ? result.CardType.ToString() : "—";
        Success = result.Success;
        IsBusy = false;
        CanContinue = true;

        // 失败原因：优先用错误码翻译，避免与 result.Message 重复
        var reason = result.ErrorCode != 0
            ? $"错误码 0x{result.ErrorCode:X8} — {result.ErrorText}"
            : result.Message;

        if (result.Success)
        {
            StatusText = "运动控制卡初始化成功";
            ResultText =
                $"✔ 初始化成功：{result.BoardCount} 张板卡，{result.AxisCount} 轴。\n" +
                "可以继续进入主界面。";
            ErrorText = string.Empty;
        }
        else if (result.Simulated)
        {
            StatusText = "未检测到运动控制卡（模拟模式）";
            ResultText =
                $"⚠ 未检测到运动控制卡：{reason}\n" +
                "可进入主界面以模拟模式运行（界面与流程可正常调试），或退出程序。";
            ErrorText = reason;
        }
        else
        {
            StatusText = "运动控制卡初始化失败";
            ResultText =
                $"✖ 初始化失败：{reason}\n" +
                "请检查板卡供电、驱动安装与连接后重试，或退出程序。";
            ErrorText = reason;
        }
    }
}
