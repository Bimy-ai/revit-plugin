using System.IO;
using System.Text;
using BimyRevit.Services.Ifc;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// What the add-in reads from an IFC before Revit does. A project whose model
/// was imported into BIMy arrives here as a file nobody on this side wrote, in
/// whichever schema, unit and state of repair its authoring tool left it — so
/// these pin the three things the pull relies on: refusing what is not an
/// importable IFC with a reason, describing what is, and listing the elements
/// the finished Revit model will be checked against.
/// </summary>
public class IfcInspectorTests
{
    // ── Schemas ─────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("IFC2X3", "Ifc2x3")]
    [InlineData("IFC2X2_FINAL", "Ifc2x3")]
    [InlineData("IFC4", "Ifc4")]
    [InlineData("IFC4X1", "Ifc4")]
    [InlineData("IFC4X3", "Ifc4x3")]
    [InlineData("IFC4X3_ADD2", "Ifc4x3")]
    [InlineData("ifc4", "Ifc4")]
    public void ReadsTheSchemaTheFileNames(string schema, string family)
    {
        var fixture = new IfcFixture(schema);
        fixture.Add("IFCWALL", "W1");

        var facts = IfcInspector.InspectText(fixture.Text());

        Assert.True(facts.IsStep);
        Assert.Equal(schema, facts.SchemaName);
        Assert.Equal(Enum.Parse<IfcSchemaFamily>(family), facts.Family);
        Assert.Null(facts.Blocker);
    }

    [Fact]
    public void AnIfc43FileIsImportedWithAWordAboutInfrastructure()
    {
        var fixture = new IfcFixture("IFC4X3_ADD2");
        fixture.Add("IFCWALL", "W1");
        fixture.Add("IFCRAIL", "Rail 1");
        fixture.Raw("#900=IFCALIGNMENT('0000000000000000000900',$,'Track axis',$,$,#90,#91,$);");

        var facts = IfcInspector.InspectText(fixture.Text());

        Assert.Null(facts.Blocker);
        Assert.Contains(facts.Warnings, w => w.Contains("IFC4.3"));
        // The rail is a thing to look for in Revit; the alignment is positioning.
        Assert.Equal(new[] { "IFCWALL", "IFCRAIL" }, facts.Elements.Select(e => e.Type));
    }

    [Fact]
    public void ASchemaNobodyKnowsIsTriedRatherThanRefused()
    {
        var facts = IfcInspector.InspectText(new IfcFixture("IFC5").Raw("#50=IFCWALL('0000000000000000000050',$,'W',$,$,#9,#9,$);").Text());

        Assert.Equal(IfcSchemaFamily.Unknown, facts.Family);
        Assert.Null(facts.Blocker);
        Assert.Contains(facts.Warnings, w => w.Contains("IFC5"));
    }

    // ── Units and coordinates ───────────────────────────────────────────────

    [Theory]
    [InlineData("MILLI", "millimetres")]
    [InlineData("CENTI", "centimetres")]
    [InlineData("METRE", "metres")]
    [InlineData("FOOT", "feet")]
    public void NamesTheLengthUnitOfTheProject(string unit, string expected)
        => Assert.Equal(expected, IfcInspector.InspectText(new IfcFixture("IFC4", unit).Text()).LengthUnit);

    [Fact]
    public void TheProjectsUnitWinsOverAnUnassignedOne()
    {
        // A conversion-based inch defined for some property, never assigned to
        // the project: the model is still in millimetres.
        var fixture = new IfcFixture("IFC2X3", "MILLI");
        fixture.Raw("#70=IFCCONVERSIONBASEDUNIT(#5,.LENGTHUNIT.,'INCH',#6);");

        Assert.Equal("millimetres", IfcInspector.InspectText(fixture.Text()).LengthUnit);
    }

