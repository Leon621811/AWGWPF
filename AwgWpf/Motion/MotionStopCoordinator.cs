using AwgWpf.Infrastructure.Logging;

namespace AwgWpf.Motion;

/// 全轴停止结果：停止方式、失败的轴列表、说明文本。
public sealed record StopAllReport(
    bool Success,
    bool Emergency,
    int CommandedChannels,
    int FailedCommands,
    IReadOnlyList<int> StillMoving,
    string Message);

/// <summary>
/// 全通道停轴专用入口：不等待普通运动队列，保证流程停止、软件急停和退出时都能立即下发。
/// 命令完成后复查已配置通道；仍有轴在动时按同一类型重发一次。
/// </summary>
public static class MotionStopCoordinator
{
    private const int MaxChannel = Motor.MotorConfigValidator.MaxChannel;
    private static readonly ILog Log = AwgWpf.Infrastructure.Logging.Log.For("MotorSafety");

    /// 同步停止全部轴（退出/析构等阻塞场景）。
    public static StopAllReport StopAllBlocking(bool emergency)
        => StopAllImmediateAsync(emergency).GetAwaiter().GetResult();

    /// 异步立即停止全部轴，返回停止报告。
    public static Task<StopAllReport> StopAllImmediateAsync(
        bool emergency)
        => Task.Run(async () =>
        {
            var failed = new List<int>();

            // 先立即停所有物理通道，不依赖 Motor.ini，避免漏配置或重复配置导致有轴没停。
            for (var channel = 1; channel <= MaxChannel; channel++)
            {
                try
                {
                    var rc = emergency ? LtMcAxis.sudden_stop(channel) : LtMcAxis.decel_stop(channel);
                    if (rc < 0)
                        failed.Add(channel);
                }
                catch
                {
                    failed.Add(channel);
                }
            }

            // 给驱动一个极短的响应窗口再复查；这里故意不使用业务取消令牌，停止流程必须完成。
            await Task.Delay(300, CancellationToken.None).ConfigureAwait(false);

            var verifyChannels = GetVerifyChannels();
            var stillMoving = new List<int>();
            foreach (var channel in verifyChannels)
            {
                try
                {
                    var rc = LtMcAxis.check_done(channel);
                    if (rc > 0)
                        stillMoving.Add(channel);
                    else if (rc < 0)
                        failed.Add(channel);
                }
                catch
                {
                    // 查询失败不等同于停止；记入复查失败，最终由 Success=false 提醒现场。
                    failed.Add(channel);
                }
            }

            if (stillMoving.Count > 0)
            {
                foreach (var channel in stillMoving)
                {
                    try
                    {
                        var rc = emergency ? LtMcAxis.sudden_stop(channel) : LtMcAxis.decel_stop(channel);
                        if (rc < 0)
                            failed.Add(channel);
                    }
                    catch
                    {
                        failed.Add(channel);
                    }
                }

                await Task.Delay(200, CancellationToken.None).ConfigureAwait(false);

                var stillMovingAfterRetry = new List<int>();
                foreach (var channel in stillMoving)
                {
                    try
                    {
                        var rc = LtMcAxis.check_done(channel);
                        if (rc > 0)
                            stillMovingAfterRetry.Add(channel);
                        else if (rc < 0)
                            failed.Add(channel);
                    }
                    catch
                    {
                        failed.Add(channel);
                        stillMovingAfterRetry.Add(channel);
                    }
                }
                stillMoving = stillMovingAfterRetry;
            }

            var failedDistinct = failed.Distinct().OrderBy(x => x).ToList();
            var success = failedDistinct.Count == 0 && stillMoving.Count == 0;
            var message = success
                ? $"全通道{(emergency ? "急停" : "停止")}完成（复查 {verifyChannels.Count} 轴均已停止）"
                : $"全通道{(emergency ? "急停" : "停止")}未完全确认：命令异常通道 {string.Join(",", failedDistinct)}；仍在运动通道 {string.Join(",", stillMoving)}";

            var line = (success ? "[停止] " : "!!! [停止] ") + message;
            if (success)
                Log.Info(line);
            else
                Log.Error(line);
            return new StopAllReport(success, emergency, MaxChannel, failedDistinct.Count, stillMoving, message);
        }, CancellationToken.None);

    private static List<int> GetVerifyChannels()
    {
        var configured = MotionHub.Axes
            .Where(a => a.Channel is >= 1 and <= MaxChannel)
            .Select(a => a.Channel)
            .Distinct()
            .OrderBy(x => x)
            .ToList();

        return configured.Count > 0
            ? configured
            : Enumerable.Range(1, MaxChannel).ToList();
    }
}
