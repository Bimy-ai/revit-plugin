using System.Globalization;
using System.IO;
using System.Text;

namespace BimyRevit.Services.Ifc;

internal enum IfcSchemaFamily
{
    Unknown,
    Ifc2x3,
    Ifc4,
    Ifc4x3,
}

/// <summary>One element the file declares: what it is and how to find it again in Revit.</summary>
internal sealed record IfcElementFact(long Id, string Type, string GlobalId, string? Name, bool HasGeometry);

internal sealed record IfcStoreyFact(string? Name, double? Elevation);

/// <summary>
/// What an IFC file says about itself, read BEFORE Revit touches it.
///
/// Two things depend on this. The pull can refuse a file that is not an IFC at
/// all (an error page, a truncated download, an archive) with a sentence that
/// says so, instead of handing it to Revit's importer and relaying whatever
/// that makes of it. And after the conversion, the elements listed here are
/// what the finished Revit model is checked against, by GlobalId — the only
/// way to say "these 14 did not arrive" rather than "it probably worked".
/// </summary>
internal sealed class IfcFileFacts
{
    public bool IsStep { get; init; }
    public string? SchemaName { get; init; }
    public IfcSchemaFamily Family { get; init; }
    public bool HasDataSection { get; init; }
    /// <summary>False when the file stops before END-ISO-10303-21 — a cut-off download or export.</summary>
    public bool HasEndMarker { get; init; }
    public long EntityCount { get; init; }
    /// <summary>Instances per entity type, upper-case (<c>IFCWALL</c>).</summary>
    public IReadOnlyDictionary<string, int> TypeCounts { get; init; } = new Dictionary<string, int>();
    /// <summary>The physical elements: everything with a GlobalId that is a thing in the building.</summary>
    public IReadOnlyList<IfcElementFact> Elements { get; init; } = Array.Empty<IfcElementFact>();
    public IReadOnlyList<IfcElementFact> Spaces { get; init; } = Array.Empty<IfcElementFact>();
    public IReadOnlyList<IfcStoreyFact> Storeys { get; init; } = Array.Empty<IfcStoreyFact>();
    /// <summary>Instance ids of elements that are assemblies of other elements (a roof of slabs, a stair of flights).</summary>
    public IReadOnlySet<long> AssemblyIds { get; init; } = new HashSet<long>();
    /// <summary>Part → the element it is a part of (a flight → its stair, a lift door → its lift), as IfcRelAggregates says.</summary>
    public IReadOnlyDictionary<long, long> PartOf { get; init; } = new Dictionary<long, long>();
    /// <summary>"millimetres", "metres", "feet"… or null when the file does not say.</summary>
    public string? LengthUnit { get; init; }
    public bool Georeferenced { get; init; }

    public int Count(params string[] types) => types.Sum(t => TypeCounts.GetValueOrDefault(t));

    /// <summary>Why this file cannot be imported at all, or null when it can be tried.</summary>
    public string? Blocker
    {
        get
        {
            if (!IsStep)
                return "What BIMy returned is not an IFC file. Try again in a minute; if it keeps happening, "
                       + "re-import the model in BIMy.";
            if (Family == IfcSchemaFamily.Unknown && string.IsNullOrWhiteSpace(SchemaName))
                return "The IFC file does not name its schema (FILE_SCHEMA is missing), so Revit cannot read it. "
                       + "Export it again from the authoring tool as IFC2x3 or IFC4 and re-import it in BIMy.";
            if (!HasDataSection || EntityCount == 0)
                return "The IFC file is empty — it has a header and no model. "
                       + "Export it again from the authoring tool and re-import it in BIMy.";
            return null;
        }
    }

    /// <summary>Things the user should know before trusting the result. Never blocks the import.</summary>
    public IReadOnlyList<string> Warnings
    {
        get
        {
            var list = new List<string>();
            if (!HasEndMarker)
                list.Add("The IFC file ends abruptly (it has no END-ISO-10303-21 line), so it is probably "
                         + "incomplete: whatever came after the break is not in this model.");
            if (Family == IfcSchemaFamily.Unknown && !string.IsNullOrWhiteSpace(SchemaName))
                list.Add($"The file's schema is {SchemaName}, which this add-in does not know. "
                         + "Revit was asked to read it anyway.");
            if (Family == IfcSchemaFamily.Ifc4x3)
                list.Add("This is an IFC4.3 file. Revit reads its building elements; infrastructure entities "
                         + "(alignments, track, road and bridge parts) arrive as generic geometry or not at all.");
            if (Elements.Count == 0 && Blocker is null)
                list.Add("The IFC file declares no building elements.");
            return list;
        }
    }