    [Fact]
    public void AFileThatDoesNotSayItsUnitIsNotGuessedAt()
    {
        var text = "ISO-10303-21;\nHEADER;\nFILE_SCHEMA(('IFC4'));\nENDSEC;\nDATA;\n"
                   + "#1=IFCWALL('0000000000000000000001',$,'W',$,$,#9,#9,$);\nENDSEC;\nEND-ISO-10303-21;\n";

        Assert.Null(IfcInspector.InspectText(text).LengthUnit);
    }

    [Fact]
    public void NoticesAGeoreferencedModel()
    {
        var fixture = new IfcFixture();
        fixture.Raw("#80=IFCMAPCONVERSION(#81,#82,458000.0,5075000.0,120.0,1.0,0.0,1.0);");

        var facts = IfcInspector.InspectText(fixture.Text());

        Assert.True(facts.Georeferenced);
        Assert.Contains("georeferenced", facts.Describe());
    }

    // ── Storeys ─────────────────────────────────────────────────────────────

    [Fact]
    public void ListsEveryStoreyWithItsElevation()
    {
        var fixture = new IfcFixture()
            .Storey("Basement", -3000)
            .Storey("Ground floor", 0)
            .Storey("First floor", 3200.5);

        var facts = IfcInspector.InspectText(fixture.Text());

        Assert.Equal(new[] { "Basement", "Ground floor", "First floor" }, facts.Storeys.Select(s => s.Name));
        Assert.Equal(new double?[] { -3000, 0, 3200.5 }, facts.Storeys.Select(s => s.Elevation));
        Assert.Contains("3 storeys", facts.Describe());
        Assert.Empty(facts.Elements); // a storey is a level, not an element
    }

    // ── Elements ────────────────────────────────────────────────────────────

    [Fact]
    public void ListsThePhysicalElementsAndNothingElse()
    {
        var fixture = new IfcFixture();
        var wall = fixture.Add("IFCWALLSTANDARDCASE", "Wall A");
        fixture.Add("IFCDOOR", "Door 1");
        fixture.Add("IFCWINDOW", "Window 1");
        fixture.Add("IFCSLAB", "Slab");
        fixture.Add("IFCBEAM", "Beam");
        fixture.Add("IFCCOLUMN", "Column");
        fixture.Add("IFCBUILDINGELEMENTPROXY", "Thing");
        fixture.Add("IFCSPACE", "Kitchen");
        fixture.Add("IFCOPENINGELEMENT", "Void");
        fixture.Raw("#700=IFCWALLTYPE('0000000000000000000700',$,'Type',$,$,$,$,$,$,.STANDARD.);");
        fixture.Raw("#701=IFCPROPERTYSET('0000000000000000000701',$,'Pset_WallCommon',$,(#702));");
        fixture.Raw("#703=IFCRELVOIDSELEMENT('0000000000000000000703',$,$,$,#100,#108);");
        fixture.Raw("#704=IFCRELFILLSELEMENT('0000000000000000000704',$,$,$,#108,#101);");
        fixture.Raw("#705=IFCDOORSTYLE('0000000000000000000705',$,'Style',$,$,$,$,$,.SINGLE_SWING_LEFT.,.WOOD.,.F.,.F.);");

        var facts = IfcInspector.InspectText(fixture.Text());

        Assert.Equal(
            new[] { "IFCWALLSTANDARDCASE", "IFCDOOR", "IFCWINDOW", "IFCSLAB", "IFCBEAM", "IFCCOLUMN", "IFCBUILDINGELEMENTPROXY" },
            facts.Elements.Select(e => e.Type));
        Assert.Equal("Kitchen", Assert.Single(facts.Spaces).Name);
        Assert.Equal(wall.Guid, facts.Elements[0].GlobalId);
        Assert.Equal("Wall A", facts.Elements[0].Name);
        // Hosted openings are counted, not listed: they shape the wall.
        Assert.Equal(1, facts.Count("IFCOPENINGELEMENT"));
        Assert.Equal(1, facts.Count("IFCRELVOIDSELEMENT"));
        Assert.Equal(1, facts.Count("IFCRELFILLSELEMENT"));
    }

