using System.Text;

namespace BimyRevit.Tests;

/// <summary>
/// Writes small IFC files for the tests, statement by statement, so each test
/// states exactly the file it is about: a schema, a unit, a storey or three,
/// and the handful of elements whose fate it asserts.
///
/// These are deliberately not geometry-complete models — nothing here opens
/// them in Revit. They exercise what the add-in itself reads from an IFC: the
/// header, the entity names, and the leading attributes of rooted entities.
/// </summary>
internal sealed class IfcFixture
{
    private readonly StringBuilder _data = new();
    private readonly string _schema;
    private int _next = 100;
    private int _guid;

    public bool EndMarker { get; set; } = true;

    public IfcFixture(string schema = "IFC4", string unit = "MILLI")
    {
        _schema = schema;
        Raw("#1=IFCPROJECT('0000000000000000000001',$,'Project',$,$,$,$,$,#2);");
        Raw("#2=IFCUNITASSIGNMENT((#3,#4));");
        switch (unit)
        {
            case "FOOT":
                Raw("#3=IFCCONVERSIONBASEDUNIT(#5,.LENGTHUNIT.,'FOOT',#6);");
                break;
            case "METRE":
                Raw("#3=IFCSIUNIT(*,.LENGTHUNIT.,$,.METRE.);");
                break;
            default:
                Raw($"#3=IFCSIUNIT(*,.LENGTHUNIT.,.{unit}.,.METRE.);");
                break;
        }
        Raw("#4=IFCSIUNIT(*,.AREAUNIT.,$,.SQUARE_METRE.);");
    }

    public static string NextGuid(int n) => n.ToString("D22");

    public string Guid() => NextGuid(++_guid + 1000);

    public IfcFixture Raw(string statement)
    {
        _data.Append(statement).Append('\n');
        return this;
    }

    /// <summary>Adds a rooted product and returns its (id, GlobalId).</summary>
    public (int Id, string Guid) Add(string type, string name, bool geometry = true)
    {
        var id = _next++;
        var guid = Guid();
        Raw($"#{id}={type}('{guid}',$,'{name}',$,$,#90,{(geometry ? "#91" : "$")},$);");
        return (id, guid);
    }

    public IfcFixture Storey(string name, double elevation)
    {
        Raw($"#{_next++}=IFCBUILDINGSTOREY('{Guid()}',$,'{name}',$,$,#90,$,$,.ELEMENT.,{elevation.ToString("0.0###", System.Globalization.CultureInfo.InvariantCulture)});");
        return this;
    }

    public IfcFixture Aggregate(int parent, params int[] children)
    {
        Raw($"#{_next++}=IFCRELAGGREGATES('{Guid()}',$,$,$,#{parent},({string.Join(",", children.Select(c => "#" + c))}));");
        return this;
    }

    public string Text()
        => "ISO-10303-21;\nHEADER;\nFILE_DESCRIPTION(('ViewDefinition [CoordinationView]'),'2;1');\n"
           + "FILE_NAME('fixture.ifc','2026-12-17T00:00:00',(''),(''),'test','test','');\n"
           + $"FILE_SCHEMA(('{_schema}'));\nENDSEC;\nDATA;\n"
           + _data
           + (EndMarker ? "ENDSEC;\nEND-ISO-10303-21;\n" : "");
}