    /// <summary>"IFC4, millimetres, 12 storeys" — the one-line identity of the file.</summary>
    public string Describe()
    {
        var parts = new List<string> { string.IsNullOrWhiteSpace(SchemaName) ? "unknown schema" : SchemaName! };
        if (LengthUnit is not null) parts.Add(LengthUnit);
        if (Storeys.Count > 0) parts.Add(Storeys.Count == 1 ? "1 storey" : $"{Storeys.Count} storeys");
        if (Georeferenced) parts.Add("georeferenced");
        return string.Join(", ", parts);
    }
}

/// <summary>
/// A single streaming pass over an IFC STEP file. It is not an IFC parser and
/// must not become one: Revit's importer is the converter, and a second reader
/// of geometry here would be the second authority this add-in has already
/// deleted twice. It reads only what can be read from the text without the
/// schema — the header, the entity names, and the leading attributes every
/// rooted entity shares (GlobalId, Name, Representation).
///
/// Memory stays flat on a file of any size: one statement is held at a time,
/// and only its first <see cref="HeadLimit"/> characters unless the entity is
/// one of the few whose whole argument list matters.
/// </summary>
internal static class IfcInspector
{
    /// <summary>Characters of each statement kept for attribute reading.</summary>
    internal const int HeadLimit = 2048;

    // Entities whose full argument list is needed (they hold id lists).
    private static readonly HashSet<string> ReadWhole = new(StringComparer.Ordinal)
    {
        "IFCRELAGGREGATES", "IFCUNITASSIGNMENT",
    };

    public static IfcFileFacts Inspect(string path)
    {
        // Latin-1: STEP is 7-bit by specification, and a byte-for-char decoding
        // can never throw on the stray bytes real exporters put in strings.
        using var reader = new StreamReader(path, Encoding.Latin1, detectEncodingFromByteOrderMarks: true, 1 << 16);
        return Inspect(reader);
    }

    public static IfcFileFacts InspectText(string text)
    {
        using var reader = new StringReader(text);
        return Inspect(reader);
    }

