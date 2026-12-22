using AwgWpf.Coupling;
using AwgWpf.Motion;
using AwgWpf.Sensor;

namespace AwgWpf.Tests;

public sealed class PressureLoopRunnerTests
{
    [Fact]
    public async Task CancellationAlwaysInvokesInjectedEmergencyStop()
    {
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var stops = 0;
        var emergencyFlags = new List<bool>();

        var profile = new PressureLoopProfile
        {
            Name = "取消停轴测试",
            Enabled = true,
            TargetPressure = 10,
            Tolerance = 0.5,
            MaxTravel = 1000,
            TimeoutSeconds = 5,
            ProbeEnabled = false,
            HoldSeconds = 0,
            StabilityMs = 0,
            SampleIntervalMs = 20,
            FilterSamples = 1
        };

        var report = await PressureLoopRunner.RunAsync(
            profile,
            readPressure: _ => Task.FromResult(SensorReading.OkValue(1, 1, 1, "1")),
            moveRelative: (_, _, _) => Task.FromResult(MotionResult.Ok()),
            stopMotion: (emergency, _) =>
            {
                Interlocked.Increment(ref stops);
                emergencyFlags.Add(emergency);
                return Task.FromResult(MotionResult.Ok());
            },
            ct: cts.Token);

        Assert.False(report.Success);
        Assert.Contains("取消", report.Message);
        Assert.Equal(1, stops);
        Assert.Equal(new[] { true }, emergencyFlags);
    }
}
