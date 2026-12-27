using System.IO;
using System.Text;
using BimyRevit.Services.Ifc;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// Revit recomputes the rooms it imports every time an element lands near
/// them; on a building of vaults and domes that never finishes. The splitter
/// gives Revit the model without its spaces, and the spaces without the model,
/// so the rooms can be added once the building is complete. Each copy must be
/// a file Revit reads as before: every statement it keeps byte for byte, and
/// no reference left pointing at something that is gone.
/// </summary>
public class SpaceSplitterTests
{
    private const string Tree =
        "#1=IFCPROJECT('0000000000000000000001',$,'P',$,$,$,$,(#9),#8);\n" +
        "#2=IFCSITE('0000000000000000000002',$,'Site',$,$,#90,$,$,.ELEMENT.,$,$,$,$,$);\n" +
        "#3=IFCBUILDING('0000000000000000000003',$,'B',$,$,#90,$,$,.ELEMENT.,$,$,$);\n" +
        "#4=IFCBUILDINGSTOREY('0000000000000000000004',$,'Level 1',$,$,#90,$,$,.ELEMENT.,0.);\n" +
        "#5=IFCRELAGGREGATES('0000000000000000000005',$,$,$,#1,(#2));\n" +
        "#6=IFCRELAGGREGATES('0000000000000000000006',$,$,$,#2,(#3));\n" +
        "#7=IFCRELAGGREGATES('0000000000000000000007',$,$,$,#3,(#4));\n" +
        "#90=IFCLOCALPLACEMENT($,#91);\n";

    private const string Building =
        "#10=IFCWALL('0000000000000000000010',$,'Wall',$,$,#90,#95,$,$);\n" +
        "#11=IFCSLAB('0000000000000000000011',$,'Slab',$,$,#90,#95,$,$);\n" +
        "#12=IFCSPACE('0000000000000000000012',$,'101',$,$,#90,#95,'Kitchen',.ELEMENT.,$,$);\n" +
        "#13=IFCSPACE('0000000000000000000013',$,'102',$,$,#90,#95,'Hall',.ELEMENT.,$,$);\n" +
        "#14=IFCFURNISHINGELEMENT('0000000000000000000014',$,'Table',$,$,#90,#95,$);\n" +
        "#20=IFCRELCONTAINEDINSPATIALSTRUCTURE('0000000000000000000020',$,$,$,(#10,#11),#4);\n" +
        "#21=IFCRELAGGREGATES('0000000000000000000021',$,$,$,#4,(#12,#13));\n" +
        "#22=IFCRELCONTAINEDINSPATIALSTRUCTURE('0000000000000000000022',$,$,$,(#14),#12);\n" +
        "#23=IFCRELSPACEBOUNDARY('0000000000000000000023',$,$,$,#12,#10,$,.PHYSICAL.,.EXTERNAL.);\n" +
        "#24=IFCPROPERTYSET('0000000000000000000024',$,'Pset_SpaceCommon',$,(#25));\n" +
        "#25=IFCPROPERTYSINGLEVALUE('IsExternal',$,IFCBOOLEAN(.F.),$);\n" +
        "#26=IFCRELDEFINESBYPROPERTIES('0000000000000000000026',$,$,$,(#12,#13),#24);\n" +
        "#27=IFCPROPERTYSET('0000000000000000000027',$,'Pset_WallCommon',$,(#25));\n" +
        "#28=IFCRELDEFINESBYPROPERTIES('0000000000000000000028',$,$,$,(#10,#12),#27);\n" +
        "#29=IFCRELASSOCIATESMATERIAL('0000000000000000000029',$,$,$,(#10,#11),#30);\n" +
        "#30=IFCMATERIAL('Stone',$,$);\n";

    private static byte[] File(string data, bool complete = true)
        => Encoding.Latin1.GetBytes(
            "ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION(('ViewDefinition [x]'),'2;1');\nFILE_SCHEMA(('IFC4'));\nENDSEC;\nDATA;\n"
            + data + (complete ? "ENDSEC;\nEND-ISO-10303-21;\n" : ""));

    private static Dictionary<long, string> Statements(byte[] bytes)
    {
        var text = Encoding.Latin1.GetString(bytes);
        return SpaceSplitter.Scan(bytes, out _).ToDictionary(s => s.Id, s => text[s.Start..s.End]);
    }

    [Fact]
    public void TheModelCopyHasNoSpacesAndNothingThatOnlyLinkedToThem()
    {
        var parts = SpaceSplitter.Split(File(Tree + Building))!;
        var model = Statements(parts.Model);

        Assert.Equal(2, parts.Spaces);
        Assert.DoesNotContain(12, model.Keys);
        Assert.DoesNotContain(13, model.Keys);
        Assert.DoesNotContain(21, model.Keys); // aggregated only spaces
        Assert.DoesNotContain(23, model.Keys); // a space boundary
        Assert.DoesNotContain(26, model.Keys); // a property set of spaces only
        // Shared with an element: the element keeps it.
        Assert.Equal("#28=IFCRELDEFINESBYPROPERTIES('0000000000000000000028',$,$,$,(#10),#27);", model[28]);
    }

    [Fact]
    public void WhatAKitchenContainedMovesToItsStorey()
    {
        var model = Statements(SpaceSplitter.Split(File(Tree + Building))!.Model);

        Assert.Equal("#22=IFCRELCONTAINEDINSPATIALSTRUCTURE('0000000000000000000022',$,$,$,(#14),#4);", model[22]);
        Assert.Contains(14, model.Keys);
    }

