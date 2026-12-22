using AwgWpf.Motor;

namespace AwgWpf.Tests;

public sealed class MotorValidationTests
{
    [Fact]
    public void FreeFormAxisTypeKeepsRotaryLinearSemantics()
    {
        Assert.Equal(AxisKind.Rotary, AxisKinds.Resolve("高精度旋转轴", AxisKind.Linear));
        Assert.Equal(AxisKind.Rotary, AxisKinds.Resolve("角度电机", AxisKind.Linear));
        Assert.Equal(AxisKind.Linear, AxisKinds.Resolve("直线模组", AxisKind.Rotary));
        Assert.Equal(AxisKind.Linear, AxisKinds.Resolve("linear stage", AxisKind.Rotary));
        Assert.Equal(AxisKind.Rotary, AxisKinds.Resolve("定制伺服", AxisKind.Rotary));
    }

    [Fact]
    public void UnknownModelIsUncalibratedAndProducesNoPulses()
    {
        var axis = new AxisConfig { Key = "T", DisplayName = "测试轴", Channel = 1, Model = "NO-SUCH-MODEL" };

        Assert.False(axis.IsCalibrated);
        Assert.Equal(0, axis.ModelFactor);
        Assert.Equal(0, axis.ToPulses(123.4));
    }

    [Fact]
    public void KnownModelUsesCatalogPulseFactor()
    {
        var axis = new AxisConfig { Key = "X", DisplayName = "输入X", Channel = 1, Model = "KXL" };

        Assert.True(axis.IsCalibrated);
        Assert.Equal(5, axis.ModelFactor);
        Assert.Equal(50, axis.ToPulses(10));
    }

    [Fact]
    public void ValidatorReportsDuplicateChannelsAndUncalibratedModel()
    {
        var axes = new[]
        {
            new AxisConfig { Key = "A", DisplayName = "轴A", Channel = 2, Model = "KXL" },
            new AxisConfig { Key = "B", DisplayName = "轴B", Channel = 2, Model = "TYPO" }
        };

        var report = MotorConfigValidator.Validate(axes);

        Assert.True(report.HasError);
        Assert.Contains(report.Errors, e => e.Contains("轴号 2", StringComparison.Ordinal));
        Assert.Contains(report.Warnings, w => w.Contains("轴B", StringComparison.Ordinal));
    }
}
