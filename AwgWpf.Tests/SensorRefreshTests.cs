using AwgWpf.Sensor;

namespace AwgWpf.Tests;

public sealed class SensorRefreshTests
{
    [Fact]
    public void UpdatingRefreshIntervalRaisesEventWithClampedValue()
    {
        var original = SensorHub.RefreshIntervalMs;
        var target = original == 100 ? 200 : 100;
        int? observed = null;
        void Handler(int interval) => observed = interval;

        SensorHub.RefreshIntervalChanged += Handler;
        try
        {
            SensorHub.Update(SensorHub.Sensors, target);

            Assert.Equal(target, observed);
            Assert.Equal(target, SensorHub.RefreshIntervalMs);
        }
        finally
        {
            SensorHub.RefreshIntervalChanged -= Handler;
            SensorHub.Update(SensorHub.Sensors, original);
        }
    }

    [Fact]
    public void RefreshIntervalIsClampedToSupportedRange()
    {
        Assert.Equal(100, SensorConfig.ClampRefreshInterval(1));
        Assert.Equal(5000, SensorConfig.ClampRefreshInterval(99999));
        Assert.Equal(SensorConfig.DefaultRefreshIntervalMs, SensorConfig.ClampRefreshInterval(0));
    }
}
