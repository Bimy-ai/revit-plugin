using BimyRevit.Models;
using BimyRevit.Services.Import;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// Why every door came out the same size. The payload for an imported
/// floorplan gives all 19 doors one element type — "Door - 1", nominally
/// 900 × 2100 — and each opening its real width. Reading the type's size, and
/// caching the Revit symbol by type id, produced one 900 mm door symbol for the
/// whole building.
/// </summary>
public class OpeningSizeTests
{
    private static OpeningDto Door(double w, double h, string? typeId = "t-door") =>
        new() { Id = "o1", Kind = "door", HostWallId = "w1", TypeId = typeId, WidthMm = w, HeightMm = h };

    private static ElementTypeDto DoorType(double w = 900, double h = 2100, string? name = "Door - 1") =>
        new() { Id = "t-door", Category = "door", Name = name, WidthMm = w, HeightMm = h };

    [Fact]
    public void TheOpeningsOwnSizeWins()
    {
        var size = OpeningSize.Effective(Door(1192, 2100), DoorType());

        Assert.Equal(1192, size.WidthMm);
        Assert.Equal(2100, size.HeightMm);
    }

    [Fact]
    public void TheTypesSizeIsTheFallback()
    {
        var size = OpeningSize.Effective(Door(0, 0), DoorType(900, 2100));

        Assert.Equal(900, size.WidthMm);
        Assert.Equal(2100, size.HeightMm);
    }

    [Fact]
    public void EachDimensionFallsBackOnItsOwn()
    {
        var size = OpeningSize.Effective(Door(1192, 0), DoorType(900, 2100));

        Assert.Equal(1192, size.WidthMm);
        Assert.Equal(2100, size.HeightMm);
    }

    [Fact]
    public void AnUntypedOpeningKeepsItsOwnSize()
    {
        var size = OpeningSize.Effective(Door(1012, 2050, typeId: null), null);

        Assert.Equal(1012, size.WidthMm);
        Assert.Equal(2050, size.HeightMm);
    }

    [Fact]
    public void AnOpeningWithNoSizeAnywhereIsNotUsable()
        => Assert.False(OpeningSize.Effective(Door(0, 0, typeId: null), null).IsUsable);

    // ── Symbol identity ─────────────────────────────────────────────────────

    [Fact]
    public void DoorsOfDifferentWidthsNeedDifferentTypes()
    {
        var a = Door(1192, 2100);
        var b = Door(2941, 2100);

        Assert.NotEqual(
            OpeningSize.SymbolKey(a, OpeningSize.Effective(a, DoorType())),
            OpeningSize.SymbolKey(b, OpeningSize.Effective(b, DoorType())));
    }

    [Fact]
    public void DoorsOfTheSameSizeShareOne()
    {
        var a = Door(1192, 2100);
        var b = Door(1192, 2100);

        Assert.Equal(
            OpeningSize.SymbolKey(a, OpeningSize.Effective(a, DoorType())),
            OpeningSize.SymbolKey(b, OpeningSize.Effective(b, DoorType())));
    }

    [Fact]
    public void ADoorAndAWindowOfTheSameSizeDoNotShareAType()
    {
        var door = Door(1200, 1500);
        var window = new OpeningDto { Id = "o2", Kind = "window", TypeId = "t-door", WidthMm = 1200, HeightMm = 1500 };

        Assert.NotEqual(
            OpeningSize.SymbolKey(door, OpeningSize.Effective(door, null)),
            OpeningSize.SymbolKey(window, OpeningSize.Effective(window, null)));
    }

    [Fact]
    public void TwoPayloadTypesOfTheSameSizeStayApart()
    {
        // They may differ in something Revit cares about that the size doesn't
        // capture — the operation, say.
        var a = Door(900, 2100, typeId: "t-swing");
        var b = Door(900, 2100, typeId: "t-slide");

        Assert.NotEqual(
            OpeningSize.SymbolKey(a, OpeningSize.Effective(a, null)),
            OpeningSize.SymbolKey(b, OpeningSize.Effective(b, null)));
    }

    [Fact]
    public void SubMillimetreWobbleDoesNotMultiplyTypes()
    {
        var a = Door(1192.4, 2100);
        var b = Door(1191.8, 2100);

        Assert.Equal(
            OpeningSize.SymbolKey(a, OpeningSize.Effective(a, null)),
            OpeningSize.SymbolKey(b, OpeningSize.Effective(b, null)));
    }

    [Fact]
    public void TheFloorplanThatStartedThisGetsOneTypePerSize()
    {
        // 19 doors, one payload type, 12 distinct widths.
        var widths = new double[] { 1192, 1194, 1165, 1184, 1165, 1184, 1184, 1136, 1184, 1232, 1153, 1174, 1127, 1174, 1165, 1012, 1012, 2922, 2941 };
        var type = DoorType();

        var keys = widths
            .Select(w => Door(w, 2100))
            .Select(op => OpeningSize.SymbolKey(op, OpeningSize.Effective(op, type)))
            .Distinct()
            .ToList();

        Assert.Equal(12, keys.Count);
    }

    // ── Names ───────────────────────────────────────────────────────────────

    [Fact]
    public void NamesTheTypeAfterThePayloadTypeAndItsRealSize()
    {
        var op = Door(1192, 2100);
        Assert.Equal("Door - 1 1192×2100", OpeningSize.SymbolName(op, DoorType(), OpeningSize.Effective(op, DoorType())));
    }

    [Fact]
    public void NamesAnUntypedOpeningByItsKind()
    {
        var op = Door(1012, 2050, typeId: null);
        Assert.Equal("BIMy Door 1012×2050", OpeningSize.SymbolName(op, null, OpeningSize.Effective(op, null)));

        var window = new OpeningDto { Id = "o2", Kind = "window", WidthMm = 1890, HeightMm = 1500 };
        Assert.Equal("BIMy Window 1890×1500", OpeningSize.SymbolName(window, null, OpeningSize.Effective(window, null)));
    }

    [Fact]
    public void FallsBackToABareNameWhenThereIsNoSizeToState()
    {
        var op = Door(0, 0, typeId: null);
        Assert.Equal("BIMy Door", OpeningSize.SymbolName(op, null, OpeningSize.Effective(op, null)));
    }
}
