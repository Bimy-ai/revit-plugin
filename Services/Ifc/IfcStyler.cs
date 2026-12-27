using System.IO;
using System.Text;

namespace BimyRevit.Services.Ifc;

/// <summary>
/// Makes Revit's IFC importer paint each element in its own material.
///
/// An IFC says what an element is made of in two places. Its material
/// (<c>IfcRelAssociatesMaterial</c>, often carrying a colour through
/// <c>IfcMaterialDefinitionRepresentation</c>) is what the element IS; a style
/// on a piece of its geometry (<c>IfcStyledItem</c>) is how that piece LOOKS.
/// Revit's importer only colours geometry by the second. A wall still gets its
/// material, because it becomes a real Wall with layers; but anything that
/// arrives as a family — a dome, a stair, a slab, a ceiling, a lift — gets
/// faces with no material at all, and is drawn in its category's default: a
/// marble dome turns Revit's dark-green "Default Roof", a concrete slab
/// "Default Floor" grey. In BIMy the same model is white marble and concrete.
///
/// So before Revit reads the file, this writes a copy in which every piece of
/// body geometry that has no style of its own is given the style of its
/// element's material — the exact style the file already declares for that
/// material, referenced, not invented. Nothing is removed or changed; a piece
/// that is styled already (a window's glass) keeps its own. A file whose
/// materials carry no colour, or whose geometry is all styled, is left alone
/// and opened as it is.
///
/// Like <see cref="IfcInspector"/> this reads text, not geometry: one streaming
/// pass collects the few entities that link an element to its material and its
/// geometry, and the copy is the original bytes with the new styled items
/// inserted before the data section ends.
/// </summary>
internal static class IfcStyler
{
    internal sealed record Outcome(int StyledItems, int Elements, string? Path);

    // Entities whose links are followed — their whole argument lists are kept.
    private static readonly HashSet<string> Links = new(StringComparer.Ordinal)
    {
        "IFCMATERIAL", "IFCMATERIALLAYER", "IFCMATERIALLAYERSET", "IFCMATERIALLAYERSETUSAGE",
        "IFCMATERIALPROFILE", "IFCMATERIALPROFILESET", "IFCMATERIALPROFILESETUSAGE",
        "IFCMATERIALCONSTITUENT", "IFCMATERIALCONSTITUENTSET", "IFCMATERIALLIST",
        "IFCMATERIALDEFINITIONREPRESENTATION", "IFCSTYLEDREPRESENTATION", "IFCSTYLEDITEM",
        "IFCRELASSOCIATESMATERIAL", "IFCRELDEFINESBYTYPE",
        "IFCPRODUCTDEFINITIONSHAPE", "IFCSHAPEREPRESENTATION", "IFCMAPPEDITEM", "IFCREPRESENTATIONMAP",
    };

    // Products whose geometry is not a thing with a surface to paint.
    private static readonly HashSet<string> Unpainted = new(StringComparer.Ordinal)
    {
        "IFCOPENINGELEMENT", "IFCOPENINGSTANDARDCASE", "IFCVOIDINGFEATURE", "IFCSPACE", "IFCSPATIALZONE",
        "IFCANNOTATION", "IFCGRID", "IFCVIRTUALELEMENT", "IFCPROJECT",
    };

    /// <summary>
    /// Writes <c>&lt;name&gt;.styled.ifc</c> beside <paramref name="ifcPath"/> when the
    /// file has unstyled geometry whose material has a colour; otherwise writes
    /// nothing and returns a null path, meaning "open the original".
    /// </summary>
    public static Outcome Prepare(string ifcPath)
    {
        Plan plan;
        using (var reader = new StreamReader(ifcPath, Encoding.Latin1, detectEncodingFromByteOrderMarks: true, 1 << 16))
            plan = MakePlan(reader);
        if (plan.Statements.Count == 0) return new Outcome(0, plan.Elements, null);

        var dir = Path.GetDirectoryName(Path.GetFullPath(ifcPath))!;
        var styled = Path.Combine(dir, Path.GetFileNameWithoutExtension(ifcPath) + ".styled.ifc");
        if (!WriteWith(ifcPath, styled, plan.Statements)) return new Outcome(0, plan.Elements, null);
        return new Outcome(plan.Statements.Count, plan.Elements, styled);
    }

    internal sealed record Plan(List<string> Statements, int Elements);

