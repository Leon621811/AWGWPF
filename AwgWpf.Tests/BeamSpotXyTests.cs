using System.IO;
using AwgWpf.Coupling;
using AwgWpf.Motor;

namespace AwgWpf.Tests;

public sealed class BeamSpotXyTests
{
    private static AxisConfig AiX => new() { Key = "Input X", DisplayName = "输入X", Channel = 2, Model = "KXL" };
    private static AxisConfig AiY => new() { Key = "Input Y", DisplayName = "输入Y", Channel = 8, Model = "Suruga-0.72" };

    private static Func<string, AxisConfig?> Axes => name =>
        name.Contains('X', StringComparison.OrdinalIgnoreCase) ? AiX
        : name.Contains('Y', StringComparison.OrdinalIgnoreCase) ? AiY
        : null;

    [Fact]
    public async Task ScansXThenYAndMovesToTrueMinimum()
    {
        var io = new FakeIo { X = 0, Y = 0, TargetX = 3, TargetY = -2 };
        var profile = CreateProfile();

        var result = await BeamSpotXyRunner.RunAsync(profile, io: io, findAxis: Axes);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(2, result.Scans.Count);
        Assert.Equal(3, result.BestX, 6);
        Assert.Equal(-2, result.BestY, 6);
        Assert.Equal(result.BestX, result.FinalX, 6);
        Assert.Equal(result.BestY, result.FinalY, 6);
        Assert.Equal(20, result.FinalValue!.Value, 6);
        Assert.Contains(io.Moves, m => m.Axis == "输入X" && Math.Abs(m.Target - 3) < 1e-9);
        Assert.Contains(io.Moves, m => m.Axis == "输入Y" && Math.Abs(m.Target + 2) < 1e-9);
    }

    [Fact]
    public async Task EdgeExtensionFindsMinimumOutsideInitialRange()
    {
        var io = new FakeIo { X = 0, Y = 0, TargetX = 7, TargetY = -1 };
        var profile = CreateProfile();
        profile.EdgeExtendRounds = 1;
        profile.Rounds = 1;

        var result = await BeamSpotXyRunner.RunAsync(profile, io: io, findAxis: Axes);

        Assert.True(result.Ok, result.Message);
        Assert.Equal(7, result.BestX, 6);
        Assert.Equal(7, result.FinalX, 6);
        Assert.Contains(result.Scans[0].Points, p => Math.Abs(p.Position - 7) < 1e-9);
        Assert.False(result.Scans[0].AtEdge);
    }

    [Fact]
    public async Task OptionalThresholdStopsEarlyAndReportsWhy()
    {
        var io = new FakeIo { X = 0, Y = 0, TargetX = 3, TargetY = -2 };
        var profile = CreateProfile();
        profile.StopAtOrBelowUm = 22.5;

        var result = await BeamSpotXyRunner.RunAsync(profile, io: io, findAxis: Axes);

        Assert.True(result.Ok, result.Message);
        Assert.Single(result.Scans);
        Assert.True(result.Scans[0].EarlyStopped);
        Assert.Contains("早停", result.Message);
    }

    [Fact]
    public async Task RejectsSameAxisInsteadOfMovingItTwice()
    {
        var profile = CreateProfile();
        profile.YAxisName = profile.XAxisName;
        var io = new FakeIo();

        var result = await BeamSpotXyRunner.RunAsync(profile, io: io, findAxis: Axes);

        Assert.False(result.Ok);
        Assert.Contains("同一根轴", result.Message);
        Assert.Empty(io.Moves);
    }

    [Fact]
    public void StoreRoundTripsIndependentXAndYParameters()
    {
        var directory = Path.Combine(Path.GetTempPath(), "awg-xy-spot-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "BeamSpotXY.ini");
        try
        {
            var profile = CreateProfile();
            profile.Name = "XY标准方案";
            profile.XRange = 20;
            profile.YRange = 12;
            profile.YStep = 0.25;
            profile.Metric = BeamSpotXyMetric.MaxDiameter;
            profile.StopAtOrBelowUm = 0;
            profile.EdgeExtendRounds = 2;
            var store = new BeamSpotXyStore(path);
            store.Save(new[] { profile });

            var loaded = Assert.Single(store.Load());
            Assert.Equal(20, loaded.XRange);
            Assert.Equal(12, loaded.YRange);
            Assert.Equal(0.25, loaded.YStep);
            Assert.Equal(BeamSpotXyMetric.MaxDiameter, loaded.Metric);
            Assert.Equal(2, loaded.EdgeExtendRounds);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static BeamSpotXyProfile CreateProfile() => new()
    {
        Name = "测试方案",
        Enabled = true,
        XAxisName = "输入X",
        YAxisName = "输入Y",
        XRange = 4,
        XStep = 1,
        XSpeedPps = 500,
        YRange = 4,
        YStep = 1,
        YSpeedPps = 500,
        SettleMs = 0,
        Frames = 1,
        Metric = BeamSpotXyMetric.MeanDiameter,
        Rounds = 1,
        Tolerance = 0.1,
        EdgeExtendRounds = 0,
        TimeoutSeconds = 60
    };

    private sealed class FakeIo : IBeamSpotXyIo
    {
        public double X { get; set; }
        public double Y { get; set; }
        public double TargetX { get; set; }
        public double TargetY { get; set; }
        public List<(string Axis, double Target)> Moves { get; } = new();

        public Task MoveAxisToAsync(string axisName, double target, double speedPps, CancellationToken ct)
        {
            Moves.Add((axisName, target));
            if (axisName.Contains('X', StringComparison.OrdinalIgnoreCase))
                X = target;
            else
                Y = target;
            return Task.CompletedTask;
        }

        public Task<double?> ReadAxisPositionAsync(string axisName, CancellationToken ct)
            => Task.FromResult<double?>(axisName.Contains('X', StringComparison.OrdinalIgnoreCase) ? X : Y);

        public Task<BeamSpotXySample?> ReadSpotAsync(CancellationToken ct)
        {
            var dx = 20 + Math.Pow(X - TargetX, 2);
            var dy = 20 + Math.Pow(Y - TargetY, 2);
            return Task.FromResult<BeamSpotXySample?>(
                new BeamSpotXySample(dx, dy, 95, 95, 100, 0, 0));
        }
    }
}
