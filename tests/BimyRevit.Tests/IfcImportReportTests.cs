using BimyRevit.Services.Ifc;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// The reckoning after an IFC pull. For a model that was imported into BIMy
/// nobody on this side knows what "everything arrived" should look like — the
/// file is the only authority — so the report matches the file's elements to
/// Revit's by GlobalId and has to get four things right: what arrived and as
/// what, what is missing because the FILE has nothing to show, what is missing
/// because REVIT could not build it, and never to call the first kind a loss
/// or the second kind fine.
/// </summary>
public class IfcImportReportTests
{
    private static IfcArrival Arrival(int levels, params (string Guid, ArrivalKind Kind)[] elements)
        => new()
        {
            Levels = levels,
            ByGlobalId = elements.ToDictionary(e => e.Guid, e => new ArrivedElement(e.Guid, "", e.Kind)),
        };

    private static IfcImportReport Report(IfcFixture fixture, IfcArrival arrival)
        => new(IfcInspector.InspectText(fixture.Text()), arrival);

    [Fact]
    public void AModelThatArrivedWholeSaysSo()
    {
        var fixture = new IfcFixture().Storey("Ground", 0);
        var wall = fixture.Add("IFCWALL", "Wall");
        var door = fixture.Add("IFCDOOR", "Door");

        var report = Report(fixture, Arrival(1, (wall.Guid, ArrivalKind.Native), (door.Guid, ArrivalKind.Native)));

        Assert.False(report.HasLosses);
        Assert.Equal(2, report.Native);
        Assert.Equal("2 of 2 IFC elements are in the Revit model — all as native Revit elements.", report.Headline());
        Assert.DoesNotContain("NOT CONVERTED", report.Detail());
    }

    [Fact]
    public void SaysHowEachKindOfElementArrived()
    {
        var fixture = new IfcFixture();
        var wall = fixture.Add("IFCWALL", "Wall");
        var odd = fixture.Add("IFCWALL", "Curved shell wall");
        var slab = fixture.Add("IFCSLAB", "Slab");
        var proxy = fixture.Add("IFCBUILDINGELEMENTPROXY", "Sculpture");

        var report = Report(fixture, Arrival(0,
            (wall.Guid, ArrivalKind.Native),
            (odd.Guid, ArrivalKind.Family),
            (slab.Guid, ArrivalKind.Family),
            (proxy.Guid, ArrivalKind.Fixed)));

        Assert.Equal((1, 2, 1), (report.Native, report.Family, report.Fixed));
        Assert.Equal("4 of 4 IFC elements are in the Revit model — 1 native, 2 as families, 1 as fixed geometry.",
            report.Headline());

        var detail = report.Detail();
        Assert.Contains("1 native, 1 as families", detail);            // the IfcWall line
        Assert.Matches(@"IfcSlab\s+1 / 1\s+as families", detail);
        Assert.Matches(@"IfcBuildingElementProxy\s+1 / 1\s+as fixed geometry", detail);
        // Both lesser kinds are explained, once, in words a Revit user knows.
        Assert.Contains("family editor", detail);
        Assert.Contains("no parameters to change", detail);
        Assert.False(report.HasLosses);
    }

    [Fact]
    public void AnElementRevitCouldNotBuildIsNamed()
    {
        var fixture = new IfcFixture();
        var wall = fixture.Add("IFCWALL", "Wall");
        var lost = fixture.Add("IFCSTAIR", "Spiral stair");

        var report = Report(fixture, Arrival(0, (wall.Guid, ArrivalKind.Native)));

        Assert.True(report.HasLosses);
        Assert.Equal(1, report.Lost);
        Assert.Contains("1 of 2 IFC elements", report.Headline());
        Assert.Contains("1 could not be converted", report.Headline());
        var detail = report.Detail();
        Assert.Contains("Spiral stair", detail);
        Assert.Contains(lost.Guid, detail);
        Assert.Contains("NOT CONVERTED", detail);
    }

    // ── Elements Revit built as copies ──────────────────────────────────────
    // Revit builds a shape that is placed many times (a window type, a railway
    // sleeper) as copies of the first, and a copy does not keep the GlobalId it
    // stands for. Measured on a real IFC4.3 file: 3 574 elements in the model,
    // 46 of them findable by GlobalId. Calling the other 3 528 "not converted"
    // would be a false alarm on every such model.

