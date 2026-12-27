using System.IO;
using BimyRevit.Services.Ifc;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// Revit's IFC importer colours geometry by its own styles only, so a marble
/// dome whose marble is said by its MATERIAL arrives in "Default Roof" green.
/// The styler gives such geometry its material's style before Revit reads the
/// file — and must touch nothing else: not geometry that has a style, not
/// geometry that is not drawn, not a file it cannot finish reading.
/// </summary>
public class IfcStylerTests
{
    // A material with a colour, the way BIMy and most exporters write it.
    private const string Marble =
        "#50=IFCMATERIAL('Marble',$,$);\n" +
        "#51=IFCCOLOURRGB($,0.95,0.94,0.91);\n" +
        "#52=IFCSURFACESTYLESHADING(#51,0.);\n" +
        "#53=IFCSURFACESTYLE('Marble',.BOTH.,(#52));\n" +
        "#54=IFCSTYLEDITEM($,(#53),$);\n" +
        "#55=IFCSTYLEDREPRESENTATION(#18,'Style','Material',(#54));\n" +
        "#56=IFCMATERIALDEFINITIONREPRESENTATION($,$,(#55),#50);\n";

    /// <summary>A product with a Body representation of one item (#id+1) and an Axis one (#id+3).</summary>
    private static string Product(int id, string type = "IFCROOF")
        => $"#{id + 1}=IFCEXTRUDEDAREASOLID(#9,#9,#9,1.);\n"
           + $"#{id + 2}=IFCSHAPEREPRESENTATION(#18,'Body','SweptSolid',(#{id + 1}));\n"
           + $"#{id + 3}=IFCPOLYLINE((#9,#9));\n"
           + $"#{id + 4}=IFCSHAPEREPRESENTATION(#18,'Axis','Curve2D',(#{id + 3}));\n"
           + $"#{id + 5}=IFCPRODUCTDEFINITIONSHAPE($,$,(#{id + 4},#{id + 2}));\n"
           + $"#{id}={type}('{IfcFixture.NextGuid(id)}',$,'Thing',$,$,#90,#{id + 5},$,$);\n";

    private static IfcStyler.Plan Plan(string data, bool complete = true)
        => IfcStyler.MakePlan(new StringReader(
            "ISO-10303-21;\nHEADER;\nFILE_SCHEMA(('IFC4'));\nENDSEC;\nDATA;\n" + data
            + (complete ? "ENDSEC;\nEND-ISO-10303-21;\n" : "")));

    [Fact]
    public void GeometryOnlyItsMaterialColoursGetsThatMaterialsStyle()
    {
        var plan = Plan(Marble + Product(100) + "#200=IFCRELASSOCIATESMATERIAL('0000000000000000000200',$,$,$,(#100),#50);\n");

        Assert.Equal(1, plan.Elements);
        // The body item, with the material's own style list; a fresh id past the last one.
        Assert.Equal("#201=IFCSTYLEDITEM(#101,(#53),$);", Assert.Single(plan.Statements));
    }

    [Fact]
    public void GeometryWithAStyleOfItsOwnKeepsIt()
    {
        var plan = Plan(Marble + Product(100)
                        + "#200=IFCRELASSOCIATESMATERIAL('0000000000000000000200',$,$,$,(#100),#50);\n"
                        + "#201=IFCSTYLEDITEM(#101,(#53),$);\n");

        Assert.Empty(plan.Statements);
    }

    [Fact]
    public void SharedGeometryStyledInsideIsLeftAlone()
    {
        // A window type's frame and glass are styled in its representation map;
        // a style on the occurrence would paint over the glass.
        var plan = Plan(Marble
                        + "#60=IFCEXTRUDEDAREASOLID(#9,#9,#9,1.);\n"
                        + "#61=IFCSTYLEDITEM(#60,(#53),$);\n"
                        + "#62=IFCSHAPEREPRESENTATION(#18,'Body','SweptSolid',(#60));\n"
                        + "#63=IFCREPRESENTATIONMAP(#9,#62);\n"
                        + "#64=IFCMAPPEDITEM(#63,#9);\n"
                        + "#65=IFCSHAPEREPRESENTATION(#18,'Body','MappedRepresentation',(#64));\n"
                        + "#66=IFCPRODUCTDEFINITIONSHAPE($,$,(#65));\n"
                        + "#67=IFCWINDOW('0000000000000000000067',$,'Window',$,$,#90,#66,$,$,$,$,$,$);\n"
                        + "#68=IFCMAPPEDITEM(#63,#9);\n"
                        + "#200=IFCRELASSOCIATESMATERIAL('0000000000000000000200',$,$,$,(#67),#50);\n");

        Assert.Empty(plan.Statements);
    }

    [Fact]
    public void SharedGeometryWithNoStyleIsStyledWhereItIsPlaced()
    {
        var plan = Plan(Marble
                        + "#60=IFCFACETEDBREP(#9);\n"
                        + "#62=IFCSHAPEREPRESENTATION(#18,'Body','Brep',(#60));\n"
                        + "#63=IFCREPRESENTATIONMAP(#9,#62);\n"
                        + "#64=IFCMAPPEDITEM(#63,#9);\n"
                        + "#65=IFCSHAPEREPRESENTATION(#18,'Body','MappedRepresentation',(#64));\n"
                        + "#66=IFCPRODUCTDEFINITIONSHAPE($,$,(#65));\n"
                        + "#67=IFCROOF('0000000000000000000067',$,'Dome',$,$,#90,#66,$,$);\n"
                        + "#200=IFCRELASSOCIATESMATERIAL('0000000000000000000200',$,$,$,(#67),#50);\n");

        Assert.Equal("#201=IFCSTYLEDITEM(#64,(#53),$);", Assert.Single(plan.Statements));
    }

