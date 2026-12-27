using BimyRevit.Models;
using BimyRevit.Services.Import;
using Xunit;

namespace BimyRevit.Tests;

public class WallLayersTests
{
    private static TypeLayerDto L(string f, double mm, string? m = null) =>
        new() { Function = f, ThicknessMm = mm, MaterialId = m };

    [Fact]
    public void AWallDrawnThinnerThanItsTypeDiffers()
    {
        // Courtyard Residences: 129 mm walls, a type of one 500 mm layer.
        Assert.True(WallLayers.Differs(129, new[] { L("Structure", 500) }));
    }

    [Fact]
    public void AWallAsThickAsItsTypeDoesNot()
    {
        Assert.False(WallLayers.Differs(130, new[] { L("Finish", 15), L("Structure", 100), L("Finish", 15) }));
        Assert.False(WallLayers.Differs(132, new[] { L("Structure", 130) }));
    }

    [Fact]
    public void NothingToCompareIsNoDifference()
    {
        Assert.False(WallLayers.Differs(0, new[] { L("Structure", 500) }));
        Assert.False(WallLayers.Differs(129, null));
        Assert.False(WallLayers.Differs(129, new[] { L("Membrane", 0) }));
    }

    [Fact]
    public void TheCoreTakesUpTheDifference()
    {
        var fit = WallLayers.Fit(new[] { L("Finish", 15, "plaster"), L("Structure", 300, "brick"),
            L("Membrane", 0), L("Insulation", 100, "wool") }, 250);
        Assert.Equal(new double[] { 15, 135, 0, 100 }, fit.Select(l => l.ThicknessMm));
        Assert.Equal(new[] { "plaster", "brick", null, "wool" }, fit.Select(l => l.MaterialId));
        Assert.Equal(250, WallLayers.Total(fit));
    }

    [Fact]
    public void ASingleLayerBecomesTheWall()
    {
        var fit = WallLayers.Fit(new[] { L("Structure", 500, "concrete") }, 130);
        Assert.Equal(130, Assert.Single(fit).ThicknessMm);
    }

    [Fact]
    public void LayersShrinkTogetherWhenTheCoreCannot()
    {
        var fit = WallLayers.Fit(new[] { L("Finish", 60), L("Structure", 80), L("Finish", 60) }, 100);
        Assert.Equal(new double[] { 30, 40, 30 }, fit.Select(l => l.ThicknessMm));
    }

    [Fact]
    public void FitLeavesTheTypeAlone()
    {
        var layers = new[] { L("Structure", 500) };
        WallLayers.Fit(layers, 130);
        Assert.Equal(500, layers[0].ThicknessMm);
    }
}
