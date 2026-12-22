using System.Runtime.InteropServices;
using AwgWpf.Io;
using AwgWpf.Motion;

namespace AwgWpf.Sensor;

/// <summary>一次传感器读数。</summary>
public sealed record SensorReading(
    bool Ok,
    double Value,
    double Voltage,
    int Raw,
    string Text,
    string Error)
{
    /// 构造失败读数。
    public static SensorReading Fail(string error) => new(false, double.NaN, double.NaN, -1, "—", error);

    /// 构造成功读数（由原始码换算工程值）。
    public static SensorReading OkValue(double value, double voltage, int raw, string text)
        => new(true, value, voltage, raw, text, "");
}

/// <summary>
/// 读取传感器：模拟量输入用运动卡 <c>checkin_ai</c>（12 位，±10.24 V），
/// 数字输入用 IO 功能表的输入点，虚拟传感器不读硬件。
/// </summary>
public static class SensorService
{
    /// <summary>MPC 系列模拟量输入：12 位，量程 ±10.24 V（与原工程 GetAI 一致）。</summary>
    public const double AdcVoltMin = -10.24;
    public const double AdcVoltMax = 10.24;
    public const int AdcMaxRaw = 4095;

    public const int MaxCard = 4;
    public const int MaxChannel = 12;

    /// <summary>读取一个传感器（不抛异常，失败原因放在 <see cref="SensorReading.Error"/>）。</summary>
    public static async Task<SensorReading> ReadAsync(SensorConfig sensor, CancellationToken ct = default)
    {
        if (sensor is null)
            return SensorReading.Fail("传感器为空");

        switch (sensor.Interface)
        {
            case SensorInterface.Virtual:
                return SensorReading.Fail("虚拟传感器（不读硬件）");

            case SensorInterface.DigitalInput:
                return await ReadDigitalAsync(sensor, ct).ConfigureAwait(false);

            default:
                return await Task.Run(() => ReadAnalog(sensor), ct).ConfigureAwait(false);
        }
    }

    /// <summary>读模拟量：返回电压与换算后的工程值。</summary>
    public static SensorReading ReadAnalog(SensorConfig sensor)
    {
        if (!MotionHub.Ready)
            return SensorReading.Fail("运动控制卡未就绪（模拟模式），无法读取模拟量");

        if (sensor.Card is < 1 or > MaxCard)
            return SensorReading.Fail($"卡号无效：{sensor.Card}（需 1~{MaxCard}）");
        if (sensor.Channel is < 1 or > MaxChannel)
            return SensorReading.Fail($"通道无效：{sensor.Channel}（需 1~{MaxChannel}）");
        if (Math.Abs(sensor.VoltMax - sensor.VoltMin) < 1e-9)
            return SensorReading.Fail("电压上下限相同，无法换算（请检查设置）");

        int raw;
        int rc;
        try
        {
            (rc, raw) = NativeCardGate.RunSync(() =>
            {
                var result = LtMcAi.checkin_ai(sensor.Card, sensor.Channel, out var value);
                return (result, value);
            });
        }
        catch (DllNotFoundException)
        {
            return SensorReading.Fail("未找到 LtMcLv1P1.dll，请确认 native\\x86 已随程序复制");
        }
        catch (Exception ex)
        {
            return SensorReading.Fail($"读取模拟量异常：{ex.GetType().Name} - {ex.Message}");
        }

        if (rc < 0)
            return SensorReading.Fail($"读取失败（checkin_ai 返回 {rc}）");

        raw = Math.Clamp(raw, 0, AdcMaxRaw);
        var voltage = AdcVoltMin + (AdcVoltMax - AdcVoltMin) / (AdcMaxRaw + 1) * raw;
        var value = sensor.Convert(voltage);
        if (double.IsNaN(value))
            return SensorReading.Fail("换算失败（请检查电压/量程设置）");

        var unit = string.IsNullOrWhiteSpace(sensor.Unit) ? "" : $" {sensor.Unit}";
        return SensorReading.OkValue(value, voltage, raw, $"{sensor.FormatValue(value)}{unit}");
    }

    private static async Task<SensorReading> ReadDigitalAsync(SensorConfig sensor, CancellationToken ct)
    {
        if (!MotionHub.Ready)
            return SensorReading.Fail("运动控制卡未就绪（模拟模式），无法读取 IO 输入");
        if (string.IsNullOrWhiteSpace(sensor.DigitalFunction))
            return SensorReading.Fail("没有选择 IO 输入功能（请到 IO 设置里配置输入点）");

        var config = IoHub.Store.Load().FirstOrDefault(f =>
            f.Direction == IoDirection.Input &&
            (string.Equals(f.Name, sensor.DigitalFunction, StringComparison.OrdinalIgnoreCase)
             || string.Equals(f.Key, sensor.DigitalFunction, StringComparison.OrdinalIgnoreCase)));

        if (config is null)
            return SensorReading.Fail($"IO 功能表里没有输入点「{sensor.DigitalFunction}」");
        if (!config.IsConfigured)
            return SensorReading.Fail($"IO 输入「{config.Name}」未配置卡号/位号");

        var result = await IoHub.Service.ReadInputAsync(config.Channel).ConfigureAwait(false);
        if (!result.Success)
            return SensorReading.Fail(result.Message);

        // 低电平有效（默认）时 0 = 通；否则 1 = 通
        var level = result.Value;                     // 0 = 低电平，1 = 高电平
        var on = config.ActiveLow ? level == 0 : level == 1;
        var value = on ? 1 : 0;
        var text = on ? "通" : "断";
        return SensorReading.OkValue(value, double.NaN, level, text);
    }
}

/// <summary>运动卡模拟量输入 P/Invoke（手册 5.3 / 6.3：checkin_ai(card, ch, &amp;value)）。</summary>
internal static class LtMcAi
{
    private const string Dll = "LtMcLv1P1.dll";

    [DllImport(Dll, EntryPoint = "checkin_ai", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
    public static extern int checkin_ai(int card, int channel, out int value);
}
