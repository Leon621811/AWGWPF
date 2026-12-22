using System.IO;
using AwgWpf.Coupling;

namespace AwgWpf.Tests;

public sealed class ParallelAlignFourPointTests
{
    private const double Deg = Math.PI / 180.0;

    [Fact]
    public void NewParallelAlignProfileDefaultsToFourPointGeometry()
    {
        var profile = ParallelAlignProfile.CreateDefault(1);
        Assert.Equal(ParallelAlignMeasureMode.FourPoint, profile.MeasureMode);
        Assert.True(profile.AutoCalibrateMatrix);
        Assert.Equal(1, profile.MatrixXX);
        Assert.Equal(1, profile.MatrixYY);
    }

    [Fact]
    public void PredictedHoverStaysOnTheNonContactSideOfTheHighestPoint()
    {
        const double baseZ = 1000;
        const double span = 1000;
        const double gap = 120;
        var slopeX = Math.Tan(0.4 * Deg);
        var slopeY = -Math.Tan(0.25 * Deg);

        // z(x,y)=base+slopeX*x+slopeY*y；四个 ±span 点里最小接触 Z 是最早接触点。
        var highest = ParallelAlignRunner.PredictHighestContactZ(baseZ, slopeX, slopeY, span);
        var hover = ParallelAlignRunner.PredictHoverZ(baseZ, slopeX, slopeY, span, gap);

        Assert.Equal(baseZ - span * (Math.Abs(slopeX) + Math.Abs(slopeY)), highest, 10);
        Assert.Equal(highest - gap, hover, 10);
        Assert.True(hover < highest, "本机接触方向为 Z 增大，悬停位必须小于最高接触点");
    }

    [Fact]
    public async Task NonZeroEmptyLoadDoesNotLookLikeOverpressure()
    {
        const double emptyLoad = 245.5;
        var absoluteReadings = new Queue<double?>(new double?[] { 248.5 });
        var moves = new List<double>();

        var relativeReader = ParallelAlignRunner.RelativeForceReader(
            _ => Task.FromResult(absoluteReadings.Dequeue()), emptyLoad);

        var result = await ParallelAlignRunner.ConvergeProbeAsync(
            (size, _, _) =>
            {
                moves.Add(size);
                return Task.FromResult((true, ""));
            },
            relativeReader,
            deltaStart: 0,
            force: 3,
            limit: 300,
            forceTol: 0.15,
            approachStep: 50,
            approachSpeedPps: 1000,
            pressSpeedPps: 500,
            settleMs: 15,
            maxTravel: 500,
            CancellationToken.None);

        Assert.True(result.Ok, result.Error);
        Assert.True(result.Converged, "245.5 空载 + 3kPa 应识别为 3kPa 增量");
        Assert.Equal(3, result.Delta, 6);
        Assert.Equal(new[] { 50.0 }, moves);
    }

    [Fact]
    public async Task CalibratedTwoByTwoMatrixConvergesInEightLightTouches()
    {
        var b = new[,] { { 1.25, 0.20 }, { 0.10, 0.95 } };
        var inv = Invert2(b);
        var profile = CreateProfile("矩阵测试-" + Guid.NewGuid().ToString("N"));
        profile.Rounds = 2;
        profile.AutoCalibrateMatrix = false;
        profile.MatrixXX = inv[0, 0];
        profile.MatrixXY = inv[0, 1];
        profile.MatrixYX = inv[1, 0];
        profile.MatrixYY = inv[1, 1];

        var calls = 0;
        var probe = MakeProbe(b, 0.40, -0.15, refCounter: () => calls++);
        var result = await ParallelAlignFourPointRunnerForTest(profile, probe);

        Assert.True(result.Success, result.Message);
        Assert.Equal(8, calls); // 首轮 4 点修正 + 第 2 轮 4 点复核
    }

