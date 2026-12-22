using AwgWpf.Io;

namespace AwgWpf.ViewModels;

/// <summary>
/// IO 设置窗口的 ViewModel：IO 设置窗口、板卡监控、三色灯共用 IoHub 的同一个 IIoService 和 IO.ini。
/// </summary>
public sealed class IoWindowViewModel
{
    public IoWindowViewModel()
    {
        Panel = new IoPanelViewModel(IoHub.Service);
        Config = new IoConfigViewModel(IoHub.Service, IoHub.Store);
    }

    public IoPanelViewModel Panel { get; }

    public IoConfigViewModel Config { get; }

    /// 停止采集/流程。
    public void Stop()
    {
        Panel.StopPolling();
        Config.StopPolling();
    }
}