    [Fact]
    public void EverythingElseIsCopiedByteForByte()
    {
        var source = File(Tree + Building);
        var before = Statements(source);
        var model = Statements(SpaceSplitter.Split(source)!.Model);

        foreach (var id in new long[] { 1, 2, 3, 4, 5, 10, 11, 14, 20, 24, 25, 27, 29, 30, 90 })
            Assert.Equal(before[id], model[id]);
        Assert.StartsWith("ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION(('ViewDefinition [x]'),'2;1');", Encoding.Latin1.GetString(source));
        Assert.EndsWith("ENDSEC;\nEND-ISO-10303-21;\n", Encoding.Latin1.GetString(SpaceSplitter.Split(source)!.Model));
    }

    [Fact]
    public void TheSpacesCopyHasTheTreeTheSpacesAndTheirProperties()
    {
        var spaces = Statements(SpaceSplitter.Split(File(Tree + Building))!.SpacesOnly);

        foreach (var id in new long[] { 1, 2, 3, 4, 5, 6, 7, 12, 13, 21, 24, 25, 26, 90 }) Assert.Contains(id, spaces.Keys);
        foreach (var id in new long[] { 10, 11, 14, 20, 22, 23, 29 }) Assert.DoesNotContain(id, spaces.Keys);
        Assert.Equal("#28=IFCRELDEFINESBYPROPERTIES('0000000000000000000028',$,$,$,(#12),#27);", spaces[28]);
    }

    [Fact]
    public void NoReferenceIsLeftPointingAtSomethingRemoved()
    {
        var parts = SpaceSplitter.Split(File(Tree + Building + "#95=IFCPRODUCTDEFINITIONSHAPE($,$,());\n#91=IFCAXIS2PLACEMENT3D(#92,$,$);\n#92=IFCCARTESIANPOINT((0.,0.,0.));\n#8=IFCUNITASSIGNMENT(());\n#9=IFCGEOMETRICREPRESENTATIONCONTEXT($,'Model',3,1.E-05,#91,$);\n"))!;
        foreach (var copy in new[] { parts.Model, parts.SpacesOnly })
        {
            var statements = Statements(copy);
            foreach (var (id, text) in statements)
                foreach (var target in BimyRevit.Services.Ifc.IfcInspector.References(text[(text.IndexOf('=') + 1)..]))
                    Assert.True(statements.ContainsKey(target), $"#{id} points at #{target}, which is gone");
        }
    }

    [Fact]
    public void SpacesTheFileGivesNoBoundariesAreNamed()
    {
        // #12 (101) has a boundary (#23), #13 (102) has none: Revit outlines only the second.
        var parts = SpaceSplitter.Split(File(Tree + Building))!;
        Assert.Equal(new[] { "0000000000000000000013" }, parts.Unbounded!.ToArray());
    }

    [Fact]
    public void FacetedShapesAreCountedForTheVolumeDecision()
    {
        Assert.Equal(0, SpaceSplitter.Split(File(Tree + Building))!.Faceted);
        Assert.Equal(2, SpaceSplitter.Split(File(Tree + Building
            + "#40=IFCFACETEDBREP(#41);\n#42=IFCTRIANGULATEDFACESET(#43,$,$,((1,2,3)),$);\n#44=IFCEXTRUDEDAREASOLID(#9,#9,#9,1.);\n"))!.Faceted);
    }

    [Fact]
    public void OnlyAFileWithFacetedShapesIsSplit()
    {
        // Without faceted shapes Revit's own import finishes the rooms: the file opens as it is.
        var dir = Directory.CreateTempSubdirectory("bimy-split-").FullName;
        try
        {
            var plain = Path.Combine(dir, "plain.ifc");
            System.IO.File.WriteAllBytes(plain, File(Tree + Building));
            var left = SpaceSplitter.Prepare(plain);
            Assert.Equal(2, left.Spaces);
            Assert.Null(left.ModelPath);
            Assert.Single(Directory.GetFiles(dir));

            var domed = Path.Combine(dir, "domed.ifc");
            System.IO.File.WriteAllBytes(domed, File(Tree + Building + "#40=IFCFACETEDBREP(#41);\n"));
            var split = SpaceSplitter.Prepare(domed);
            Assert.True(System.IO.File.Exists(split.ModelPath));
            Assert.True(System.IO.File.Exists(split.SpacesPath));
            Assert.Equal(1, split.Faceted);
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void AFileWithoutSpacesOrCutOffIsLeftAlone()
    {
        Assert.Null(SpaceSplitter.Split(File(Tree + "#10=IFCWALL('0000000000000000000010',$,'Wall',$,$,#90,$,$,$);\n")));
        Assert.Null(SpaceSplitter.Split(File(Tree + Building, complete: false)));
    }

    [Fact]
    public void StatementsAcrossLinesAndWithSemicolonsInTextAreReadWhole()
    {
        var parts = SpaceSplitter.Split(File(Tree +
            "#12=IFCSPACE('0000000000000000000012',$,'A;B',$,$,#90,\n  $,'It''s (big)',.ELEMENT.,$,$);\n" +
            "/* a comment; with a semicolon */\n" +
            "#21=IFCRELAGGREGATES('0000000000000000000021',$,$,$,#4,\n (#12));\n"))!;

        var model = Encoding.Latin1.GetString(parts.Model);
        Assert.DoesNotContain("IFCSPACE", model);
        Assert.DoesNotContain("#21=", model);
        Assert.Contains("/* a comment; with a semicolon */", model);
        Assert.Contains("'It''s (big)'", Encoding.Latin1.GetString(parts.SpacesOnly));
    }
}