    [Fact]
    public async Task OnlineCalibrationPersistsMatrixAndSecondRunUsesIt()
    {
        var key = "矩阵在线-" + Guid.NewGuid().ToString("N");
        var profile = CreateProfile(key);
        profile.Rounds = 3;
        profile.AutoCalibrateMatrix = true;
        ParallelAlignCalibrationHub.Clear(ParallelAlignCalibrationHub.KeyFor(profile));

        var b = new[,] { { 1.35, 0.30 }, { 0.20, 1.10 } };
        var firstCalls = 0;
        var first = await ParallelAlignFourPointRunnerForTest(
            profile, MakeProbe(b, 0.45, -0.12, () => firstCalls++));

        Assert.True(first.Success, first.Message);
        Assert.True(ParallelAlignCalibrationHub.TryGet(
            ParallelAlignCalibrationHub.KeyFor(profile), out var learned));
        Assert.True(learned.Samples >= 1);
        Assert.False(Math.Abs(learned.XY) < 1e-9 && Math.Abs(learned.YX) < 1e-9);

        profile.Rounds = 2;
        var secondCalls = 0;
        var second = await ParallelAlignFourPointRunnerForTest(
            profile, MakeProbe(b, 0.45, -0.12, () => secondCalls++));

        Assert.True(second.Success, second.Message);
        Assert.True(secondCalls <= 8, $"稳态应为 6~8 次轻触，实际 {secondCalls}");
        ParallelAlignCalibrationHub.Clear(ParallelAlignCalibrationHub.KeyFor(profile));
    }

    [Fact]
    public void StorePreservesApproachAndMatrixSettings()
    {
        var directory = Path.Combine(Path.GetTempPath(), "awg-align-matrix-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "ParallelAlign.ini");
        try
        {
            var store = new ParallelAlignStore(path);
            var profile = CreateProfile("存储测试");
            profile.ProbeApproachGapUm = 180;
            profile.ProbeApproachStepUm = 6;
            profile.MatrixXX = 1.1;
            profile.MatrixXY = -0.08;
            profile.MatrixYX = 0.04;
            profile.MatrixYY = 0.92;
            profile.AutoCalibrateMatrix = false;
            store.Save(new[] { profile });

            var loaded = Assert.Single(store.Load());
            Assert.Equal(180, loaded.ProbeApproachGapUm);
            Assert.Equal(6, loaded.ProbeApproachStepUm);
            Assert.Equal(1.1, loaded.MatrixXX);
            Assert.Equal(-0.08, loaded.MatrixXY);
            Assert.Equal(0.04, loaded.MatrixYX);
            Assert.Equal(0.92, loaded.MatrixYY);
            Assert.False(loaded.AutoCalibrateMatrix);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static Task<ParallelAlignPlanResult> ParallelAlignFourPointRunnerForTest(
        ParallelAlignProfile profile, ParallelAlignRunner.PlaneProbe probe)
        => ParallelAlignRunner.RunFourPointPlanAsync(profile, null, CancellationToken.None, probe);

    private static ParallelAlignProfile CreateProfile(string name) => new()
    {
        Name = name,
        Enabled = true,
        MeasureMode = ParallelAlignMeasureMode.FourPoint,
        TiltXAxisName = "ThetaX-" + name,
        TiltYAxisName = "ThetaY-" + name,
        ProbeSpanUm = 1000,
        ProbeForce = 3,
        ForceLimit = 60,
        ProbeForceTolerance = 0.15,
        TiltToleranceDeg = 0.02,
        MaxCorrectionDeg = 5,
        ProbeApproachGapUm = 120,
        ProbeApproachStepUm = 8,
        DwellMs = 100,
        TimeoutSeconds = 120,
        Rounds = 2
    };

    private static ParallelAlignRunner.PlaneProbe MakeProbe(
        double[,] b, double initialTiltX, double initialTiltY, Action refCounter)
        => (dx, dy, angleX, angleY, _) =>
        {
            refCounter();
            var tiltX = initialTiltX - (b[0, 0] * angleX + b[0, 1] * angleY);
            var tiltY = initialTiltY - (b[1, 0] * angleX + b[1, 1] * angleY);
            // 高差与倾斜角一致：tiltX = atan((Z(-d)-Z(+d))/(2d)) = -atan(dZ/dX)
            var slopeX = -Math.Tan(tiltX * Deg);
            var slopeY = -Math.Tan(tiltY * Deg);
            var z = 100 + slopeX * dx + slopeY * dy;
            return Task.FromResult((true, z, ""));
        };

    private static double[,] Invert2(double[,] m)
    {
        var det = m[0, 0] * m[1, 1] - m[0, 1] * m[1, 0];
        return new[,]
        {
            { m[1, 1] / det, -m[0, 1] / det },
            { -m[1, 0] / det, m[0, 0] / det }
        };
    }
}