    private static IfcArrival Strays(IfcArrival arrival, int native = 0, int family = 0, int fixedGeometry = 0, int spaces = 0)
        => new()
        {
            ByGlobalId = arrival.ByGlobalId,
            Levels = arrival.Levels,
            UnidentifiedNative = native,
            UnidentifiedFamily = family,
            UnidentifiedFixed = fixedGeometry,
            UnidentifiedSpaces = spaces,
        };

    [Fact]
    public void CopiesThatLostTheirGlobalIdAreNotCalledLosses()
    {
        var fixture = new IfcFixture();
        var first = fixture.Add("IFCWINDOW", "Window 1");
        for (var i = 2; i <= 6; i++) fixture.Add("IFCWINDOW", $"Window {i}");

        var report = Report(fixture, Strays(Arrival(0, (first.Guid, ArrivalKind.Native)), native: 5));

        Assert.Equal((5, 5, 0), (report.Unmatched, report.WithoutGlobalId, report.Lost));
        Assert.False(report.HasLosses);
        Assert.Equal(6, report.Arrived);
        Assert.Equal("6 of 6 IFC elements are in the Revit model — all as native Revit elements. "
                     + "5 of them arrived without their IFC GlobalId.", report.Headline());
        var detail = report.Detail();
        Assert.DoesNotContain("NOT CONVERTED", detail);
        Assert.DoesNotContain("Not converted", detail);
        Assert.Contains("5 without their GlobalId", detail);
        Assert.Contains("copies of the first", detail);
        Assert.Contains("Window 6", report.Full()); // which ones is still on record
    }

    [Fact]
    public void WhatTheModelCannotAccountForIsStillALoss()
    {
        var fixture = new IfcFixture();
        for (var i = 1; i <= 5; i++) fixture.Add("IFCMEMBER", $"Member {i}");

        // Five elements the file has and Revit cannot be asked about by id;
        // only three unidentified elements in the model. Two are gone.
        var report = Report(fixture, Strays(Arrival(0), native: 3));

        Assert.Equal((5, 3, 2), (report.Unmatched, report.WithoutGlobalId, report.Lost));
        Assert.True(report.HasLosses);
        Assert.Contains("3 of 5 IFC elements", report.Headline());
        Assert.Contains("At least 2 could not be converted", report.Headline());
        var detail = report.Detail();
        Assert.Contains("5 not matched by GlobalId", detail);
        Assert.Contains("at least 2 of the 5", detail);
        Assert.Contains("Member 1", detail);
    }

    [Fact]
    public void ExtraElementsInTheModelAreNotCreditedToTheFile()
    {
        // Revit can make two elements of one (a wall and its sweep). More
        // unidentified elements than unmatched ones must not read as "more
        // arrived than the file holds".
        var fixture = new IfcFixture();
        fixture.Add("IFCWALL", "Wall");

        var report = Report(fixture, Strays(Arrival(0), native: 10));

        Assert.Equal(1, report.Arrived);
        Assert.Equal(1, report.WithoutGlobalId);
        Assert.StartsWith("1 of 1 IFC elements", report.Headline());
    }

    [Fact]
    public void CopiesAreCountedAsTheKindOfElementTheyAre()
    {
        var fixture = new IfcFixture();
        for (var i = 1; i <= 4; i++) fixture.Add("IFCSLAB", $"Slab {i}");

        var report = Report(fixture, Strays(Arrival(0), native: 1, family: 2, fixedGeometry: 1));

        Assert.Equal((1, 2, 1), (report.Native, report.Family, report.Fixed));
        Assert.Contains("1 native, 2 as families, 1 as fixed geometry", report.Headline());
    }

    [Fact]
    public void ARoomThatLostItsGlobalIdIsStillARoom()
    {
        var fixture = new IfcFixture();
        var kitchen = fixture.Add("IFCSPACE", "Kitchen");
        fixture.Add("IFCSPACE", "Hall");

        var report = Report(fixture, Strays(Arrival(1, (kitchen.Guid, ArrivalKind.Native)), spaces: 1));

        Assert.Equal((2, 2), (report.SpacesArrived, report.SpacesDeclared));
        Assert.False(report.HasLosses);
    }