    /// <summary>The styled items to add, as complete statements with fresh ids.</summary>
    internal static Plan MakePlan(TextReader reader)
    {
        var defs = new Dictionary<long, (string Keyword, List<string> Args)>();
        var products = new List<(long Id, long Shape)>();
        var styledItems = new HashSet<long>();
        var materialOf = new Dictionary<long, long>();
        var typeOf = new Dictionary<long, long>();
        long maxId = 0;
        var inData = false;
        var complete = false;

        foreach (var s in IfcInspector.Statements(reader, Links.Contains))
        {
            if (s.Id is not { } id)
            {
                if (s.Keyword == "DATA") inData = true;
                else if (s.Keyword == "ENDSEC" && inData) { inData = false; complete = true; }
                continue;
            }
            if (!inData) continue;
            maxId = Math.Max(maxId, id);

            if (Links.Contains(s.Keyword))
            {
                var args = IfcInspector.SplitArgs(s.Args);
                switch (s.Keyword)
                {
                    case "IFCSTYLEDITEM":
                        if (args.Count > 0 && IfcInspector.Reference(args[0]) is { } item) styledItems.Add(item);
                        break;
                    case "IFCRELASSOCIATESMATERIAL":
                        if (args.Count > 5 && IfcInspector.Reference(args[5]) is { } material)
                            foreach (var o in IfcInspector.References(args[4])) materialOf.TryAdd(o, material);
                        continue;
                    case "IFCRELDEFINESBYTYPE":
                        if (args.Count > 5 && IfcInspector.Reference(args[5]) is { } type)
                            foreach (var o in IfcInspector.References(args[4])) typeOf.TryAdd(o, type);
                        continue;
                }
                defs[id] = (s.Keyword, args);
                continue;
            }

            // A product: GlobalId first, Representation seventh.
            if (Unpainted.Contains(s.Keyword) || s.Keyword.StartsWith("IFCREL", StringComparison.Ordinal)) continue;
            var head = s.Args.TrimStart();
            if (head.Length < 24 || head[0] != '\'' || head[23] != '\'') continue;
            var attrs = IfcInspector.SplitArgs(s.Args);
            if (attrs.Count > 6 && IfcInspector.Reference(attrs[6]) is { } shape) products.Add((id, shape));
        }

        // A cut-off file is opened as it is: appending to it could only make it worse.
        if (!complete) return new Plan(new List<string>(), 0);

        var stylesOfMaterial = MaterialStyles(defs);
        if (stylesOfMaterial.Count == 0) return new Plan(new List<string>(), 0);

        var memo = new Dictionary<long, string?>();
        var added = new List<string>();
        var done = new HashSet<long>();
        var elements = 0;
        var next = maxId + 1;

        foreach (var (productId, shapeId) in products)
        {
            if (!materialOf.TryGetValue(productId, out var material)
                && !(typeOf.TryGetValue(productId, out var typeId) && materialOf.TryGetValue(typeId, out material)))
                continue;
            var styles = StyleOf(material, defs, stylesOfMaterial, memo, 0);
            if (styles is null) continue;
            if (!defs.TryGetValue(shapeId, out var shape) || shape.Keyword != "IFCPRODUCTDEFINITIONSHAPE" || shape.Args.Count < 3) continue;

            var any = false;
            foreach (var repId in IfcInspector.References(shape.Args[2]))
            {
                if (!defs.TryGetValue(repId, out var rep) || rep.Keyword != "IFCSHAPEREPRESENTATION" || rep.Args.Count < 4) continue;
                if (!IsBody(rep.Args[1])) continue;
                foreach (var item in IfcInspector.References(rep.Args[3]))
                {
                    if (styledItems.Contains(item) || !done.Add(item)) continue;
                    if (HasOwnStyle(item, defs, styledItems, 0)) continue;
                    added.Add($"#{next++}=IFCSTYLEDITEM(#{item},{styles},$);");
                    any = true;
                }
            }
            if (any) elements++;
        }
        return new Plan(added, elements);
    }

