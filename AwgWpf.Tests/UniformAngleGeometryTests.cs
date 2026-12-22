using AwgWpf.Coupling;

namespace AwgWpf.Tests;

public sealed class UniformAngleGeometryTests
{
    [Fact]
    public void TargetDifferenceUsesOutputSeparationAndSpan()
    {
        var target = UniformAngleGeometry.CalculateTargetDifferenceDeg(35, 127, 1, 4);

        Assert.Equal(Math.Atan2(381, 35000) * 180 / Math.PI, target, 12);
        Assert.Equal(-target, UniformAngleGeometry.CalculateTargetDifferenceDeg(35, 127, 4, 1), 12);
    }

    [Theory]
    [InlineData(0, 127, 1, 4)]
    [InlineData(35, 0, 1, 4)]
    [InlineData(35, 127, 1, 1)]
    [InlineData(35, 127, 0, 4)]
    [InlineData(35, 127, 1, 5)]
    [InlineData(double.NaN, 127, 1, 4)]
    [InlineData(35, double.PositiveInfinity, 1, 4)]
    [InlineData(double.MaxValue, 127, 1, 4)]
    public void InvalidGeometryIsRejected(double spanMm, double spacingMicrons, int firstChannel, int lastChannel)
    {
        Assert.ThrowsAny<ArgumentException>(() =>
            UniformAngleGeometry.CalculateTargetDifferenceDeg(spanMm, spacingMicrons, firstChannel, lastChannel));
    }
}
