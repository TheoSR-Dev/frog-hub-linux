using FrogHub.Services;
using Xunit;

namespace FrogHub.Tests;

public class RadialMathTests
{
    [Fact]
    public void ComputeHoveredSector_InsideCenterDeadzone_ReturnsMinusOne()
    {
        var sector = RadialMath.ComputeHoveredSector(510, 510, 500, 500, 1.0, 1.0, 5);
        Assert.Equal(-1, sector);
        Assert.True(RadialMath.IsPointInsideCenterHub(510, 510, 500, 500, 1.0, 1.0));
    }

    [Theory]
    [InlineData(500, 400, 0)] // top = sector 0
    [InlineData(600, 500, 1)] // right = sector 1
    [InlineData(550, 590, 2)] // bottom-right = sector 2
    [InlineData(450, 590, 3)] // bottom-left = sector 3
    public void ComputeHoveredSector_FiveItems_MapsDirectionsCorrectly(int x, int y, int expected)
    {
        var sector = RadialMath.ComputeHoveredSector(x, y, 500, 500, 1.0, 1.0, 5);
        Assert.Equal(expected, sector);
    }

    [Fact]
    public void ComputeClampedTopLeft_NearEdge_ClampsInsideWorkArea()
    {
        var (left, top) = RadialMath.ComputeClampedTopLeft(10, 10, 360, 360, 0, 0, 1920, 1040);
        Assert.Equal(0, left);
        Assert.Equal(0, top);
    }
}