    /// <summary>"Body" (or unnamed) representations are what is drawn; axes, footprints and boxes are not.</summary>
    private static bool IsBody(string identifier)
    {
        var name = IfcInspector.StringValue(identifier);
        return name is null
               || name.Equals("Body", StringComparison.OrdinalIgnoreCase)
               || name.Equals("Facetation", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A mapped item whose shared geometry is styled inside already keeps those styles.</summary>
    private static bool HasOwnStyle(long item, Dictionary<long, (string Keyword, List<string> Args)> defs, HashSet<long> styled, int depth)
    {
        if (depth > 4 || !defs.TryGetValue(item, out var mapped) || mapped.Keyword != "IFCMAPPEDITEM" || mapped.Args.Count < 1) return false;
        if (IfcInspector.Reference(mapped.Args[0]) is not { } mapId || !defs.TryGetValue(mapId, out var map) || map.Args.Count < 2) return false;
        if (IfcInspector.Reference(map.Args[1]) is not { } repId || !defs.TryGetValue(repId, out var rep) || rep.Args.Count < 4) return false;
        foreach (var inner in IfcInspector.References(rep.Args[3]))
            if (styled.Contains(inner) || HasOwnStyle(inner, defs, styled, depth + 1)) return true;
        return false;
    }

    /// <summary>Each material's declared style list, as written: <c>(#22573)</c>.</summary>
    private static Dictionary<long, string> MaterialStyles(Dictionary<long, (string Keyword, List<string> Args)> defs)
    {
        var result = new Dictionary<long, string>();
        foreach (var (_, def) in defs)
        {
            // IfcMaterialDefinitionRepresentation(Name, Description, Representations, RepresentedMaterial)
            if (def.Keyword != "IFCMATERIALDEFINITIONREPRESENTATION" || def.Args.Count < 4) continue;
            if (IfcInspector.Reference(def.Args[3]) is not { } material || result.ContainsKey(material)) continue;
            foreach (var repId in IfcInspector.References(def.Args[2]))
            {
                // IfcStyledRepresentation(ContextOfItems, Identifier, Type, Items)
                if (!defs.TryGetValue(repId, out var rep) || rep.Keyword != "IFCSTYLEDREPRESENTATION" || rep.Args.Count < 4) continue;
                foreach (var itemId in IfcInspector.References(rep.Args[3]))
                {
                    // IfcStyledItem(Item, Styles, Name)
                    if (!defs.TryGetValue(itemId, out var item) || item.Keyword != "IFCSTYLEDITEM" || item.Args.Count < 2) continue;
                    var styles = item.Args[1].Trim();
                    if (styles.StartsWith('(') && styles.Contains('#')) { result[material] = styles; break; }
                }
                if (result.ContainsKey(material)) break;
            }
        }
        return result;
    }

    /// <summary>
    /// The style an element of this material should wear: a material's own; a
    /// layer set's thickest coloured layer; a profile set's, constituent set's
    /// or list's first coloured material.
    /// </summary>
    private static string? StyleOf(
        long id, Dictionary<long, (string Keyword, List<string> Args)> defs, Dictionary<long, string> styles,
        Dictionary<long, string?> memo, int depth)
    {
        if (memo.TryGetValue(id, out var known)) return known;
        if (depth > 6 || !defs.TryGetValue(id, out var def)) return null;
        string? found = null;
        var a = def.Args;
        switch (def.Keyword)
        {
            case "IFCMATERIAL":
                styles.TryGetValue(id, out found);
                break;
            case "IFCMATERIALLAYERSETUSAGE":
            case "IFCMATERIALPROFILESETUSAGE":
                if (a.Count > 0 && IfcInspector.Reference(a[0]) is { } set) found = StyleOf(set, defs, styles, memo, depth + 1);
                break;
            case "IFCMATERIALLAYERSET":
            {
                // IfcMaterialLayerSet(MaterialLayers, …); IfcMaterialLayer(Material, LayerThickness, …)
                var best = -1.0;
                foreach (var layerId in a.Count > 0 ? IfcInspector.References(a[0]) : Enumerable.Empty<long>())
                {
                    if (!defs.TryGetValue(layerId, out var layer) || layer.Args.Count < 2) continue;
                    if (IfcInspector.Reference(layer.Args[0]) is not { } m) continue;
                    var style = StyleOf(m, defs, styles, memo, depth + 1);
                    var thickness = double.TryParse(layer.Args[1].Trim(), System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out var t) ? t : 0;
                    if (style is not null && thickness > best) { best = thickness; found = style; }
                }
                break;
            }
            default:
                // Sets, lists, profiles, constituents: the first coloured material they reach.
                foreach (var part in a.SelectMany(IfcInspector.References))
                {
                    if (!defs.TryGetValue(part, out var p) || !p.Keyword.StartsWith("IFCMATERIAL", StringComparison.Ordinal)
                        || p.Keyword == "IFCMATERIALDEFINITIONREPRESENTATION") continue;
                    found = StyleOf(part, defs, styles, memo, depth + 1);
                    if (found is not null) break;
                }
                break;
        }
        memo[id] = found;
        return found;
    }

    /// <summary>
    /// Copies the file byte for byte, with <paramref name="statements"/> inserted
    /// just before the data section's closing ENDSEC (the last one in the file).
    /// </summary>
    internal static bool WriteWith(string source, string target, IReadOnlyList<string> statements)
    {
        var bytes = File.ReadAllBytes(source);
        var marker = Encoding.ASCII.GetBytes("ENDSEC");
        var at = bytes.AsSpan().LastIndexOf(marker);
        if (at < 0) return false;
        // Start of that line, so the insertion sits on lines of its own.
        var lineStart = at;
        while (lineStart > 0 && bytes[lineStart - 1] != (byte)'\n' && bytes[lineStart - 1] != (byte)';') lineStart--;

        var block = new StringBuilder();
        if (lineStart > 0 && bytes[lineStart - 1] == (byte)';') block.Append('\n');
        foreach (var s in statements) block.Append(s).Append('\n');

        using var output = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        output.Write(bytes, 0, lineStart);
        var added = Encoding.ASCII.GetBytes(block.ToString());
        output.Write(added, 0, added.Length);
        output.Write(bytes, lineStart, bytes.Length - lineStart);
        return true;
    }
}
