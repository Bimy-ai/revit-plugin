using BimyRevit.Models;
using BimyRevit.Services.Import;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// Centring the plan on Revit's origin. The payload that prompted it sat 26 m
/// east and 37 m north of zero, which in Revit means the building opens off
/// screen. The risk in fixing it is doing the translation unevenly — moving
/// walls but not their doors, or moving a furniture type's mesh as well as its
/// placement — so these cases are mostly about what moves together.
/// </summary>
public class PlanCenteringTests
{
    private static double[] P(double x, double y) => new[] { x, y };

    private static RevitModel Square(double x, double y, double size = 1000) => new()
    {
        Walls =
        {
            new WallDto { Id = "w1", A = P(x, y), B = P(x + size, y) },
            new WallDto { Id = "w2", A = P(x + size, y), B = P(x + size, y + size) },
            new WallDto { Id = "w3", A = P(x + size, y + size), B = P(x, y + size) },
            new WallDto { Id = "w4", A = P(x, y + size), B = P(x, y) },
        },
    };

    [Fact]
    public void MovesTheBuildingsCentreOntoTheOrigin()
    {
        var model = Square(10_000, 20_000);

        var offset = PlanCentering.Center(model);

        Assert.Equal(-10_500, offset.Dx);
        Assert.Equal(-20_500, offset.Dy);
        Assert.Equal(new[] { -500.0, -500.0 }, model.Walls[0].A);
        Assert.Equal(new[] { 500.0, -500.0 }, model.Walls[0].B);
    }

    [Fact]
    public void LeavesABuildingThatIsAlreadyCentredAlone()
    {
        var model = Square(-500, -500);

        var offset = PlanCentering.Center(model);

        Assert.True(offset.IsNegligible);
        Assert.Equal(new[] { -500.0, -500.0 }, model.Walls[0].A);
    }

    [Fact]
    public void HasNothingToDoForAnEmptyPayload()
    {
        var model = new RevitModel();
        Assert.True(PlanCentering.Center(model).IsNegligible);
    }

    [Fact]
    public void MovesEverythingTheBuildingIsMadeOfByTheSameAmount()
    {
        var model = Square(10_000, 20_000);
        model.Grids.Add(new GridAxisDto { Name = "A", A = P(10_000, 20_000), B = P(11_000, 20_000) });
        model.Openings.Add(new OpeningDto { Id = "o1", HostWallId = "w1", Center = P(10_500, 20_000) });
        model.Floors.Add(new SlabDto
        {
            Id = "f1",
            Ring = new List<double[]> { P(10_000, 20_000), P(11_000, 20_000), P(11_000, 21_000) },
            Holes = new List<List<double[]>> { new() { P(10_400, 20_400), P(10_600, 20_400), P(10_600, 20_600) } },
            Slope = new SlabSlopeDto { RefMm = P(10_000, 20_000), Uphill = P(1, 0), Pitch = 0.02 },
        });
        model.Rooms.Add(new RoomDto
        {
            Id = "r1",
            Point = P(10_500, 20_500),
            Ring = new List<double[]> { P(10_000, 20_000), P(11_000, 20_000), P(11_000, 21_000) },
        });
        model.Furniture.Add(new FurnitureDto { Id = "fu1", TypeKey = "chair", At = P(10_500, 20_500) });

        PlanCentering.Center(model);

        Assert.Equal(new[] { -500.0, -500.0 }, model.Grids[0].A);
        Assert.Equal(new[] { 0.0, -500.0 }, model.Openings[0].Center);
        Assert.Equal(new[] { -500.0, -500.0 }, model.Floors[0].Ring[0]);
        Assert.Equal(new[] { -100.0, -100.0 }, model.Floors[0].Holes[0][0]);
        Assert.Equal(new[] { -500.0, -500.0 }, model.Floors[0].Slope!.RefMm);
        Assert.Equal(new[] { 0.0, 0.0 }, model.Rooms[0].Point);
        Assert.Equal(new[] { 0.0, 0.0 }, model.Furniture[0].At);
    }

    [Fact]
    public void LeavesDirectionsAndHeightsAlone()
    {
        var model = Square(10_000, 20_000);
        model.Storeys.Add(new StoreyDto { Index = 0, ElevationMm = 2900, HeightMm = 3000 });
        model.Floors.Add(new SlabDto
        {
            Id = "f1",
            Ring = new List<double[]> { P(10_000, 20_000), P(11_000, 20_000), P(11_000, 21_000) },
            ZOffsetMm = -200,
            Slope = new SlabSlopeDto { RefMm = P(10_000, 20_000), Uphill = P(0, 1), Pitch = 0.02 },
        });

        PlanCentering.Center(model);

        Assert.Equal(new[] { 0.0, 1.0 }, model.Floors[0].Slope!.Uphill);   // a direction
        Assert.Equal(-200, model.Floors[0].ZOffsetMm);
        Assert.Equal(2900, model.Storeys[0].ElevationMm);
    }

    [Fact]
    public void MovesACurvedWallsArcCentreWithIt()
    {
        var model = Square(10_000, 20_000);
        model.Walls[0].Arc = new WallArcDto { Center = P(10_500, 20_000), RMm = 500, Ccw = true };

        PlanCentering.Center(model);

        Assert.Equal(new[] { 0.0, -500.0 }, model.Walls[0].Arc!.Center);
    }

