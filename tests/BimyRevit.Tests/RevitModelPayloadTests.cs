using BimyRevit.Models;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// The `bimy-revit-model/1` contract as this side reads it. The payload is
/// written by the app (bim-frontend lib/ifc/revitModel.js) and the two repos
/// agree by convention only, so these cases are the client half of that
/// agreement: field names, units, and the shapes that must survive a server
/// that omits things.
/// </summary>
public class RevitModelPayloadTests
{
    /// <summary>A small but complete building, in the payload's own spelling.</summary>
    private const string Payload = """
        {
          "schema": "bimy-revit-model/1",
          "project": { "id": "507f1f77bcf86cd799439011", "name": "Hillside House" },
          "generatedAt": "2026-12-07T10:00:00.000Z",
          "location": { "latitude": 52.37, "longitude": 4.9, "address": "Keizersgracht 1" },
          "storeys": [
            { "index": 0, "name": "Ground floor", "elevationMm": 0, "heightMm": 2900 },
            { "index": 1, "name": "First floor", "elevationMm": 2900, "heightMm": 2700 }
          ],
          "grids": [ { "name": "A", "a": [0, 0], "b": [12000, 0] } ],
          "materials": [
            { "id": "m1", "name": "Brick, Common", "color": "#b05a3c", "category": "Masonry", "transparency": 0 }
          ],
          "elementTypes": [
            {
              "id": "t1", "category": "wall", "name": "Brick cavity 300", "totalThicknessMm": 300,
              "layers": [
                { "function": "Finish", "materialId": "m1", "thicknessMm": 100 },
                { "function": "Insulation", "materialId": null, "thicknessMm": 50 },
                { "function": "Structure", "materialId": "m1", "thicknessMm": 150 }
              ]
            },
            { "id": "t2", "category": "door", "name": "Door 900×2100", "widthMm": 900, "heightMm": 2100, "sillMm": 0 }
          ],
          "walls": [
            {
              "id": "w1", "storey": 0, "a": [0, 0], "b": [6000, 0], "thicknessMm": 300,
              "heightMm": 2900, "baseOffsetMm": 0, "baseline": 1, "kind": "structural",
              "typeId": "t1", "materialId": "m1", "name": "South wall", "guid": "g-w1"
            },
            {
              "id": "w2", "storey": 0, "a": [6000, 0], "b": [6000, 6000], "thicknessMm": 300,
              "heightMm": 2900, "baseline": -1, "kind": "partition",
              "arc": { "center": [6000, 3000], "rMm": 3000, "ccw": true }
            }
          ],
          "openings": [
            {
              "id": "o1", "hostWallId": "w1", "storey": 0, "kind": "door", "center": [2000, 0],
              "widthMm": 900, "heightMm": 2100, "sillMm": 0, "flipHand": true, "flipFacing": false,
              "typeId": "t2", "guid": "g-o1"
            },
            { "id": "o2", "hostWallId": "w1", "storey": 0, "kind": "opening", "unfilled": true,
              "center": [4000, 0], "widthMm": 1200, "heightMm": 1400, "sillMm": 900 }
          ],
          "floors": [
            {
              "id": "f1", "storey": 0, "ring": [[0,0],[6000,0],[6000,6000],[0,6000]],
              "holes": [[[2000,2000],[3000,2000],[3000,3000],[2000,3000]]],
              "zOffsetMm": -200, "thicknessMm": 200, "typeId": null, "materialId": "m1",
              "slope": { "refMm": [0,0], "uphill": [1,0], "pitch": 0.02 }
            }
          ],
          "ceilings": [ { "id": "c1", "storey": 0, "ring": [[0,0],[6000,0],[6000,6000],[0,6000]], "zOffsetMm": 2600, "thicknessMm": 100 } ],
          "roofs": [
            {
              "id": "r1", "storey": 1, "shape": "gable", "ring": [[-300,-300],[6300,-300],[6300,6300],[-300,6300]],
              "pitchDeg": 35, "overhangMm": 300, "thicknessMm": 250, "zOffsetMm": 2700,
              "slopedEdges": [true, false, true, false], "nativeEligible": true,
              "mesh": { "positions": [0,0,0, 1000,0,0, 0,1000,500], "indices": [0,1,2] }
            }
          ],
          "solidElements": [
            {
              "id": "s1", "storey": 0, "category": "stair", "at": [1000, 1000], "zOffsetMm": 0,
              "rotationDeg": 90,
              "extrusions": [ { "ring": [[0,0],[1000,0],[1000,300],[0,300]], "holes": [], "z0Mm": 0, "dzMm": 180 } ],
              "cylinders": [ { "center": [0,0], "rMm": 40, "z0Mm": 0, "dzMm": 900 } ]
            }
          ],
          "furnitureTypes": [
            {
              "key": "chair/oak", "name": "Oak chair", "category": "furniture",
              "parts": [ { "color": "#8a5a2b", "opacity": 1, "positions": [0,0,0, 400,0,0, 0,400,0], "indices": [0,1,2] } ],
              "box": { "wMm": 450, "dMm": 450, "hMm": 900 }
            }
          ],
          "furniture": [
            {
              "id": "fu1", "typeKey": "chair/oak", "storey": 0, "at": [1500, 1500], "zOffsetMm": 0,
              "up": [0,0,1], "right": [1,0,0], "scale": 1, "name": "Chair"
            }
          ],
          "rooms": [
            { "id": "rm1", "storey": 0, "name": "Living", "number": "01", "point": [3000, 3000],
              "ring": [[0,0],[6000,0],[6000,6000],[0,6000]], "heightMm": 2600 }
          ],
          "unhandled": [ { "shape": "torus", "kind": "ornament", "count": 2 } ],
          "stats": { "walls": 2, "floors": 1, "ceilings": 1, "roofs": 1, "rooms": 1 }
        }
        """;