    public static IfcFileFacts Inspect(TextReader reader)
    {
        var typeCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var elements = new List<IfcElementFact>();
        var spaces = new List<IfcElementFact>();
        var storeys = new List<IfcStoreyFact>();
        var parents = new HashSet<long>();
        var partOf = new Dictionary<long, long>();
        var assignedUnits = new HashSet<long>();
        var lengthUnits = new Dictionary<long, string>();
        string? schema = null;
        var isStep = false;
        var sawAnything = false;
        var inData = false;
        var hasData = false;
        var hasEnd = false;
        long entities = 0;

        foreach (var s in Statements(reader))
        {
            if (!sawAnything)
            {
                sawAnything = true;
                isStep = s.Id is null && s.Keyword.StartsWith("ISO-10303-21", StringComparison.OrdinalIgnoreCase);
                if (!isStep) break;
                continue;
            }

            if (s.Id is null)
            {
                switch (s.Keyword)
                {
                    case "DATA": inData = true; hasData = true; break;
                    case "ENDSEC": inData = false; break;
                    case "FILE_SCHEMA": schema ??= FirstString(s.Args); break;
                    default:
                        if (s.Keyword.StartsWith("END-ISO-10303-21", StringComparison.OrdinalIgnoreCase)) hasEnd = true;
                        break;
                }
                continue;
            }
            if (!inData || s.Keyword.Length == 0) continue;

            entities++;
            var type = s.Keyword;
            typeCounts[type] = typeCounts.GetValueOrDefault(type) + 1;

            switch (type)
            {
                case "IFCUNITASSIGNMENT":
                    foreach (var id in References(s.Args)) assignedUnits.Add(id);
                    continue;
                case "IFCSIUNIT":
                case "IFCCONVERSIONBASEDUNIT":
                case "IFCCONVERSIONBASEDUNITWITHOFFSET":
                    if (LengthUnitName(type, s.Args) is { } unit) lengthUnits[s.Id.Value] = unit;
                    continue;
                case "IFCRELAGGREGATES":
                {
                    var args = SplitArgs(s.Args);
                    if (args.Count >= 5 && Reference(args[4]) is { } parent)
                    {
                        parents.Add(parent);
                        if (args.Count >= 6)
                            foreach (var part in References(args[5])) partOf.TryAdd(part, parent);
                    }
                    continue;
                }
            }

            // Most of a file is geometry. Only a statement that opens with a
            // GlobalId is worth splitting into attributes.
            if (!IsRooted(type) || !OpensWithGlobalId(s.Args)) continue;
            var head = SplitArgs(s.Args);
            if (head.Count < 3 || !IsGlobalId(head[0])) continue;
            var guid = head[0].Trim().Trim('\'');
            var name = StringValue(head[2]);

            if (type == "IFCBUILDINGSTOREY")
            {
                storeys.Add(new IfcStoreyFact(name, head.Count >= 10 ? Number(head[9]) : null));
                continue;
            }

            // IfcProduct: …, ObjectPlacement, Representation at index 6. A `$`
            // there is an element with no shape at all — nothing any importer
            // can show. Unknown (statement cut short) counts as having one.
            var hasGeometry = head.Count < 7 || s.Truncated && head.Count == 7 || head[6].Trim() != "$";
            var fact = new IfcElementFact(s.Id.Value, type, guid, name, hasGeometry);
            if (type == "IFCSPACE") spaces.Add(fact);
            else if (IsElement(type)) elements.Add(fact);
        }

        // The project's length unit is the one its unit assignment names; a
        // file with a single length unit and no assignment still gets an answer.
        var lengthUnit = lengthUnits.Where(kv => assignedUnits.Contains(kv.Key)).Select(kv => kv.Value).FirstOrDefault()
                         ?? (lengthUnits.Count == 1 ? lengthUnits.Values.First() : null);

        return new IfcFileFacts
        {
            IsStep = isStep,
            SchemaName = schema,
            Family = FamilyOf(schema),
            HasDataSection = hasData,
            HasEndMarker = hasEnd,
            EntityCount = entities,
            TypeCounts = typeCounts,
            Elements = elements,
            Spaces = spaces,
            Storeys = storeys,
            AssemblyIds = parents,
            PartOf = partOf,
            LengthUnit = lengthUnit,
            Georeferenced = typeCounts.ContainsKey("IFCMAPCONVERSION"),
        };
    }

    internal static IfcSchemaFamily FamilyOf(string? schema)
    {
        var s = (schema ?? "").Trim().ToUpperInvariant();
        if (s.StartsWith("IFC4X3", StringComparison.Ordinal)) return IfcSchemaFamily.Ifc4x3;
        if (s.StartsWith("IFC4", StringComparison.Ordinal)) return IfcSchemaFamily.Ifc4;
        if (s.StartsWith("IFC2X", StringComparison.Ordinal)) return IfcSchemaFamily.Ifc2x3;
        return IfcSchemaFamily.Unknown;
    }

    // ── Which entities are what ─────────────────────────────────────────────
    // Decided by name, because the schema is not here to ask. The lists err
    // towards calling something an element: an entity wrongly audited shows up
    // in the report as "did not arrive", which is visible; one wrongly ignored
    // would be lost without a word.

    /// <summary>Could carry a GlobalId at all — skips the bulk of a file (geometry, properties) cheaply.</summary>
    private static bool IsRooted(string type)
        => !type.StartsWith("IFCREL", StringComparison.Ordinal)
           && !type.StartsWith("IFCPROPERTY", StringComparison.Ordinal)
           && !type.StartsWith("IFCCARTESIAN", StringComparison.Ordinal)
           && !type.StartsWith("IFCELEMENTQUANTITY", StringComparison.Ordinal);