    [Fact]
    public void DoesNotLetAnArcCentreDragTheBoundingBox()
    {
        // A shallow bulge has its centre far from the wall; the building's
        // footprint is still the walls.
        var model = Square(-500, -500);
        model.Walls[0].Arc = new WallArcDto { Center = P(0, -900_000), RMm = 900_000, Ccw = true };

        Assert.True(PlanCentering.Center(model).IsNegligible);
    }

    [Fact]
    public void CentresOnTheWallsWhateverADerivedShapeSays()
    {
        // From a traced plan: the open living/kitchen room's ring had one
        // vertex 53 m west of a 17 m house. The house must still land centred,
        // and the stray room moves with it rather than steering it.
        var model = Square(2_000, 6_000, size: 17_000);
        model.Rooms.Add(new RoomDto
        {
            Id = "r1",
            Point = P(4_700, 11_000),
            Ring = new List<double[]> { P(-53_061, 6_700), P(19_000, 6_700), P(19_000, 13_500) },
        });

        var offset = PlanCentering.Center(model);

        Assert.Equal(-10_500, offset.Dx);
        Assert.Equal(-14_500, offset.Dy);
        Assert.Equal(new[] { -63_561.0, -7_800.0 }, model.Rooms[0].Ring[0]);
    }

    [Fact]
    public void CentresAModelWithoutWallsOnWhatItHas()
    {
        var model = new RevitModel();
        model.Floors.Add(new SlabDto
        {
            Id = "f1",
            Ring = new List<double[]> { P(10_000, 20_000), P(11_000, 20_000), P(11_000, 21_000), P(10_000, 21_000) },
        });

        var offset = PlanCentering.Center(model);

        Assert.Equal(-10_500, offset.Dx);
        Assert.Equal(-20_500, offset.Dy);
    }

    [Fact]
    public void MovesAPlacedSolidByItsAnchorOnly()
    {
        // The extrusion rings of an anchored solid are local to it, so moving
        // both would move it twice.
        var model = Square(10_000, 20_000);
        model.SolidElements.Add(new SolidElementDto
        {
            Id = "s1",
            Category = "stair",
            At = P(10_500, 20_500),
            Extrusions = new List<ExtrusionDto>
            {
                new() { Ring = new List<double[]> { P(0, 0), P(1000, 0), P(1000, 300) }, DzMm = 180 },
            },
        });

        PlanCentering.Center(model);

        Assert.Equal(new[] { 0.0, 0.0 }, model.SolidElements[0].At);
        Assert.Equal(new[] { 0.0, 0.0 }, model.SolidElements[0].Extrusions[0].Ring[0]);
    }

    [Fact]
    public void MovesAWorldFrameSolidByItsGeometry()
    {
        var model = Square(10_000, 20_000);
        model.SolidElements.Add(new SolidElementDto
        {
            Id = "s1",
            Category = "foundation",
            At = null,
            Extrusions = new List<ExtrusionDto>
            {
                new() { Ring = new List<double[]> { P(10_000, 20_000), P(11_000, 20_000), P(11_000, 20_300) }, DzMm = 500 },
            },
            Cylinders = new List<CylinderDto> { new() { Center = P(10_500, 20_500), RMm = 100, DzMm = 900 } },
        });

        PlanCentering.Center(model);

        Assert.Equal(new[] { -500.0, -500.0 }, model.SolidElements[0].Extrusions[0].Ring[0]);
        Assert.Equal(new[] { 0.0, 0.0 }, model.SolidElements[0].Cylinders[0].Center);
    }

    [Fact]
    public void MovesARoofsMeshInPlanButNotItsHeights()
    {
        var model = Square(10_000, 20_000);
        model.Roofs.Add(new RoofDto
        {
            Id = "r1",
            Ring = new List<double[]> { P(10_000, 20_000), P(11_000, 20_000), P(11_000, 21_000) },
            Mesh = new MeshDto
            {
                Positions = new List<double> { 10_000, 20_000, 0, 11_000, 20_000, 0, 10_500, 20_500, 1500 },
                Indices = new List<int> { 0, 1, 2 },
            },
        });

        PlanCentering.Center(model);

        Assert.Equal(new List<double> { -500, -500, 0, 500, -500, 0, 0, 0, 1500 }, model.Roofs[0].Mesh!.Positions);
    }

    [Fact]
    public void LeavesAFurnitureTypesOwnMeshWhereItIs()
    {
        // The type's mesh is local to each instance's frame; translating it
        // would move every chair twice.
        var model = Square(10_000, 20_000);
        model.FurnitureTypes.Add(new FurnitureTypeDto
        {
            Key = "chair",
            Parts = new List<FurnitureMeshPartDto>
            {
                new() { Positions = new List<double> { 0, 0, 0, 400, 0, 0, 0, 400, 0 }, Indices = new List<int> { 0, 1, 2 } },
            },
        });

        PlanCentering.Center(model);

        Assert.Equal(new List<double> { 0, 0, 0, 400, 0, 0, 0, 400, 0 }, model.FurnitureTypes[0].Parts[0].Positions);
    }

    [Fact]
    public void SurvivesAPayloadWithMalformedPoints()
    {
        var model = new RevitModel
        {
            Walls =
            {
                new WallDto { Id = "w1", A = new[] { 1000.0 }, B = null! },
                new WallDto { Id = "w2", A = P(10_000, 20_000), B = P(11_000, 20_000) },
            },
        };

        var offset = PlanCentering.Center(model);

        Assert.Equal(-10_500, offset.Dx);
        Assert.Equal(new[] { 1000.0 }, model.Walls[0].A);   // untouched, not crashed
    }
}
