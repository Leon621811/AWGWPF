using AwgWpf.Motor;

namespace AwgWpf.Tests;

public sealed class HomingPlannerTests
{
    [Fact]
    public void OrdersByConfiguredOrderThenChannelAndSkipsDisabledAxes()
    {
        var axes = new[]
        {
            new AxisConfig { Key = "X", DisplayName = "X", Channel = 3, HomeOrder = 2 },
            new AxisConfig { Key = "Z", DisplayName = "Z", Channel = 5, HomeOrder = 1 },
            new AxisConfig { Key = "Y", DisplayName = "Y", Channel = 1, HomeOrder = 2 },
            new AxisConfig { Key = "D", DisplayName = "停用", Channel = 2, HomeOrder = 1, Enabled = false }
        };

        var plan = HomingPlanner.Plan(axes);

        Assert.Equal(new[] { "Z", "Y", "X" }, plan.Select(a => a.Key).ToArray());
    }
}