    private static readonly HashSet<string> NotElements = new(StringComparer.Ordinal)
    {
        // Spatial structure — becomes levels and project information, not elements.
        "IFCPROJECT", "IFCPROJECTLIBRARY", "IFCSITE", "IFCBUILDING", "IFCBUILDINGSTOREY", "IFCSPACE",
        "IFCSPATIALZONE", "IFCFACILITY", "IFCFACILITYPART", "IFCBRIDGE", "IFCBRIDGEPART", "IFCROAD",
        "IFCROADPART", "IFCRAILWAY", "IFCRAILWAYPART", "IFCMARINEFACILITY", "IFCMARINEPART",
        "IFCFACILITYPARTCOMMON",
        // Voids and additions — they shape their host, they are not things.
        "IFCOPENINGELEMENT", "IFCOPENINGSTANDARDCASE", "IFCVOIDINGFEATURE", "IFCPROJECTIONELEMENT",
        "IFCSURFACEFEATURE",
        // Groupings, annotation, connectivity, positioning.
        "IFCGROUP", "IFCZONE", "IFCSYSTEM", "IFCBUILDINGSYSTEM", "IFCDISTRIBUTIONSYSTEM",
        "IFCDISTRIBUTIONCIRCUIT", "IFCSTRUCTURALANALYSISMODEL", "IFCASSET", "IFCINVENTORY",
        "IFCANNOTATION", "IFCGRID", "IFCVIRTUALELEMENT", "IFCDISTRIBUTIONPORT", "IFCREFERENT",
        "IFCLINEARPOSITIONINGELEMENT", "IFCPOSITIONINGELEMENT",
        // Actors, processes, controls, resources.
        "IFCACTOR", "IFCOCCUPANT", "IFCTASK", "IFCPROCEDURE", "IFCEVENT", "IFCWORKPLAN", "IFCWORKSCHEDULE",
        "IFCWORKCALENDAR", "IFCCOSTSCHEDULE", "IFCCOSTITEM", "IFCPERFORMANCEHISTORY", "IFCPERMIT",
        "IFCACTIONREQUEST", "IFCPROJECTORDER", "IFCAPPROVAL",
        // Property and quantity containers that slipped past IsRooted.
        "IFCELEMENTQUANTITY", "IFCMATERIAL", "IFCOWNERHISTORY",
    };

    private static bool IsElement(string type)
        => !NotElements.Contains(type)
           // Property definitions that carry a GlobalId (IfcWindowLiningProperties,
           // IfcDoorPanelProperties, …) describe an element; they are not one.
           && !type.EndsWith("PROPERTIES", StringComparison.Ordinal)
           && !type.EndsWith("TYPE", StringComparison.Ordinal)
           && !type.EndsWith("STYLE", StringComparison.Ordinal)
           && !type.EndsWith("TEMPLATE", StringComparison.Ordinal)
           && !type.StartsWith("IFCALIGNMENT", StringComparison.Ordinal)
           && !type.StartsWith("IFCSTRUCTURAL", StringComparison.Ordinal)
           && !type.StartsWith("IFCPRESENTATION", StringComparison.Ordinal);

    // ── Attribute reading ───────────────────────────────────────────────────

    /// <summary>A GlobalId is 22 characters of IFC's base-64 alphabet, quoted.</summary>
    internal static bool IsGlobalId(string arg)
    {
        var s = arg.Trim();
        if (s.Length != 24 || s[0] != '\'' || s[^1] != '\'') return false;
        for (var i = 1; i < 23; i++)
        {
            var c = s[i];
            if (!(char.IsAsciiLetterOrDigit(c) || c == '_' || c == '$')) return false;
        }
        return true;
    }

    private static bool OpensWithGlobalId(string args)
    {
        var i = 0;
        while (i < args.Length && args[i] == ' ') i++;
        return args.Length - i >= 24 && args[i] == '\'' && args[i + 23] == '\'';
    }

