using System.IO;
using AwgWpf.Coupling;

namespace AwgWpf.Tests;

public sealed class ParallelAlignDepthTests
{
    [Fact]
    public async Task DepthScanSkipsDuplicateBaselinePressAndPublishesCurve()
    {
        ParallelAlignCurveHub.Clear();
        var profile = new ParallelAlignProfile
        {
            Name = "深度测试",
            MeasureMode = ParallelAlignMeasureMode.Depth,
            TargetForce = 10,
            ForceLimit = 60,
            HalfAngleDegrees = 0.5,
            Points = 5,
            DwellMs = 100,
            DepthDoublePass = false
        };
        var options = ParallelAlignOptions.FromProfile(profile, "输入θY");
        var calls = 0;

        var result = await ParallelAlignRunner.AlignAsync(options, measureAt: (angle, _) =>
        {
            Interlocked.Increment(ref calls);
            var z = 100 - 20 * angle * angle; // 0° 是唯一峰值；扫描 ±0.5° 时变化 5μm
            return Task.FromResult((true, z, ""));
        });

        Assert.True(result.Success, result.Message);
        Assert.Equal(0, result.AngleAfter, 6);
        // 粗扫 5 + 细扫 5；不再额外压一次起点基准
        Assert.Equal(10, calls);

        var curve = Assert.IsType<ParallelAlignCurve>(ParallelAlignCurveHub.Last);
        Assert.Equal("压入深度", curve.ValueName);
        Assert.Equal("μm", curve.ValueUnit);
        Assert.Equal(5, curve.Count);
        Assert.Equal(0, curve.BestAngle, 6);
        Assert.False(curve.IsMinimum); // 100 - 20θ² 是峰
    }

    [Fact]
    public async Task OptionalDepthDoublePassDoublesSamplesForCreepRejection()
    {
        var profile = new ParallelAlignProfile
        {
            Name = "深度双向",
            MeasureMode = ParallelAlignMeasureMode.Depth,
            TargetForce = 10,
            ForceLimit = 60,
            HalfAngleDegrees = 0.5,
            Points = 5,
            DwellMs = 100,
            DepthDoublePass = true
        };
        var options = ParallelAlignOptions.FromProfile(profile, "输入θY");
        var calls = 0;

        var result = await ParallelAlignRunner.AlignAsync(options, measureAt: (angle, _) =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult((true, 100 - 20 * angle * angle, ""));
        });

        Assert.True(result.Success, result.Message);
        Assert.Equal(20, calls); // 粗扫 10 + 细扫 10
    }

    [Fact]
    public void ProfileStorePreservesDepthDoublePass()
    {
        var directory = Path.Combine(Path.GetTempPath(), "awg-align-depth-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "ParallelAlign.ini");
        try
        {
            var store = new ParallelAlignStore(path);
            var profile = ParallelAlignProfile.CreateDefault(1);
            profile.DepthDoublePass = true;
            store.Save(new[] { profile });

            var loaded = Assert.Single(store.Load());
            Assert.True(loaded.DepthDoublePass);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