    private static RevitModel Parsed() => Assert.IsType<RevitModel>(RevitModel.Parse(Payload));

    [Fact]
    public void ReadsTheBuilding()
    {
        var model = Parsed();

        Assert.Equal(RevitModel.ExpectedSchema, model.Schema);
        Assert.Null(model.Fallback);
        Assert.Equal("Hillside House", model.Project.Name);
        Assert.Equal("507f1f77bcf86cd799439011", model.Project.Id);
        Assert.Equal(52.37, model.Location!.Latitude);
        Assert.Equal("Keizersgracht 1", model.Location.Address);
        Assert.Equal(2, model.Storeys.Count);
        Assert.Equal(2900, model.Storeys[1].ElevationMm);
        Assert.Equal(2, model.Stats["walls"]);
    }

    [Fact]
    public void ReadsAWallWithItsDrawnReferenceLine()
    {
        var wall = Parsed().Walls[0];

        Assert.Equal("w1", wall.Id);
        Assert.Equal(new[] { 0.0, 0.0 }, wall.A);
        Assert.Equal(new[] { 6000.0, 0.0 }, wall.B);
        Assert.Equal(300, wall.ThicknessMm);
        Assert.Equal(1, wall.Baseline);           // exterior face — the line the user drew
        Assert.Equal("structural", wall.Kind);
        Assert.Equal("g-w1", wall.Guid);
        Assert.Null(wall.Arc);
    }

    [Fact]
    public void ReadsACurvedWallsArc()
    {
        var arc = Parsed().Walls[1].Arc;

        Assert.NotNull(arc);
        Assert.Equal(new[] { 6000.0, 3000.0 }, arc!.Center);
        Assert.Equal(3000, arc.RMm);
        Assert.True(arc.Ccw);
    }

    [Fact]
    public void ReadsOpeningsIncludingThePlainHoles()
    {
        var model = Parsed();

        var door = model.Openings[0];
        Assert.Equal("door", door.Kind);
        Assert.Equal("w1", door.HostWallId);
        Assert.Equal(new[] { 2000.0, 0.0 }, door.Center);
        Assert.True(door.FlipHand);
        Assert.False(door.FlipFacing);
        Assert.False(door.Unfilled);

        var hole = model.Openings[1];
        Assert.True(hole.Unfilled);
        Assert.Equal(900, hole.SillMm);
    }

    [Fact]
    public void ReadsALayeredTypeOutermostFirst()
    {
        var type = Parsed().ElementTypes[0];
        var layers = Assert.IsType<List<TypeLayerDto>>(type.Layers);

        Assert.Equal("wall", type.Category);
        Assert.Equal(300, type.TotalThicknessMm);
        Assert.Equal(new[] { "Finish", "Insulation", "Structure" }, layers.Select(l => l.Function));
        Assert.Equal(300, layers.Sum(l => l.ThicknessMm));
        Assert.Null(layers[1].MaterialId);   // <By Category>, not a crash
    }

    [Fact]
    public void ReadsASlabWithItsHolesAndSlope()
    {
        var floor = Parsed().Floors[0];

        Assert.Equal(4, floor.Ring.Count);
        Assert.Single(floor.Holes);
        Assert.Equal(4, floor.Holes[0].Count);
        Assert.Equal(-200, floor.ZOffsetMm);     // underside, below the level
        Assert.Equal(0.02, floor.Slope!.Pitch);  // rise over run, not degrees
        Assert.Equal(new[] { 1.0, 0.0 }, floor.Slope.Uphill);
        Assert.Null(floor.TypeId);
    }

