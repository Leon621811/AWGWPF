using System.Runtime.InteropServices;
using AwgWpf.Motion;

namespace AwgWpf.Io;

/// <summary>IO 操作结果。</summary>
public sealed record IoResult(bool Success, string Message, int Value = 0)
{
    /// 构造成功结果。
    public static IoResult Ok(string message = "OK", int value = 0) => new(true, message, value);
    /// 构造失败结果。
    public static IoResult Fail(string message) => new(false, message);
}

/// <summary>
/// MPC1400 自带通用 IO（每卡 12 路输入 / 12 路输出，光电隔离）。
/// 通道号为全局编号：卡号 = (channel-1)/12 + 1，位号 = (channel-1)%12 + 1。
/// </summary>
public interface IIoService
{
    /// <summary>每卡 IO 点数（MPC1400 = 12）。</summary>
    int PointsPerCard { get; }

    bool IsReady { get; }

    /// <summary>置某路输出。on=true 导通（低电平），false 断开（无输出）。</summary>
    Task<IoResult> SetOutputAsync(int channel, bool on);

    /// <summary>读某路输入。返回 Value：0=低电平，1=高电平。</summary>
    Task<IoResult> ReadInputAsync(int channel);

    /// <summary>一次写整卡输出掩码（bit0 对应第 1 路，1=导通）。</summary>
    Task<IoResult> WriteOutputsAsync(int card, int mask);

    /// <summary>读整卡输入掩码（bit0 对应第 1 路）。</summary>
    Task<(bool Ok, int Mask)> ReadInputsAsync(int card);

    /// <summary>读整卡输出状态掩码（bit0 对应第 1 路，1=导通）。</summary>
    Task<(bool Ok, int Mask)> ReadOutputsAsync(int card);

    /// <summary>读 C-ALM 卡报警输入（true=有效；null=未就绪/查询失败）。</summary>
    Task<bool?> ReadCardAlarmAsync(int card);
}

/// <summary>
/// 乐创 P1 通用 IO 实现。
/// ⚠ 关键反相逻辑（手册 6.4.1.4 / 6.4.1.5）：
///   outport_bit(card, bit, status)：status=0 → 输出低电平（**导通/动作**）
///                                    status=1 → 无输出（默认高电平）
///   checkin_bit / checkin_byte    ：0 = 低电平，1 = 高电平
///   check_outport_status          ：0 = 低电平，1 = 无输出（同样反相）
/// 本服务对外统一用"true = 导通/有效"，反相在内部处理。
/// </summary>
public sealed class MotionIoService : IIoService
{
    private readonly Func<bool> _isReady;
    private readonly SemaphoreSlim _gate = NativeCardGate.Semaphore;

    /// 构造 IO 服务：isReady 用于判断运动卡是否就绪（未就绪时拒绝 IO 操作）。
    public MotionIoService(Func<bool>? isReady = null) => _isReady = isReady ?? (() => true);

    /// 每张卡的 IO 点数（12）。
    public int PointsPerCard => 12;

    /// 底层运动卡是否就绪。
    public bool IsReady => _isReady();

    /// 全局通道号 → 卡号（1 基）。
    public int CardOf(int channel) => channel < 1 ? 0 : (channel - 1) / PointsPerCard + 1;

    /// 全局通道号 → 卡上位号（1 基）。
    public int BitOf(int channel) => channel < 1 ? 0 : (channel - 1) % PointsPerCard + 1;

    /// 设置单个输出点的开/关。
    public async Task<IoResult> SetOutputAsync(int channel, bool on)
    {
        var card = CardOf(channel);
        var bit = BitOf(channel);
        if (card < 1)
            return IoResult.Fail($"IO 通道号无效：{channel}");
        if (!IsReady)
            return IoResult.Fail("运动控制卡未就绪（模拟模式），未下发 IO 指令");

        // 反相：导通=0，断开=1
        var status = on ? 0 : 1;

        return await Run($"输出 {channel}（卡{card} 位{bit}）{(on ? "导通" : "断开")}", () =>
        {
            var rc = LtMcIo.outport_bit(card, bit, status);
            return (rc, $"status={status}");
        });
    }

    /// 读取单个输入点的状态。
    public async Task<IoResult> ReadInputAsync(int channel)
    {
        var card = CardOf(channel);
        var bit = BitOf(channel);
        if (card < 1)
            return IoResult.Fail($"IO 通道号无效：{channel}");
        if (!IsReady)
            return IoResult.Fail("运动控制卡未就绪（模拟模式）");

        if (!await _gate.WaitAsync(5000).ConfigureAwait(false))
            return IoResult.Fail($"读取输入 {channel} 超时：运动控制卡访问通道忙");
        try
        {
            var rc = LtMcIo.checkin_bit(card, bit);
            return rc < 0
                ? IoResult.Fail($"读取输入 {channel} 失败，返回 {rc}")
                : IoResult.Ok($"输入 {channel} = {(rc == 0 ? "低电平" : "高电平")}", rc);
        }
        catch (Exception ex)
        {
            return IoResult.Fail($"读取输入异常：{ex.GetType().Name}");
        }
        finally
        {
            _gate.Release();
        }
    }

