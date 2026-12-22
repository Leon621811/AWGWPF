using AwgWpf.Coupling;

namespace AwgWpf.Tests;

public sealed class CouplingFlowStepTests
{
    [Fact]
    public void ParsesKnownActionAndRoundTripsParameters()
    {
        Assert.True(CouplingFlowStep.TryParse("延时|0.5||", out var step, out var error), error);

        Assert.Equal(ActionDelay.Kind, step.Kind);
        Assert.Equal("0.5", step.Param1);
        Assert.Equal("延时|0.5", step.ToIniText());
    }

    [Fact]
    public void RejectsUnknownActionInsteadOfSilentlyChangingIt()
    {
        Assert.False(CouplingFlowStep.TryParse("不存在动作|x", out _, out var error));
        Assert.Contains("未知动作", error);
    }

    [Fact]
    public void XyMinimumSpotActionIsAvailableToFlowsByName()
    {
        Assert.Equal(FlowActionKind.BeamSpotXy, FlowActions.FindByName("XY轴找最小光斑")!.Kind);
        Assert.True(CouplingFlowStep.TryParse("XY轴找最小光斑|XY标准方案||", out var step, out var error), error);
        Assert.Equal(FlowActionKind.BeamSpotXy, step.Kind);
        Assert.Equal("XY标准方案", step.Param1);
    }

    private static class ActionDelay
    {
        public const FlowActionKind Kind = FlowActionKind.Delay;
    }
}
