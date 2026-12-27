using BimyRevit.Services.Ifc;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// Revit's IFC importer names a second material made of one IFC material by
/// appending the IFC entity id ("White render 6987"). The tidy-up must find
/// exactly those, and not a material whose own name ends in a number.
/// </summary>
public class MaterialTidyTests
{
    [Theory]
    [InlineData("White render 6987", "White render")]
    [InlineData("Concrete, Cast-in-Place gray 22572", "Concrete, Cast-in-Place gray")]
    [InlineData("Level 1 · Floor 2 77", "Level 1 · Floor 2")]
    [InlineData("White render", null)]
    [InlineData("Steel S235", null)]
    [InlineData("1234", null)]
    public void KnowsTheNameTheImporterAppendedAnIdTo(string name, string? plain)
        => Assert.Equal(plain, MaterialTidy.PlainName(name));
}