    [Fact]
    public void ReadsARoofsPerEdgeSlopeVerdict()
    {
        var roof = Parsed().Roofs[0];

        Assert.True(roof.NativeEligible);
        Assert.Equal(new[] { true, false, true, false }, roof.SlopedEdges);
        Assert.Equal(35, roof.PitchDeg);          // degrees here; the factory takes the tangent
        Assert.Equal(4, roof.Ring.Count);
        Assert.Equal(9, roof.Mesh!.Positions.Count);
        Assert.Equal(new[] { 0, 1, 2 }, roof.Mesh.Indices);
    }

    [Fact]
    public void ReadsSolidsAndPlacedObjects()
    {
        var model = Parsed();

        var stair = model.SolidElements[0];
        Assert.Equal("stair", stair.Category);
        Assert.Equal(new[] { 1000.0, 1000.0 }, stair.At);
        Assert.Equal(90, stair.RotationDeg);
        Assert.Equal(180, stair.Extrusions[0].DzMm);
        Assert.Equal(40, stair.Cylinders[0].RMm);

        var chair = model.Furniture[0];
        Assert.Equal("chair/oak", chair.TypeKey);
        Assert.Equal(1, chair.Scale);
        Assert.Equal(new[] { 0.0, 0.0, 1.0 }, chair.Up);
        Assert.Equal("Oak chair", model.FurnitureTypes[0].Name);
        Assert.Equal(900, model.FurnitureTypes[0].Box!.HMm);
    }

    [Fact]
    public void ReadsRoomsAndWhatTheSerializerCouldNotExpress()
    {
        var model = Parsed();

        Assert.Equal("Living", model.Rooms[0].Name);
        Assert.Equal("01", model.Rooms[0].Number);
        Assert.Equal(new[] { 3000.0, 3000.0 }, model.Rooms[0].Point);
        Assert.Equal(2, model.Unhandled[0].Count);
        Assert.Equal("ornament", model.Unhandled[0].Kind);
    }

    [Fact]
    public void ReadsTheFallbackMarkerAnImportedProjectGets()
    {
        var model = RevitModel.Parse("""{"fallback":"revit-ifc"}""")!;

        Assert.Equal("revit-ifc", model.Fallback);
        Assert.Null(model.Schema);
        Assert.Empty(model.Walls);
    }

    [Fact]
    public void TreatsAnAbsentSectionAsAnEmptyOne()
    {
        var model = RevitModel.Parse("""{"schema":"bimy-revit-model/1"}""")!;

        Assert.Empty(model.Storeys);
        Assert.Empty(model.Walls);
        Assert.Empty(model.Rooms);
        Assert.Empty(model.Stats);
        Assert.NotNull(model.Project);
        Assert.Null(model.Location);
    }

    [Fact]
    public void TreatsASpelledOutNullSectionAsAnEmptyOneToo()
    {
        // A null here used to reach the factories as a null list and cost that
        // whole build phase.
        var model = RevitModel.Parse(
            """{"schema":"bimy-revit-model/1","walls":null,"rooms":null,"project":null,"stats":null}""")!;

        Assert.Empty(model.Walls);
        Assert.Empty(model.Rooms);
        Assert.Empty(model.Stats);
        Assert.NotNull(model.Project);
    }

    [Fact]
    public void IgnoresFieldsItDoesNotKnowAbout()
    {
        // The app is free to add sections; an older add-in must still pull.
        var model = RevitModel.Parse(
            """{"schema":"bimy-revit-model/1","somethingNew":[{"x":1}],"walls":[]}""")!;

        Assert.Equal(RevitModel.ExpectedSchema, model.Schema);
        Assert.Empty(model.Walls);
    }

    [Fact]
    public void ReadsPropertyNamesWhateverTheirCase()
    {
        var model = RevitModel.Parse("""{"Schema":"bimy-revit-model/1","Walls":[{"Id":"w1","HeightMm":2500}]}""")!;

        Assert.Equal("w1", model.Walls[0].Id);
        Assert.Equal(2500, model.Walls[0].HeightMm);
    }

    [Fact]
    public void RefusesSomethingThatIsNotAPayload()
    {
        Assert.Throws<System.Text.Json.JsonException>(() => RevitModel.Parse("not json at all"));
        Assert.Null(RevitModel.Parse("null"));
    }
}