    [Fact]
    public void AnElementTakesItsTypesMaterialWhenItHasNone()
    {
        var plan = Plan(Marble + Product(100)
                        + "#150=IFCROOFTYPE('0000000000000000000150',$,'Dome',$,$,$,$,$,$,.DOME_ROOF.);\n"
                        + "#151=IFCRELDEFINESBYTYPE('0000000000000000000151',$,$,$,(#100),#150);\n"
                        + "#200=IFCRELASSOCIATESMATERIAL('0000000000000000000200',$,$,$,(#150),#50);\n");

        Assert.Single(plan.Statements);
    }

    [Fact]
    public void ALayeredElementWearsItsThickestColouredLayer()
    {
        var plan = Plan(Marble
                        + "#57=IFCMATERIAL('Plaster',$,$);\n"
                        + "#58=IFCSURFACESTYLE('Plaster',.BOTH.,(#52));\n"
                        + "#59=IFCSTYLEDITEM($,(#58),$);\n"
                        + "#60=IFCSTYLEDREPRESENTATION(#18,'Style','Material',(#59));\n"
                        + "#61=IFCMATERIALDEFINITIONREPRESENTATION($,$,(#60),#57);\n"
                        + "#70=IFCMATERIALLAYER(#57,0.015,$,$,$,$,$);\n"
                        + "#71=IFCMATERIALLAYER(#50,0.3,$,$,$,$,$);\n"
                        + "#72=IFCMATERIALLAYER(#57,0.015,$,$,$,$,$);\n"
                        + "#73=IFCMATERIALLAYERSET((#70,#71,#72),'Wall',$);\n"
                        + "#74=IFCMATERIALLAYERSETUSAGE(#73,.AXIS2.,.POSITIVE.,0.,$);\n"
                        + Product(100, "IFCWALL")
                        + "#200=IFCRELASSOCIATESMATERIAL('0000000000000000000200',$,$,$,(#100),#74);\n");

        Assert.Equal("#201=IFCSTYLEDITEM(#101,(#53),$);", Assert.Single(plan.Statements));
    }

    [Fact]
    public void AMaterialWithNoColourChangesNothing()
    {
        var plan = Plan("#50=IFCMATERIAL('Mystery',$,$);\n" + Product(100)
                        + "#200=IFCRELASSOCIATESMATERIAL('0000000000000000000200',$,$,$,(#100),#50);\n");

        Assert.Empty(plan.Statements);
    }

    [Fact]
    public void VoidsAreNotPainted()
    {
        var plan = Plan(Marble + Product(100, "IFCOPENINGELEMENT")
                        + "#200=IFCRELASSOCIATESMATERIAL('0000000000000000000200',$,$,$,(#100),#50);\n");

        Assert.Empty(plan.Statements);
    }

    [Fact]
    public void ACutOffFileIsOpenedAsItIs()
    {
        var plan = Plan(Marble + Product(100) + "#200=IFCRELASSOCIATESMATERIAL('0000000000000000000200',$,$,$,(#100),#50);\n",
            complete: false);

        Assert.Empty(plan.Statements);
    }

    [Fact]
    public void TheCopyIsTheOriginalWithTheStylesBeforeTheEndOfData()
    {
        var dir = Directory.CreateTempSubdirectory("bimy-styler-");
        try
        {
            var source = Path.Combine(dir.FullName, "model.ifc");
            var original = "ISO-10303-21;\r\nHEADER;\r\nFILE_SCHEMA(('IFC4'));\r\nENDSEC;\r\nDATA;\r\n"
                           + (Marble + Product(100)).Replace("\n", "\r\n")
                           + "#200=IFCRELASSOCIATESMATERIAL('0000000000000000000200',$,$,$,(#100),#50);\r\n"
                           + "ENDSEC;\r\nEND-ISO-10303-21;\r\n";
            File.WriteAllText(source, original);

            var outcome = IfcStyler.Prepare(source);

            Assert.Equal((1, 1), (outcome.StyledItems, outcome.Elements));
            Assert.Equal(Path.Combine(dir.FullName, "model.styled.ifc"), outcome.Path);
            var styled = File.ReadAllText(outcome.Path!);
            var cut = original.LastIndexOf("ENDSEC;", StringComparison.Ordinal);
            Assert.Equal(original[..cut] + "#201=IFCSTYLEDITEM(#101,(#53),$);\n" + original[cut..], styled);
            // Still a whole, readable IFC with the same elements.
            var facts = IfcInspector.InspectText(styled);
            Assert.True(facts.HasEndMarker);
            Assert.Equal("IFCROOF", Assert.Single(facts.Elements).Type);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public void NothingToStyleMeansNoCopy()
    {
        var dir = Directory.CreateTempSubdirectory("bimy-styler-");
        try
        {
            var source = Path.Combine(dir.FullName, "model.ifc");
            File.WriteAllText(source, "ISO-10303-21;\nHEADER;\nFILE_SCHEMA(('IFC4'));\nENDSEC;\nDATA;\n"
                                      + Product(100) + "ENDSEC;\nEND-ISO-10303-21;\n");

            var outcome = IfcStyler.Prepare(source);

            Assert.Null(outcome.Path);
            Assert.Single(Directory.GetFiles(dir.FullName));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