    [Fact]
    public void AnEntityItHasNeverHeardOfIsStillAnElement()
    {
        // Erring towards "element" is the safe direction: a wrongly listed
        // entity shows up as "did not arrive"; a wrongly ignored one vanishes.
        var fixture = new IfcFixture("IFC4X3");
        fixture.Add("IFCSOMETHINGFROMTHEFUTURE", "New");

        Assert.Equal("IFCSOMETHINGFROMTHEFUTURE", Assert.Single(IfcInspector.InspectText(fixture.Text()).Elements).Type);
    }

    [Fact]
    public void KnowsAnElementWithNoGeometryFromOneWithSome()
    {
        var fixture = new IfcFixture();
        fixture.Add("IFCWALL", "Solid");
        fixture.Add("IFCWALL", "Ghost", geometry: false);

        var elements = IfcInspector.InspectText(fixture.Text()).Elements;

        Assert.True(elements[0].HasGeometry);
        Assert.False(elements[1].HasGeometry);
    }

    [Fact]
    public void KnowsWhichElementsAreAssembliesOfOthers()
    {
        var fixture = new IfcFixture();
        var roof = fixture.Add("IFCROOF", "Roof", geometry: false);
        var a = fixture.Add("IFCSLAB", "Roof plane A");
        var b = fixture.Add("IFCSLAB", "Roof plane B");
        fixture.Aggregate(roof.Id, a.Id, b.Id);

        var facts = IfcInspector.InspectText(fixture.Text());

        Assert.Contains((long)roof.Id, facts.AssemblyIds);
        Assert.DoesNotContain((long)a.Id, facts.AssemblyIds);
        Assert.Equal(roof.Id, facts.PartOf[a.Id]);
        Assert.Equal(roof.Id, facts.PartOf[b.Id]);
        Assert.False(facts.PartOf.ContainsKey(roof.Id));
    }

    [Fact]
    public void ADoorsOrWindowsPropertyDefinitionsAreNotElements()
    {
        // IfcWindowLiningProperties and its kin carry a GlobalId but describe a
        // window; listed as elements they read as "did not arrive" in every model.
        var fixture = new IfcFixture();
        fixture.Add("IFCWINDOW", "Window");
        fixture.Raw("#710=IFCWINDOWLININGPROPERTIES('0000000000000000000710',$,$,$,0.05,0.1,$,$,$,$,$,$,$,$,$,$);");
        fixture.Raw("#711=IFCWINDOWPANELPROPERTIES('0000000000000000000711',$,$,$,.SIDEHUNGLEFTHAND.,.MIDDLE.,$,$,$);");
        fixture.Raw("#712=IFCDOORLININGPROPERTIES('0000000000000000000712',$,$,$,0.05,0.1,$,$,$,$,$,$,$,$,$,$,$);");
        fixture.Raw("#713=IFCDOORPANELPROPERTIES('0000000000000000000713',$,$,$,0.05,.SWINGING.,1.,.LEFT.,$);");

        Assert.Equal("IFCWINDOW", Assert.Single(IfcInspector.InspectText(fixture.Text()).Elements).Type);
    }

    [Fact]
    public void ReadsNamesAsTheUserWroteThem()
    {
        var fixture = new IfcFixture();
        fixture.Raw(@"#200=IFCWALL('0000000000000000000200',$,'Wand \X2\00E400F6\X0\ O''Brien; (east)',$,$,#90,#91,$);");
        fixture.Raw(@"#201=IFCWALL('0000000000000000000201',$,'Caf\X\E9',$,$,#90,#91,$);");

        var elements = IfcInspector.InspectText(fixture.Text()).Elements;

        Assert.Equal("Wand äö O'Brien; (east)", elements[0].Name);
        Assert.Equal("Café", elements[1].Name);
    }

    // ── Files in a poor state ───────────────────────────────────────────────