    [Fact]
    public void AnElementWithNoGeometryInTheFileIsNotBlamedOnRevit()
    {
        var fixture = new IfcFixture();
        var wall = fixture.Add("IFCWALL", "Wall");
        fixture.Add("IFCBUILDINGELEMENTPROXY", "Placeholder", geometry: false);

        var report = Report(fixture, Arrival(0, (wall.Guid, ArrivalKind.Native)));

        Assert.Equal(0, report.Lost);
        Assert.Equal(1, report.NoGeometry);
        Assert.False(report.HasLosses);
        Assert.Contains("no geometry in the IFC file itself", report.Detail());
        Assert.Contains("Placeholder", report.Full()); // still accounted for, by name
    }

    [Fact]
    public void AnAssemblyThatArrivedAsItsPartsIsNotALoss()
    {
        var fixture = new IfcFixture();
        var roof = fixture.Add("IFCROOF", "Roof", geometry: false);
        var a = fixture.Add("IFCSLAB", "Plane A");
        var b = fixture.Add("IFCSLAB", "Plane B");
        fixture.Aggregate(roof.Id, a.Id, b.Id);

        var report = Report(fixture, Arrival(0, (a.Guid, ArrivalKind.Native), (b.Guid, ArrivalKind.Native)));

        Assert.Equal(1, report.Assemblies);
        Assert.Equal(0, report.Lost);
        Assert.False(report.HasLosses);
        Assert.Contains("arrived as their parts", report.Detail());
        // The roof is its planes in Revit: not counted among what should arrive on its own.
        Assert.Equal("2 of 2 IFC elements are in the Revit model — all as native Revit elements. "
                     + "1 assembly is there as its parts.", report.Headline());
    }

    [Fact]
    public void AStairRevitBuiltAsOneElementHasItsWholeSelfInIt()
    {
        // Revit makes one element of a stair and its flights and landing, and
        // that element keeps the first flight's GlobalId. The other flight and
        // the landing are inside it, not lost.
        var fixture = new IfcFixture();
        var stair = fixture.Add("IFCSTAIR", "Stair", geometry: false);
        var first = fixture.Add("IFCSTAIRFLIGHT", "Flight 1");
        fixture.Add("IFCSTAIRFLIGHT", "Flight 2");
        fixture.Add("IFCSLAB", "Landing");
        fixture.Aggregate(stair.Id, first.Id, first.Id + 1, first.Id + 2);

        var report = Report(fixture, Arrival(0, (first.Guid, ArrivalKind.Family)));

        Assert.Equal((0, 0, 2), (report.Unmatched, report.Lost, report.Merged));
        Assert.False(report.HasLosses);
        Assert.Equal(3, report.Family);
        Assert.Equal("3 of 3 IFC elements are in the Revit model — as families in their Revit categories. "
                     + "1 assembly is there as its parts.", report.Headline());
        var detail = report.Detail();
        Assert.Matches(@"IfcStairFlight\s+2 / 2\s+as families; 1 inside their assembly", detail);
        Assert.Matches(@"IfcSlab\s+1 / 1\s+1 inside their assembly", detail);
        Assert.Contains("inside the one Revit element their assembly became", detail);
    }

    [Fact]
    public void AnAssemblyThatCameBackUnderAFreshIdIsOneElement()
    {
        // A lift of four landing doors and two guide rails: Revit builds one
        // element of it with a GlobalId of its own. One unidentified element
        // accounts for all six parts — not for one of them.
        var fixture = new IfcFixture();
        var lift = fixture.Add("IFCTRANSPORTELEMENT", "Lift", geometry: false);
        var parts = Enumerable.Range(1, 4).Select(i => fixture.Add("IFCBUILDINGELEMENTPROXY", $"Landing door {i}").Id)
            .Concat(Enumerable.Range(1, 2).Select(i => fixture.Add("IFCMEMBER", $"Guide rail {i}").Id)).ToArray();
        fixture.Aggregate(lift.Id, parts);
        var wall = fixture.Add("IFCWALL", "Shaft wall");

        var report = Report(fixture, Strays(Arrival(0, (wall.Guid, ArrivalKind.Native)), native: 1));

        Assert.Equal((6, 6, 0), (report.Unmatched, report.WithoutGlobalId, report.Lost));
        Assert.False(report.HasLosses);
        Assert.Equal(7, report.Arrived);
    }

