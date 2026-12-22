using System.IO;
using AwgWpf.Coupling;

namespace AwgWpf.Tests;

public sealed class ParallelAlignThetaYTests
{
    private const double Deg = Math.PI / 180.0;

    [Fact]
    public void AsymmetricPeakFitFindsOffCentreParallelAngle()
    {
        const double truePeak = 0.32;
        const double leftSlope = 14.0;
        const double rightSlope = 6.0;
        var samples = new List<(double Angle, double Z)>();
        foreach (var angle in new[] { -1.2, -0.8, -0.4, 0.0, 0.4, 0.8, 1.2 })
        {
            var depth = 200.0
                        - leftSlope * Math.Max(0, truePeak - angle)
                        - rightSlope * Math.Max(0, angle - truePeak);
            samples.Add((angle, depth));
        }

        var fit = ParallelAlignRunner.TryFitThetaYDepthPeak(samples);

        Assert.NotNull(fit);
        Assert.InRange(fit!.Angle, truePeak - 0.006, truePeak + 0.006);
        Assert.InRange(fit.LeftSlopeUmPerDegree, leftSlope - 0.2, leftSlope + 0.2);
        Assert.InRange(fit.RightSlopeUmPerDegree, rightSlope - 0.2, rightSlope + 0.2);
        Assert.True(fit.Asymmetry > 0.35, "左支更陡应估计出旋转中心偏向一侧");
    }

    [Fact]
    public void ShallowValleyIsRejectedBecauseSingleAxisMethodOnlyAcceptsDeepestPeak()
    {
        var samples = Enumerable.Range(-3, 7)
            .Select(i => (Angle: i * 0.25, Z: 100 + 12 * Math.Pow(i * 0.25, 2)))
            .ToList();

        var fit = ParallelAlignRunner.TryFitThetaYDepthPeak(samples);

        Assert.Null(fit);
    }

    [Fact]
    public void OffCentreRotationEnvelopeIncludesHorizontalAndVerticalPivotOffsets()
    {
        var profile = MakeProfile("包络");
        profile.ThetaYPivotOffsetXUm = 1000;
        profile.ThetaYPivotOffsetZUm = 2000;
        profile.ThetaYContactHalfLengthUm = 2000;
        profile.MaxAngleDegrees = 5;

        var r = profile.MaxAngleDegrees * Deg;
        var expected = (1000.0 + 2000.0) * Math.Sin(r) + 2000.0 * (1 - Math.Cos(r));

        Assert.Equal(3000, profile.ThetaYEffectiveRadiusUm, 10);
        Assert.Equal(expected, profile.ThetaYSafeRotationEnvelopeUm, 9);
        Assert.True(profile.ThetaYSafeRotationEnvelopeUm > 250,
            "偏心 3mm、5° 时必须额外留出足够的回转卸力行程");
        var options = ParallelAlignOptions.FromProfile(profile, profile.ThetaAxisName);
        Assert.Equal(expected, options.RotationEnvelopeUm, 9);
        Assert.Equal(1000, options.PivotOffsetXUm);
        Assert.Equal(2000, options.ContactHalfLengthUm);
    }

    [Fact]
    public void ProfileStorePreservesThetaYPivotAndMatchingMode()
    {
        var directory = Path.Combine(Path.GetTempPath(), "awg-thetay-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var store = new ParallelAlignStore(Path.Combine(directory, "ParallelAlign.ini"));
            var profile = MakeProfile("保存");
            profile.ThetaYPivotOffsetXUm = -650;
            profile.ThetaYPivotOffsetZUm = 1800;
            profile.ThetaYContactHalfLengthUm = 2400;
            store.Save(new[] { profile });

            var loaded = Assert.Single(store.Load());
            Assert.Equal(ParallelAlignMeasureMode.ThetaYDepthPeak, loaded.MeasureMode);
            Assert.Equal(-650, loaded.ThetaYPivotOffsetXUm);
            Assert.Equal(1800, loaded.ThetaYPivotOffsetZUm);
            Assert.Equal(2400, loaded.ThetaYContactHalfLengthUm);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public async Task DedicatedPlanFindsAndVerifiesOffCentreDeepestPoint()
    {
        var profile = MakeProfile("单轴");
        profile.HalfAngleDegrees = 1.0;
        profile.MaxAngleDegrees = 2.0;
        profile.Points = 5;
        var calls = 0;
        const double peak = -0.27;

        var result = await ParallelAlignRunner.RunThetaYDepthPeakPlanAsync(
            profile,
            measureForAxis: _ =>
                (angle, _) =>
                {
                    calls++;
                    var depth = 300
                                - 16 * Math.Max(0, peak - angle)
                                - 7 * Math.Max(0, angle - peak);
                    return Task.FromResult((true, depth, ""));
                });

        Assert.True(result.Success, result.Message);
        var axis = Assert.Single(result.Axes);
        Assert.InRange(axis.AngleAfter, peak - 0.02, peak + 0.02);
        Assert.InRange(calls, 10, 12); // 粗扫 5 + 细扫 5 + 峰值复核
    }

    private static ParallelAlignProfile MakeProfile(string name) => new()
    {
        Name = name,
        Enabled = true,
        MeasureMode = ParallelAlignMeasureMode.ThetaYDepthPeak,
        SensorName = "压力",
        ZAxisName = "输入Z",
        ThetaAxisName = "输入θY",
        TargetForce = 3,
        ForceLimit = 60,
        HalfAngleDegrees = 1,
        Points = 5,
        MaxAngleDegrees = 3
    };
}