    [Fact]
    public void StatementsMaySpanLinesAndCarryComments()
    {
        var text = "ISO-10303-21;\nHEADER;\nFILE_SCHEMA (\n  ('IFC2X3')\n);\nENDSEC;\nDATA;\n"
                   + "/* a wall; with a semicolon in the comment */\n"
                   + "#10 = IFCWALL(\n   '0000000000000000000010',\n   $, 'Split wall',\n   $,$,#9,#9,$\n);\n"
                   + "#11=IFCDOOR('0000000000000000000011',$,'D',$,$,#9,#9,$,2100.,900.);#12=IFCWINDOW('0000000000000000000012',$,'Win',$,$,#9,#9,$,1200.,1500.);\n"
                   + "ENDSEC;\nEND-ISO-10303-21;\n";

        var facts = IfcInspector.InspectText(text);

        Assert.Equal("IFC2X3", facts.SchemaName);
        Assert.Equal(new[] { "Split wall", "D", "Win" }, facts.Elements.Select(e => e.Name));
        Assert.True(facts.HasEndMarker);
    }

    [Fact]
    public void ALineOfNonsenseCostsThatLineOnly()
    {
        var fixture = new IfcFixture();
        fixture.Add("IFCWALL", "Before");
        fixture.Raw("#abc=IFCWALL(this is not STEP);");
        fixture.Raw("#=;");
        fixture.Raw("IFCWALL('no id');");
        fixture.Add("IFCWALL", "After");

        var facts = IfcInspector.InspectText(fixture.Text());

        Assert.Null(facts.Blocker);
        Assert.Equal(new[] { "Before", "After" }, facts.Elements.Select(e => e.Name));
    }

    [Fact]
    public void ACutOffFileIsImportedWithAWarning()
    {
        var fixture = new IfcFixture { EndMarker = false };
        fixture.Add("IFCWALL", "Whole");
        var text = fixture.Text() + "#999=IFCWALL('0000000000000000000999',$,'Half a wa";

        var facts = IfcInspector.InspectText(text);

        Assert.False(facts.HasEndMarker);
        Assert.Null(facts.Blocker);
        Assert.Contains(facts.Warnings, w => w.Contains("incomplete"));
        Assert.Equal("Whole", Assert.Single(facts.Elements).Name); // the half statement is not an element
    }

    [Theory]
    [InlineData("<!DOCTYPE html><html><body>502 Bad Gateway</body></html>")]
    [InlineData("{\"error\":\"ifc_generation_unavailable\",\"message\":\"…\"}")]
    [InlineData("PK\u0003\u0004 this is an ifczip, not an ifc")]
    [InlineData("")]
    public void SomethingThatIsNotAnIfcIsRefusedBeforeRevitSeesIt(string body)
    {
        var facts = IfcInspector.InspectText(body);

        Assert.False(facts.IsStep);
        Assert.Contains("not an IFC file", facts.Blocker);
    }

    [Fact]
    public void AHeaderWithNoModelIsRefused()
    {
        var text = "ISO-10303-21;\nHEADER;\nFILE_SCHEMA(('IFC4'));\nENDSEC;\nDATA;\nENDSEC;\nEND-ISO-10303-21;\n";

        Assert.Contains("empty", IfcInspector.InspectText(text).Blocker);
    }

    [Fact]
    public void AFileThatNamesNoSchemaIsRefused()
    {
        var text = "ISO-10303-21;\nHEADER;\nENDSEC;\nDATA;\n#1=IFCWALL('0000000000000000000001',$,'W',$,$,#9,#9,$);\nENDSEC;\nEND-ISO-10303-21;\n";

        Assert.Contains("FILE_SCHEMA", IfcInspector.InspectText(text).Blocker);
    }

    [Fact]
    public void AModelWithNoElementsIsImportedAndSaysSo()
    {
        var facts = IfcInspector.InspectText(new IfcFixture().Storey("Ground", 0).Text());

        Assert.Null(facts.Blocker);
        Assert.Contains(facts.Warnings, w => w.Contains("no building elements"));
    }

    // ── Size ────────────────────────────────────────────────────────────────

