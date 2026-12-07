using BimyRevit.Services.Import;
using Xunit;

namespace BimyRevit.Tests;

public class WallDefaultsTests
{
    [Theory]
    [InlineData("concrete")]            // the app's placeholder for "unspecified"
    [InlineData("Concrete")]
    [InlineData("  concrete  ")]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void AWallNobodyChoseAMaterialForGetsRevitsDefault(string? payloadMaterialId)
        => Assert.True(WallDefaults.WantsRevitDefaultMaterial(payloadMaterialId));

    [Theory]
    [InlineData("brick")]
    [InlineData("timber")]
    [InlineData("concrete-block")]      // a real choice that merely starts the same
    [InlineData("reinforced-concrete")]
    public void AMaterialTheAppActuallyChoseIsKept(string payloadMaterialId)
        => Assert.False(WallDefaults.WantsRevitDefaultMaterial(payloadMaterialId));

    [Theory]
    [InlineData("Generic - 200mm")]
    [InlineData("Generic - 8\"")]
    [InlineData("generic - 300mm")]
    [InlineData("  Generic - 200mm")]
    public void GenericIsTheTypeToCopy(string name)
        => Assert.Equal(0, WallDefaults.BaseTypeRank(name));

    [Theory]
    [InlineData("Wall - Plan Partition")]
    [InlineData("Wall - Plan Exterior 2")]
    [InlineData("Exterior - Brick on CMU")]
    [InlineData("Interior - 138mm Partition (1-hr)")]
    [InlineData(null)]
    public void AnythingElseIsASecondChoice(string? name)
        => Assert.Equal(1, WallDefaults.BaseTypeRank(name));

    [Fact]
    public void PrefersGenericOverWhateverSortsFirstAlphabetically()
    {
        var template = new[] { "Exterior - Brick on CMU", "Generic - 200mm", "Wall - Plan Partition" };

        var chosen = template
            .OrderBy(WallDefaults.BaseTypeRank)
            .ThenBy(n => n, StringComparer.OrdinalIgnoreCase)
            .First();

        Assert.Equal("Generic - 200mm", chosen);
    }
}