    [Fact]
    public void AnAssemblyNothingInTheModelStandsForIsStillALoss()
    {
        var fixture = new IfcFixture();
        var lift = fixture.Add("IFCTRANSPORTELEMENT", "Lift", geometry: false);
        var door = fixture.Add("IFCBUILDINGELEMENTPROXY", "Landing door");
        var rail = fixture.Add("IFCMEMBER", "Guide rail");
        fixture.Aggregate(lift.Id, door.Id, rail.Id);

        var report = Report(fixture, Arrival(0));

        Assert.Equal(2, report.Lost);
        Assert.True(report.HasLosses);
        Assert.Contains("Landing door", report.Detail());
    }

    [Fact]
    public void SpacesAndStoreysAreAccountedForSeparately()
    {
        var fixture = new IfcFixture().Storey("Ground", 0).Storey("First", 3000);
        var kitchen = fixture.Add("IFCSPACE", "Kitchen");
        fixture.Add("IFCSPACE", "Unbounded hall");

        var report = Report(fixture, Arrival(2, (kitchen.Guid, ArrivalKind.Native)));

        Assert.Equal((1, 2), (report.SpacesArrived, report.SpacesDeclared));
        Assert.True(report.HasLosses); // a room that did not arrive is worth knowing about
        var detail = report.Detail();
        Assert.Contains("Spaces: 1 / 2", detail);
        Assert.Contains("Storeys: 2 in the file, 2 level(s) in Revit", detail);
    }

    [Fact]
    public void ALongListOfLossesIsCappedInTheDialogAndCompleteInTheFile()
    {
        var fixture = new IfcFixture();
        for (var i = 0; i < 40; i++) fixture.Add("IFCMEMBER", $"Member {i:00}");

        var report = Report(fixture, Arrival(0));

        var detail = report.Detail();
        Assert.Contains("Member 14", detail);
        Assert.DoesNotContain("Member 15", detail);
        Assert.Contains("and 25 more", detail);
        var full = report.Full();
        Assert.Contains("Member 39", full);
    }

    [Fact]
    public void ManyTypesAreFoldedInTheDialogButNeverDropped()
    {
        var fixture = new IfcFixture();
        var arrived = new List<(string, ArrivalKind)>();
        for (var t = 0; t < 20; t++)
            for (var n = 0; n <= t; n++)
                arrived.Add((fixture.Add($"IFCTYPE{t:00}X", $"e{t}-{n}").Guid, ArrivalKind.Native));

        var report = Report(fixture, Arrival(0, arrived.ToArray()));

        Assert.Equal(20, report.Lines.Count);
        Assert.Contains("and 6 more type(s)", report.Detail());
        Assert.Contains("IFCTYPE00X", report.Full()); // the smallest type is still in the full report
    }

    [Fact]
    public void TheFilesOwnWarningsLeadTheDetail()
    {
        var fixture = new IfcFixture { EndMarker = false };
        var wall = fixture.Add("IFCWALL", "Wall");

        var detail = Report(fixture, Arrival(0, (wall.Guid, ArrivalKind.Native))).Detail("3 warning(s) were dismissed");

        Assert.Contains("Source file: IFC4, millimetres", detail);
        Assert.Contains("incomplete", detail);
        Assert.EndsWith("3 warning(s) were dismissed", detail);
    }

    [Fact]
    public void AFileWithNoElementsHasAnHonestHeadline()
        => Assert.Equal("The IFC file declared no building elements.",
            Report(new IfcFixture().Storey("Ground", 0), Arrival(1)).Headline());

    [Theory]
    [InlineData("stored", "as it was imported into BIMy")]
    [InlineData("STORED", "as it was imported into BIMy")]
    [InlineData("published", "including the edits made in the editor")]
    public void SaysWhichVersionOfAnImportedModelThisIs(string source, string expected)
        => Assert.Contains(expected, IfcImportReport.SourceNote(source));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("generated")]
    [InlineData("scan")]
    public void SaysNothingWhenThereIsNothingToExplain(string? source)
        => Assert.Equal("", IfcImportReport.SourceNote(source));
}