    [Fact]
    public void ALargeModelIsReadInOnePassWithoutHoldingItsGeometry()
    {
        // 20 storeys, 60 000 elements, and the bulk a real file is made of:
        // geometry statements, some of them far longer than the head that is
        // kept for attribute reading.
        var sb = new StringBuilder();
        sb.Append("ISO-10303-21;\nHEADER;\nFILE_SCHEMA(('IFC4'));\nENDSEC;\nDATA;\n");
        sb.Append("#1=IFCUNITASSIGNMENT((#2));\n#2=IFCSIUNIT(*,.LENGTHUNIT.,.MILLI.,.METRE.);\n");
        var id = 10;
        for (var s = 0; s < 20; s++)
            sb.Append($"#{id++}=IFCBUILDINGSTOREY('{IfcFixture.NextGuid(id)}',$,'Level {s}',$,$,#9,$,$,.ELEMENT.,{s * 3000}.);\n");
        var longList = string.Join(",", Enumerable.Range(0, 2000).Select(i => $"({i}.,{i}.,0.)"));
        for (var e = 0; e < 60_000; e++)
        {
            sb.Append($"#{id++}=IFCCARTESIANPOINT(({e}.,0.,0.));\n");
            if (e % 500 == 0) sb.Append($"#{id++}=IFCCARTESIANPOINTLIST3D(({longList}));\n");
            var type = (e % 4) switch { 0 => "IFCWALL", 1 => "IFCDOOR", 2 => "IFCWINDOW", _ => "IFCSLAB" };
            sb.Append($"#{id++}={type}('{IfcFixture.NextGuid(id)}',$,'E{e}',$,$,#9,#9,$);\n");
        }
        sb.Append("ENDSEC;\nEND-ISO-10303-21;\n");

        var facts = IfcInspector.InspectText(sb.ToString());

        Assert.Equal(60_000, facts.Elements.Count);
        Assert.Equal(20, facts.Storeys.Count);
        Assert.Equal(15_000, facts.Count("IFCWALL"));
        Assert.Equal(60_000, facts.Elements.Select(e => e.GlobalId).Distinct().Count());
        Assert.Equal("millimetres", facts.LengthUnit);
        Assert.True(facts.HasEndMarker);
    }

    [Fact]
    public void ReadsFromAFileOnDiskWhateverBytesItsStringsHold()
    {
        var path = Path.Combine(Path.GetTempPath(), "bimy-ifc-" + Guid.NewGuid().ToString("N") + ".ifc");
        try
        {
            var fixture = new IfcFixture("IFC2X3", "FOOT");
            fixture.Add("IFCWALLSTANDARDCASE", "Wall");
            // A Latin-1 byte that is not valid UTF-8, as old exporters write.
            var bytes = Encoding.Latin1.GetBytes(fixture.Text().Replace("'Wall'", "'Wall é'"));
            File.WriteAllBytes(path, bytes);

            var facts = IfcInspector.Inspect(path);

            Assert.Equal("IFC2X3", facts.SchemaName);
            Assert.Equal("feet", facts.LengthUnit);
            Assert.Equal("Wall é", Assert.Single(facts.Elements).Name);
        }
        finally
        {
            try { File.Delete(path); } catch { /* temp */ }
        }
    }

    // ── The pieces ──────────────────────────────────────────────────────────

    [Fact]
    public void SplitsArgumentsAtTheTopLevelOnly()
        => Assert.Equal(
            new[] { "'a,b'", "(#1,#2,(3,4))", "$", ".T.", "'it''s, here'" },
            IfcInspector.SplitArgs("'a,b',(#1,#2,(3,4)),$,.T.,'it''s, here'"));

    [Theory]
    [InlineData("'2epLlCGBLMPAfvr1Dr5XvH'", true)]
    [InlineData("'138N8vYxXFrRrF$8SbSJG_'", true)]
    [InlineData("'too short'", false)]
    [InlineData("'2epLlCGBLMPAfvr1Dr5Xv!'", false)]
    [InlineData("#12", false)]
    [InlineData("$", false)]
    public void RecognisesAGlobalId(string arg, bool expected)
        => Assert.Equal(expected, IfcInspector.IsGlobalId(arg));
}