    /// <summary>Splits an argument list at its top-level commas, leaving nested lists and strings whole.</summary>
    internal static List<string> SplitArgs(string args)
    {
        var parts = new List<string>();
        var depth = 0;
        var inString = false;
        var start = 0;
        for (var i = 0; i < args.Length; i++)
        {
            var c = args[i];
            if (inString)
            {
                if (c == '\'') inString = false; // a doubled quote re-enters on the next char
                continue;
            }
            switch (c)
            {
                case '\'': inString = true; break;
                case '(': depth++; break;
                case ')': depth--; break;
                case ',' when depth == 0:
                    parts.Add(args[start..i]);
                    start = i + 1;
                    break;
            }
        }
        if (start < args.Length || parts.Count > 0) parts.Add(args[start..]);
        return parts;
    }

    internal static string? StringValue(string arg)
    {
        var s = arg.Trim();
        if (s.Length < 2 || s[0] != '\'' || s[^1] != '\'') return null;
        var text = DecodeString(s[1..^1].Replace("''", "'"));
        return string.IsNullOrWhiteSpace(text) ? null : text;
    }

    /// <summary>
    /// STEP's string escapes: <c>\X2\00E9\X0\</c> (UTF-16), <c>\X4\…\X0\</c>
    /// (UTF-32), <c>\X\E9</c> (one Latin-1 byte), <c>\S\x</c> (high half of
    /// ISO 8859-1). Names in the summary should read as the user wrote them.
    /// </summary>
    internal static string DecodeString(string s)
    {
        if (s.IndexOf('\\') < 0) return s;
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] != '\\' || i + 2 >= s.Length) { sb.Append(s[i]); continue; }

            if (s.AsSpan(i).StartsWith("\\X2\\") || s.AsSpan(i).StartsWith("\\X4\\"))
            {
                var width = s[i + 2] == '2' ? 4 : 8;
                var end = s.IndexOf("\\X0\\", i + 4, StringComparison.Ordinal);
                if (end < 0) { sb.Append(s[i]); continue; }
                var hex = s[(i + 4)..end];
                for (var k = 0; k + width <= hex.Length; k += width)
                {
                    if (int.TryParse(hex.AsSpan(k, width), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var code)
                        && code is >= 0 and <= 0x10FFFF && code is < 0xD800 or > 0xDFFF)
                        sb.Append(char.ConvertFromUtf32(code));
                }
                i = end + 3;
            }
            else if (s.AsSpan(i).StartsWith("\\X\\") && i + 4 < s.Length
                     && int.TryParse(s.AsSpan(i + 3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var b))
            {
                sb.Append((char)b);
                i += 4;
            }
            else if (s.AsSpan(i).StartsWith("\\S\\") && i + 3 < s.Length)
            {
                sb.Append((char)(s[i + 3] + 128));
                i += 3;
            }
            else if (s[i + 1] == '\\')
            {
                sb.Append('\\');
                i++;
            }
            else sb.Append(s[i]);
        }
        return sb.ToString();
    }

    private static string? FirstString(string args)
    {
        var a = args.IndexOf('\'');
        if (a < 0) return null;
        var b = args.IndexOf('\'', a + 1);
        return b < 0 ? null : args[(a + 1)..b].Trim();
    }

    private static double? Number(string arg)
        => double.TryParse(arg.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;

    internal static long? Reference(string arg)
    {
        var s = arg.Trim();
        return s.Length > 1 && s[0] == '#' && long.TryParse(s.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? id
            : null;
    }

    internal static IEnumerable<long> References(string args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i] != '#') continue;
            var j = i + 1;
            while (j < args.Length && char.IsAsciiDigit(args[j])) j++;
            if (j > i + 1 && long.TryParse(args.AsSpan(i + 1, j - i - 1), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
                yield return id;
            i = j - 1;
        }
    }

    private static string? LengthUnitName(string type, string argsText)
    {
        var args = SplitArgs(argsText);
        if (args.Count < 3 || !args[1].Contains("LENGTHUNIT", StringComparison.OrdinalIgnoreCase)) return null;

        if (type == "IFCSIUNIT")
        {
            // (Dimensions, UnitType, Prefix, Name)
            var prefix = args[2].Trim().Trim('.').ToUpperInvariant();
            return prefix switch
            {
                "MILLI" => "millimetres",
                "CENTI" => "centimetres",
                "DECI" => "decimetres",
                "KILO" => "kilometres",
                "" or "$" => "metres",
                _ => prefix.ToLowerInvariant() + "metres",
            };
        }

        // (Dimensions, UnitType, Name, ConversionFactor)
        var name = (StringValue(args[2]) ?? "").Trim().ToUpperInvariant();
        return name switch
        {
            "FOOT" or "FEET" => "feet",
            "INCH" or "INCHES" => "inches",
            "YARD" => "yards",
            "MILE" => "miles",
            "" => null,
            _ => name.ToLowerInvariant(),
        };
    }

    // ── The statement reader ────────────────────────────────────────────────

    /// <summary>
    /// One STEP statement: <c>#12=IFCWALL(…);</c> has an id, a keyword and its
    /// arguments; <c>FILE_SCHEMA(('IFC4'));</c> and <c>DATA;</c> have no id.
    /// </summary>
    internal readonly record struct Statement(long? Id, string Keyword, string Args, bool Truncated);

    internal static IEnumerable<Statement> Statements(TextReader reader)
        => Statements(reader, ReadWhole.Contains);

    /// <param name="readWhole">Which keywords keep their whole argument list; the rest are cut at <see cref="HeadLimit"/>.</param>
    internal static IEnumerable<Statement> Statements(TextReader reader, Func<string, bool> readWhole)
    {
        var text = new StringBuilder(HeadLimit + 64);
        var buffer = new char[1 << 15];
        var inString = false;
        var inComment = false;
        var keepWhole = false;
        var decided = false;   // has the keyword been seen, so keepWhole is settled
        var truncated = false;
        var prev = '\0';
        int read;

        while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
        {
            for (var i = 0; i < read; i++)
            {
                var c = buffer[i];

                if (inComment)
                {
                    if (prev == '*' && c == '/') { inComment = false; c = '\0'; }
                    prev = c;
                    continue;
                }
                if (inString)
                {
                    if (c == '\'') inString = false;
                    Append(c);
                    prev = c;
                    continue;
                }
                if (prev == '/' && c == '*')
                {
                    inComment = true;
                    if (text.Length > 0 && text[^1] == '/') text.Length--;
                    prev = '\0';
                    continue;
                }

                if (c == ';')
                {
                    var statement = Parse(text, truncated);
                    text.Clear();
                    decided = false;
                    keepWhole = false;
                    truncated = false;
                    prev = '\0';
                    if (statement is { } s) yield return s;
                    continue;
                }

                if (c == '\'') inString = true;
                if (c == '(' && !decided)
                {
                    decided = true;
                    keepWhole = readWhole(KeywordOf(text));
                }
                if (!(char.IsWhiteSpace(c) && text.Length == 0)) Append(c == '\r' || c == '\n' || c == '\t' ? ' ' : c);
                prev = c;
            }
        }

        // No terminating semicolon: a cut-off file. The fragment is not a
        // statement and is deliberately not reported as one.
        yield break;

        void Append(char c)
        {
            if (keepWhole || text.Length < HeadLimit) text.Append(c);
            else truncated = true;
        }
    }

    private static string KeywordOf(StringBuilder text)
    {
        var s = text.ToString();
        var eq = s.IndexOf('=');
        if (s.Length > 0 && s[0] == '#' && eq > 0) s = s[(eq + 1)..];
        return s.Trim().ToUpperInvariant();
    }

    private static Statement? Parse(StringBuilder text, bool truncated)
    {
        var s = text.ToString().Trim();
        if (s.Length == 0) return null;

        long? id = null;
        if (s[0] == '#')
        {
            var eq = s.IndexOf('=');
            if (eq < 0 || !long.TryParse(s.AsSpan(1, eq - 1).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n))
                return null; // malformed instance — skipped, the scan goes on
            id = n;
            s = s[(eq + 1)..].TrimStart();
        }

        var open = s.IndexOf('(');
        if (open < 0) return new Statement(id, s.Trim().ToUpperInvariant(), "", truncated);

        var keyword = s[..open].Trim().ToUpperInvariant();
        var close = truncated ? -1 : s.LastIndexOf(')');
        var args = close > open ? s[(open + 1)..close] : s[(open + 1)..];
        return new Statement(id, keyword, args, truncated);
    }
}
