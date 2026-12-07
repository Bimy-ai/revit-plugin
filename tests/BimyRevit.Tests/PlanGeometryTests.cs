using BimyRevit.Services.Import;
using Xunit;
using static BimyRevit.Services.Import.PlanGeometry;

namespace BimyRevit.Tests;

/// <summary>
/// The ring and arc arithmetic every slab, roof, hole and curved wall goes
/// through. A reversed hole or an arc bulging the long way round is invisible
/// in a plan view and obvious in 3D, which is exactly the kind of mistake worth
/// pinning down here rather than in Revit.
/// </summary>
public class PlanGeometryTests
{
    private static double[] P(double x, double y) => new[] { x, y };

    private static readonly List<double[]> SquareCcw = new()
    {
        P(0, 0), P(1000, 0), P(1000, 1000), P(0, 1000),
    };

    private static readonly List<double[]> SquareCw = new()
    {
        P(0, 0), P(0, 1000), P(1000, 1000), P(1000, 0),
    };

    // ── Winding ─────────────────────────────────────────────────────────────

    [Fact]
    public void LeavesACounterClockwiseOuterRingAlone()
    {
        var ring = CleanRing(SquareCcw, counterClockwise: true);
        Assert.Equal(4, ring.Count);
        Assert.Equal(new PlanPoint(0, 0), ring[0]);
        Assert.Equal(new PlanPoint(1000, 0), ring[1]);
        Assert.True(SignedArea(ring) > 0);
    }

    [Fact]
    public void TurnsAClockwiseRingIntoACounterClockwiseOne()
    {
        var ring = CleanRing(SquareCw, counterClockwise: true);
        Assert.True(SignedArea(ring) > 0);
        Assert.Equal(4, ring.Count);
    }

    [Fact]
    public void WindsHolesTheOtherWay()
    {
        var hole = CleanRing(SquareCcw, counterClockwise: false);
        Assert.True(SignedArea(hole) < 0);
    }

    [Fact]
    public void MeasuresArea()
    {
        // 1 m square, in millimetres.
        Assert.Equal(1_000_000, SignedArea(CleanRing(SquareCcw)), 6);
        Assert.Equal(-1_000_000, SignedArea(CleanRing(SquareCcw, counterClockwise: false)), 6);
    }

    // ── Clean-up ────────────────────────────────────────────────────────────

    [Fact]
    public void MergesRepeatedCorners()
    {
        var ring = CleanRing(new List<double[]>
        {
            P(0, 0), P(0, 0), P(1000, 0), P(1000, 0), P(1000, 1000), P(0, 1000),
        });
        Assert.Equal(4, ring.Count);
    }

    [Fact]
    public void MergesCornersThatDifferBySubMillimetreNoise()
    {
        var ring = CleanRing(new List<double[]>
        {
            P(0, 0), P(0.5, 0), P(1000, 0), P(1000, 1000), P(0, 1000),
        });
        Assert.Equal(4, ring.Count);
    }

    [Fact]
    public void DropsAnExplicitClosingPoint()
    {
        var ring = CleanRing(new List<double[]>
        {
            P(0, 0), P(1000, 0), P(1000, 1000), P(0, 1000), P(0, 0),
        });
        Assert.Equal(4, ring.Count);
    }

    [Fact]
    public void IgnoresEntriesThatArentPoints()
    {
        var ring = CleanRing(new List<double[]>
        {
            P(0, 0), new[] { 500.0 }, P(1000, 0), null!, P(1000, 1000), P(0, 1000),
        });
        Assert.Equal(4, ring.Count);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void RefusesARingWithFewerThanThreeCorners(int count)
    {
        var ring = Enumerable.Range(0, count).Select(i => P(i * 1000, 0)).ToList();
        Assert.Empty(CleanRing(ring));
    }

    [Fact]
    public void RefusesARingThatCollapsesOntoOnePoint()
    {
        // Three points inside the merge tolerance of each other: a ring on paper,
        // nothing on the ground.
        Assert.Empty(CleanRing(new List<double[]> { P(0, 0), P(0.2, 0), P(0, 0.2) }));
    }

    [Fact]
    public void RefusesANullRing() => Assert.Empty(CleanRing(null));

    // ── Arcs ────────────────────────────────────────────────────────────────

    [Fact]
    public void BulgesACounterClockwiseArcTheShortWay()
    {
        var mid = ArcMidpoint(P(1000, 0), P(0, 1000), P(0, 0), 1000, ccw: true);
        Assert.NotNull(mid);
        Assert.Equal(707.1, mid!.Value.X, 1);
        Assert.Equal(707.1, mid.Value.Y, 1);
    }

    [Fact]
    public void BulgesTheSameArcTheOtherWayWhenTheDirectionSaysSo()
    {
        // Same endpoints, ccw = false: the three-quarter turn the user drew.
        var mid = ArcMidpoint(P(1000, 0), P(0, 1000), P(0, 0), 1000, ccw: false);
        Assert.NotNull(mid);
        Assert.Equal(-707.1, mid!.Value.X, 1);
        Assert.Equal(-707.1, mid.Value.Y, 1);
    }

    [Fact]
    public void PutsAHalfTurnsMidpointOnTheAxis()
    {
        var mid = ArcMidpoint(P(1000, 0), P(-1000, 0), P(0, 0), 1000, ccw: true);
        Assert.NotNull(mid);
        Assert.Equal(0, mid!.Value.X, 6);
        Assert.Equal(1000, mid.Value.Y, 6);
    }

    [Fact]
    public void RefusesAFullCircle()
        => Assert.Null(ArcMidpoint(P(1000, 0), P(1000, 0), P(0, 0), 1000, ccw: true));

    [Fact]
    public void RefusesAnArcWithNoRadius()
        => Assert.Null(ArcMidpoint(P(1000, 0), P(0, 1000), P(0, 0), 0, ccw: true));

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RefusesAnArcMissingAPoint(bool missingCenter)
        => Assert.Null(missingCenter
            ? ArcMidpoint(P(1000, 0), P(0, 1000), null, 1000, ccw: true)
            : ArcMidpoint(new[] { 1000.0 }, P(0, 1000), P(0, 0), 1000, ccw: true));

    [Fact]
    public void KeepsTheMidpointOnTheCircle()
    {
        var mid = ArcMidpoint(P(3000, 1000), P(1000, 3000), P(1000, 1000), 2000, ccw: true);
        Assert.NotNull(mid);
        Assert.Equal(2000, Distance(new PlanPoint(1000, 1000), mid!.Value), 6);
    }

    [Fact]
    public void TheMillimetreToleranceMatchesTheRevitOne()
        => Assert.Equal(MinEdgeFt * MmPerFoot, MinEdgeMm, 12);
}
