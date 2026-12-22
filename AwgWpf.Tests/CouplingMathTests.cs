using AwgWpf.Coupling;

namespace AwgWpf.Tests;

public sealed class CouplingMathTests
{
    [Fact]
    public void MedianUsesUpperMedianAndReturnsNaNForEmptyInput()
    {
        Assert.Equal(2, CouplingMath.Median(new[] { 3.0, 1.0, 2.0 }));
        Assert.Equal(3, CouplingMath.Median(new[] { 4.0, 1.0, 3.0, 2.0 }));
        Assert.True(double.IsNaN(CouplingMath.Median(Array.Empty<double>())));
    }

    [Fact]
    public void ParabolaVertexRespectsMaximumMinimumAndSpacing()
    {
        Assert.True(CouplingMath.TryVertex3(1, 4, 2, 5, 3, 4, maximize: true, out var maximum));
        Assert.Equal(2, maximum, 9);

        Assert.True(CouplingMath.TryVertex3(1, 1, 2, 0, 3, 1, maximize: false, out var minimum));
        Assert.Equal(2, minimum, 9);

        Assert.False(CouplingMath.TryVertex3(1, 1, 2, 0, 3, 1, maximize: true, out _));
        Assert.False(CouplingMath.TryVertex3(1, 4, 2, 5, 4, 4, maximize: true, out _));
    }
}
