using BimyRevit.Models;
using BimyRevit.Services.Import;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// Where Revit looks for a room's walls. A house from a traced plan had its
/// walls start 150 mm above each level while the template looked at 0 mm, so
/// every room it placed was "not enclosed" and had no area.
/// </summary>
public class RoomComputationHeightTests
{
    private static RevitModel Storey(int storey, params (double BaseMm, double HeightMm)[] walls)
    {
        var model = new RevitModel();
        var i = 0;
        foreach (var (b, h) in walls)
            model.Walls.Add(new WallDto { Id = $"w{i++}", Storey = storey, BaseOffsetMm = b, HeightMm = h });
        return model;
    }

    [Fact]
    public void LiftsAPlaneThatRunsUnderWallsStandingOnTheSlab()
    {
        var model = Storey(0, (150, 2830), (150, 2830));
        Assert.Equal(1200, RoomComputationHeight.For(model, 0, currentMm: 0));
    }

    [Fact]
    public void KeepsATemplateValueThatAlreadyCutsEveryWall()
    {
        var model = Storey(0, (150, 2830));
        Assert.Null(RoomComputationHeight.For(model, 0, currentMm: 900));
    }

    [Fact]
    public void KeepsZeroForWallsThatStartBelowTheirLevel()
    {
        // Walls hung from -100 mm already pass through the level itself.
        var model = Storey(0, (-100, 3000));
        Assert.Null(RoomComputationHeight.For(model, 0, currentMm: 0));
    }

    [Fact]
    public void GoesBetweenTheWallsOfAStoreyTooShortForTheUsualHeight()
    {
        // A 1 m crawl space: 1200 mm would be above every wall.
        var model = Storey(0, (100, 900));
        var mm = RoomComputationHeight.For(model, 0, currentMm: 0);
        Assert.NotNull(mm);
        Assert.InRange(mm!.Value, 150, 950);
    }

    [Fact]
    public void ClearsTheHighestBaseOnTheStorey()
    {
        // One wall stands on a 1.3 m upstand: the plane has to cut it too.
        var model = Storey(0, (150, 2830), (1300, 1680));
        var mm = RoomComputationHeight.For(model, 0, currentMm: 0);
        Assert.NotNull(mm);
        Assert.InRange(mm!.Value, 1350, 2930);
    }

    [Fact]
    public void LooksOnlyAtItsOwnStorey()
    {
        var model = Storey(1, (150, 2830));
        Assert.Null(RoomComputationHeight.For(model, 0, currentMm: 0));
    }
}