    /// 按位掩码整卡写输出（一次 DLL 调用，减少往返）。
    public async Task<IoResult> WriteOutputsAsync(int card, int mask)
    {
        if (card < 1)
            return IoResult.Fail($"卡号无效：{card}");
        if (!IsReady)
            return IoResult.Fail("运动控制卡未就绪（模拟模式）");

        // 反相：库中 0=导通；掩码里 1=导通 → 取反后下发
        var inverted = (~mask) & 0xFFFF;

        return await Run($"整卡输出 卡{card} 掩码 0x{mask:X4}", () =>
        {
            var rc = LtMcIo.outport_byte(card, inverted);
            return (rc, $"下发 0x{inverted:X4}");
        });
    }

    /// 整卡读输入，返回 (是否成功, 位掩码)。
    public async Task<(bool Ok, int Mask)> ReadInputsAsync(int card)
    {
        if (card < 1 || !IsReady)
            return (false, 0);

        if (!await _gate.WaitAsync(5000).ConfigureAwait(false))
            return (false, 0);
        try
        {
            var rc = LtMcIo.checkin_byte(card);
            return rc < 0 ? (false, 0) : (true, NormalizeMask(rc));
        }
        catch
        {
            return (false, 0);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// 整卡读输出状态，返回 (是否成功, 位掩码)。
    public async Task<(bool Ok, int Mask)> ReadOutputsAsync(int card)
    {
        if (card < 1 || !IsReady)
            return (false, 0);

        if (!await _gate.WaitAsync(5000).ConfigureAwait(false))
            return (false, 0);
        try
        {
            var rc = LtMcIo.check_outport_status(card);
            // 输出状态同样反相：0=低电平(导通) → 取反得到 1=导通
            return rc < 0 ? (false, 0) : (true, NormalizeMask(~rc));
        }
        catch
        {
            return (false, 0);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// 读取指定卡的报警状态；读不到时返回 null（fail-closed）。
    public async Task<bool?> ReadCardAlarmAsync(int card)
    {
        if (card < 1 || !IsReady)
            return null;

        if (!await _gate.WaitAsync(5000).ConfigureAwait(false))
            return null;
        try
        {
            var rc = LtMcIo.check_card_alarm(card);
            return rc < 0 ? null : rc > 0;
        }
        catch
        {
            return null;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>库返回 bit1 对应第 1 路，这里统一转成 bit0 对应第 1 路并裁到 12 位。</summary>
    private int NormalizeMask(int raw)
    {
        var mask = 0;
        for (var bit = 1; bit <= PointsPerCard; bit++)
        {
            if ((raw & (1 << (bit - 1))) != 0)
                mask |= 1 << (bit - 1);
        }

        return mask;
    }

    private async Task<IoResult> Run(string action, Func<(int Rc, string Detail)> body)
    {
        if (!await _gate.WaitAsync(5000).ConfigureAwait(false))
            return IoResult.Fail($"{action} 未执行：等待运动控制卡访问通道超过 5 秒");
        try
        {
            var (rc, detail) = body();
            return rc >= 0
                ? IoResult.Ok($"{action} 已下发（{detail}）")
                : IoResult.Fail($"{action} 失败，返回 {rc}");
        }
        catch (DllNotFoundException)
        {
            return IoResult.Fail("未找到 LtMcLv1P1.dll，请确认 native\\x86 已随程序复制");
        }
        catch (Exception ex)
        {
            return IoResult.Fail($"{action} 异常：{ex.GetType().Name} - {ex.Message}");
        }
        finally
        {
            _gate.Release();
        }
    }
}

/// <summary>通用 IO 的 P/Invoke 声明（手册 5.4 / 6.4）。</summary>
internal static class LtMcIo
{
    private const string Dll = "LtMcLv1P1.dll";

    [DllImport(Dll, EntryPoint = "outport_bit", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int outport_bit(int card, int bitNo, int status);

    [DllImport(Dll, EntryPoint = "outport_byte", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int outport_byte(int card, int data);

    [DllImport(Dll, EntryPoint = "checkin_bit", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int checkin_bit(int card, int bitNo);

    [DllImport(Dll, EntryPoint = "checkin_byte", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int checkin_byte(int card);

    [DllImport(Dll, EntryPoint = "check_outport_status", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int check_outport_status(int card);

    // 头文件：int check_card_alarm(int cardno); 返回值 0=无效，1=有效，-3=失败
    [DllImport(Dll, EntryPoint = "check_card_alarm", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int check_card_alarm(int card);
}
