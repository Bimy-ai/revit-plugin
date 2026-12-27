using System.Text;

namespace BimyRevit.Services.Ifc;

/// <summary>What kind of Revit element an IFC element became.</summary>
internal enum ArrivalKind
{
    /// <summary>
    /// The element Revit itself would have made: a Wall, a Room, a door or
    /// column family instance — parameters, hosting and joins included.
    /// </summary>
    Native,
    /// <summary>
    /// A family standing in for a system element (a floor, roof, ceiling,
    /// stair or wall whose shape Revit could not express as one): it is in the
    /// right category, schedules and tags, and is edited as a family rather
    /// than by its sketch.
    /// </summary>
    Family,
    /// <summary>A DirectShape: right category, shape and properties, with no parameters to flex.</summary>
    Fixed,
}

/// <summary>One Revit element that carries an IFC GlobalId, as read from the converted document.</summary>
internal sealed record ArrivedElement(string GlobalId, string Category, ArrivalKind Kind);

/// <summary>What the converted Revit document holds, in the terms the report needs.</summary>
internal sealed class IfcArrival
{
    public IReadOnlyDictionary<string, ArrivedElement> ByGlobalId { get; init; }
        = new Dictionary<string, ArrivedElement>();
    public int Levels { get; init; }

    // Physical elements in the document whose IfcGUID is not one the file
    // declared. Revit builds repeated identical elements (one shape placed
    // many times — sleepers, windows of one type) as COPIES of the first, and
    // a copy gets a fresh IfcGUID instead of the GlobalId it stands for. They
    // arrived; they just cannot be matched to the file one by one.
    public int UnidentifiedNative { get; init; }
    public int UnidentifiedFamily { get; init; }
    public int UnidentifiedFixed { get; init; }
    public int UnidentifiedSpaces { get; init; }
    public int Unidentified => UnidentifiedNative + UnidentifiedFamily + UnidentifiedFixed;
}

/// <summary>
/// The reckoning after an IFC pull: every element the file declared, against
/// what Revit actually holds — matched by GlobalId, so it is a statement of
/// fact and not an estimate from category totals. Where Revit did not keep a
/// GlobalId (it builds repeated identical elements as copies), the report says
/// exactly that, and counts a loss only for what the model cannot account for.
///
/// It answers the three questions a user has about an imported model, in the
/// order they matter: did everything arrive; which of it is a real Revit
/// element they can edit and which is fixed geometry; and for what is missing,
/// is that the file's doing (no geometry) or Revit's (could not convert).
/// Nothing is dropped without a line here.
/// </summary>
internal sealed class IfcImportReport
{
    /// <summary>One IFC entity type's journey into Revit.</summary>
    internal sealed record TypeLine(
        string Type, int Declared, int Native, int Family, int Fixed, int Assemblies, int NoGeometry, int Unmatched,
        int Merged = 0)
    {
        /// <summary>Found in Revit under their own GlobalId, or inside an assembly that was.</summary>
        public int Arrived => Native + Family + Fixed + Merged;
    }

    public IReadOnlyList<TypeLine> Lines { get; }
    public int Declared { get; }
    public int Native { get; }
    public int Family { get; }
    public int Fixed { get; }
    public int Arrived => Native + Family + Fixed;
    /// <summary>Assemblies that exist only through their parts (a roof of slabs) — not a loss.</summary>
    public int Assemblies { get; }
    /// <summary>Declared with no shape in the file — nothing to show, the file's doing.</summary>
    public int NoGeometry { get; }
    /// <summary>
    /// Parts of an assembly that Revit built as one element (a stair's flights
    /// and landing, a lift's doors and rails), found through another member's
    /// GlobalId — in the model, inside that element.
    /// </summary>
    public int Merged { get; }
    /// <summary>Have geometry in the file and were not found in Revit under their GlobalId.</summary>
    public int Unmatched { get; }
    /// <summary>
    /// Of the unmatched, those the model accounts for with an element that
    /// lost its GlobalId — arrived, as a copy of an identical element.
    /// </summary>
    public int WithoutGlobalId { get; }
    /// <summary>Had geometry and the model holds nothing for them — the real losses.</summary>
    public int Lost { get; }
    public int SpacesDeclared { get; }
    public int SpacesArrived { get; }
    public int StoreysDeclared { get; }
    public int Levels { get; }
    /// <summary>The unmatched elements. All of them are losses only when <see cref="WithoutGlobalId"/> is zero.</summary>
    public IReadOnlyList<IfcElementFact> UnmatchedElements { get; }

    private readonly IfcFileFacts _facts;

    public IfcImportReport(IfcFileFacts facts, IfcArrival arrival)
    {
        _facts = facts;
        var lost = new List<IfcElementFact>();
        var lines = new List<TypeLine>();

        // Revit builds an assembly (a stair of flights and a landing, a lift of
        // doors and rails) as ONE element, which keeps at most one of its
        // members' GlobalIds. So the members are grouped under their topmost
        // assembly, and a group with any member found in Revit is in the model
        // whole — the rest of it is inside that element, not lost.
        var ids = facts.Elements.Select(e => e.Id).ToHashSet();
        long RootOf(long id)
        {
            var root = id;
            for (var hops = 0; hops < 16 && facts.PartOf.TryGetValue(root, out var parent) && ids.Contains(parent); hops++)
                root = parent;
            return root;
        }
        var groupKind = new Dictionary<long, ArrivalKind>();
        foreach (var element in facts.Elements)
            if (arrival.ByGlobalId.TryGetValue(element.GlobalId, out var found))
                groupKind.TryAdd(RootOf(element.Id), found.Kind);
        int mergedNative = 0, mergedFamily = 0, mergedFixed = 0;

        foreach (var group in facts.Elements.GroupBy(e => e.Type).OrderByDescending(g => g.Count()).ThenBy(g => g.Key))
        {
            int native = 0, family = 0, fixedGeometry = 0, assemblies = 0, noGeometry = 0, gone = 0, merged = 0;
            foreach (var element in group)
            {
                if (arrival.ByGlobalId.TryGetValue(element.GlobalId, out var arrived))
                {
                    switch (arrived.Kind)
                    {
                        case ArrivalKind.Fixed: fixedGeometry++; break;
                        case ArrivalKind.Family: family++; break;
                        default: native++; break;
                    }
                }
                else if (facts.AssemblyIds.Contains(element.Id)) assemblies++;
                else if (RootOf(element.Id) is var root && root != element.Id && groupKind.TryGetValue(root, out var kind))
                {
                    merged++;
                    switch (kind)
                    {
                        case ArrivalKind.Fixed: mergedFixed++; break;
                        case ArrivalKind.Family: mergedFamily++; break;
                        default: mergedNative++; break;
                    }
                }
                else if (!element.HasGeometry) noGeometry++;
                else
                {
                    gone++;
                    lost.Add(element);
                }
            }
            lines.Add(new TypeLine(group.Key, group.Count(), native, family, fixedGeometry, assemblies, noGeometry, gone, merged));
        }

        Lines = lines;
        Declared = facts.Elements.Count;
        Assemblies = lines.Sum(l => l.Assemblies);
        NoGeometry = lines.Sum(l => l.NoGeometry);
        Merged = lines.Sum(l => l.Merged);
        Unmatched = lines.Sum(l => l.Unmatched);
        UnmatchedElements = lost;

        // The model's elements with no file GlobalId stand in for unmatched
        // file elements, best kind first: one for a single element, one for a
        // whole assembly none of whose members kept a GlobalId (Revit gave the
        // one element it made of them a fresh id). Assemblies are credited
        // first — they are what a fresh id most often stands for — and any
        // surplus on the Revit side (an element Revit split in two) is not.
        var pool = new Queue<ArrivalKind>(
            Enumerable.Repeat(ArrivalKind.Native, arrival.UnidentifiedNative)
                .Concat(Enumerable.Repeat(ArrivalKind.Family, arrival.UnidentifiedFamily))
                .Concat(Enumerable.Repeat(ArrivalKind.Fixed, arrival.UnidentifiedFixed)));
        int creditNative = 0, creditFamily = 0, creditFixed = 0;
        foreach (var unit in lost.GroupBy(e => RootOf(e.Id)).OrderByDescending(g => g.Count()))
        {
            if (pool.Count == 0) break;
            switch (pool.Dequeue())
            {
                case ArrivalKind.Fixed: creditFixed += unit.Count(); break;
                case ArrivalKind.Family: creditFamily += unit.Count(); break;
                default: creditNative += unit.Count(); break;
            }
        }
        WithoutGlobalId = creditNative + creditFamily + creditFixed;
        Lost = Unmatched - WithoutGlobalId;
        Native = lines.Sum(l => l.Native) + mergedNative + creditNative;
        Family = lines.Sum(l => l.Family) + mergedFamily + creditFamily;
        Fixed = lines.Sum(l => l.Fixed) + mergedFixed + creditFixed;

        SpacesDeclared = facts.Spaces.Count;
        var spacesMatched = facts.Spaces.Count(s => arrival.ByGlobalId.ContainsKey(s.GlobalId));
        SpacesArrived = spacesMatched + Math.Min(SpacesDeclared - spacesMatched, arrival.UnidentifiedSpaces);
        StoreysDeclared = facts.Storeys.Count;
        Levels = arrival.Levels;
    }

    /// <summary>True when something the file held is not in the Revit model.</summary>
    public bool HasLosses => Lost > 0 || SpacesArrived < SpacesDeclared;

    /// <summary>The single sentence for the dialog's main text.</summary>
    public string Headline()
    {
        if (Declared == 0) return "The IFC file declared no building elements.";
        // An assembly (a stair, a roof of planes) is a grouping in the file; in
        // Revit it is its parts. Counting it among the elements that should
        // arrive would make a model that arrived whole read "366 of 378".
        var text = $"{Arrived:N0} of {Declared - Assemblies:N0} IFC elements are in the Revit model";
        if (Arrived > 0) text += " — " + How(Native, Family, Fixed, all: true);
        text += ".";
        if (WithoutGlobalId > 0)
            text += $" {WithoutGlobalId:N0} of them arrived without their IFC GlobalId.";
        if (Assemblies > 0)
            text += Assemblies == 1 ? " 1 assembly is there as its parts." : $" {Assemblies:N0} assemblies are there as their parts.";
        if (Lost > 0)
            text += (WithoutGlobalId > 0 ? $" At least {Lost:N0}" : $" {Lost:N0}") + " could not be converted — expand for the list.";
        return text;
    }

    /// <summary>How many lost elements are named individually before the rest is a count.</summary>
    public const int MaxNamedLosses = 15;

    /// <summary>The expandable block under the summary dialog.</summary>
    public string Detail(string? revitFailures = null, int maxTypeLines = 14)
    {
        var sb = new StringBuilder();
        sb.Append("Source file: ").Append(_facts.Describe()).Append('.').AppendLine();
        foreach (var warning in _facts.Warnings) sb.Append(" ! ").AppendLine(warning);

        if (Lines.Count > 0)
        {
            sb.AppendLine().AppendLine("By IFC type (in Revit / in the file):");
            foreach (var line in Lines.Take(maxTypeLines))
                sb.Append("  ").AppendLine(Describe(line));
            if (Lines.Count > maxTypeLines)
            {
                var rest = Lines.Skip(maxTypeLines).ToList();
                sb.AppendLine($"  … and {rest.Count} more type(s): {rest.Sum(l => l.Arrived):N0} / {rest.Sum(l => l.Declared):N0}");
            }
        }

        if (SpacesDeclared > 0)
            sb.AppendLine().AppendLine($"Spaces: {SpacesArrived:N0} / {SpacesDeclared:N0} arrived as rooms or spaces.");
        if (StoreysDeclared > 0)
            sb.AppendLine($"Storeys: {StoreysDeclared:N0} in the file, {Levels:N0} level(s) in Revit.");

        if (WithoutGlobalId > 0)
            sb.AppendLine().AppendLine($"Arrived without their GlobalId ({WithoutGlobalId:N0}): Revit builds repeated identical "
                + "elements — one shape placed many times — as copies of the first, and a copy does not keep the IFC "
                + "GlobalId of the element it stands for. These are in the model, in place and in the right category, "
                + "but cannot be matched to the file one by one, and carry the first copy's IFC properties.");
        if (Lost > 0)
        {
            sb.AppendLine().AppendLine(WithoutGlobalId > 0
                ? $"Not converted by Revit: at least {Lost:N0} of the {Unmatched:N0} elements that could not be matched — "
                  + "the model holds fewer unidentified elements than the file has unmatched ones. The unmatched elements:"
                : $"Not converted by Revit ({Lost:N0}) — the geometry is in the file but Revit could not build it:");
            foreach (var element in UnmatchedElements.Take(MaxNamedLosses))
                sb.AppendLine($"  {TypeName(element.Type)} “{element.Name ?? "unnamed"}”  {element.GlobalId}");
            if (Unmatched > MaxNamedLosses)
                sb.AppendLine($"  … and {Unmatched - MaxNamedLosses:N0} more (all listed in the import report).");
        }
        if (NoGeometry > 0)
            sb.AppendLine().AppendLine($"{NoGeometry:N0} element(s) have no geometry in the IFC file itself, so there is nothing to show for them.");
        if (Assemblies > 0)
            sb.AppendLine($"{Assemblies:N0} assembly element(s) (roofs, stairs, curtain walls made of parts) arrived as their parts.");
        if (Merged > 0)
            sb.AppendLine($"{Merged:N0} part(s) of assemblies (a stair's flights and landings, a lift's doors and rails) arrived "
                + "inside the one Revit element their assembly became, which carries one member's GlobalId.");
        if (Family > 0)
            sb.AppendLine().AppendLine($"“As families”: {Family:N0} element(s) whose shape Revit could not express as a system "
                + "floor, roof, ceiling, stair or wall. Each is a family in the right category — it schedules, tags and "
                + "keeps its IFC properties — and is edited in the family editor rather than by its sketch.");
        if (Fixed > 0)
            sb.AppendLine().AppendLine($"“As fixed geometry”: {Fixed:N0} element(s) kept as exact shapes in the right category, "
                + "with their IFC properties, but with no parameters to change.");

        if (!string.IsNullOrWhiteSpace(revitFailures)) sb.AppendLine().AppendLine(revitFailures);
        return sb.ToString().TrimEnd();
    }

    /// <summary>The full record for the report file: every type, every lost element.</summary>
    public string Full(string? revitFailures = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine(Headline()).AppendLine();
        sb.AppendLine(Detail(revitFailures, maxTypeLines: int.MaxValue));
        if (Unmatched > 0 && (Lost == 0 || Unmatched > MaxNamedLosses))
        {
            sb.AppendLine().AppendLine(Lost == 0
                ? "Elements that arrived without their GlobalId:"
                : "Every element that could not be matched by GlobalId:");
            foreach (var element in UnmatchedElements)
                sb.AppendLine($"  #{element.Id} {TypeName(element.Type)} “{element.Name ?? "unnamed"}”  {element.GlobalId}");
        }
        var noShape = _facts.Elements.Where(e => !e.HasGeometry && !_facts.AssemblyIds.Contains(e.Id)).ToList();
        if (noShape.Count > 0)
        {
            sb.AppendLine().AppendLine("Elements with no geometry in the file:");
            foreach (var element in noShape.Take(500))
                sb.AppendLine($"  #{element.Id} {TypeName(element.Type)} “{element.Name ?? "unnamed"}”  {element.GlobalId}");
            if (noShape.Count > 500) sb.AppendLine($"  … and {noShape.Count - 500:N0} more.");
        }
        return sb.ToString().TrimEnd();
    }

    /// <summary>What an unmatched element is called on a type line — a loss only when the model cannot account for it.</summary>
    private string UnmatchedNote => WithoutGlobalId == 0 ? "NOT CONVERTED"
        : Lost == 0 ? "without their GlobalId"
        : "not matched by GlobalId";

    private string Describe(TypeLine line)
    {
        var how = line.Arrived - line.Merged == 0 ? "" : How(line.Native, line.Family, line.Fixed, all: false);
        var notes = new List<string>();
        if (how.Length > 0) notes.Add(how);
        if (line.Assemblies > 0) notes.Add($"{line.Assemblies:N0} as their parts");
        if (line.Merged > 0) notes.Add($"{line.Merged:N0} inside their assembly");
        if (line.NoGeometry > 0) notes.Add($"{line.NoGeometry:N0} without geometry in the file");
        if (line.Unmatched > 0) notes.Add($"{line.Unmatched:N0} {UnmatchedNote}");
        return $"{TypeName(line.Type),-26} {line.Arrived,6:N0} / {line.Declared,-6:N0} {string.Join("; ", notes)}".TrimEnd();
    }

    /// <summary>
    /// Says which version of an imported model this is. The stored file is the
    /// model as it was uploaded; edits made to it in BIMy's editor live in the
    /// editor's own export, which the server sends instead while it is current.
    /// The user cannot tell the two apart from the result, so it is said.
    /// </summary>
    public static string SourceNote(string? source) => (source ?? "").Trim().ToLowerInvariant() switch
    {
        "stored" => "\n\nThis is the IFC as it was imported into BIMy. Changes made to the model in the BIMy "
                    + "editor since then are not part of this file.",
        "published" => "\n\nThis is BIMy's own export of the imported model, including the edits made in the editor.",
        _ => "",
    };

    /// <summary>"native" · "as families" · "12 native, 3 as families, 1 as fixed geometry".</summary>
    private static string How(int native, int family, int fixedGeometry, bool all)
    {
        var kinds = (native > 0 ? 1 : 0) + (family > 0 ? 1 : 0) + (fixedGeometry > 0 ? 1 : 0);
        if (kinds == 1)
        {
            if (native > 0) return all ? "all as native Revit elements" : "native";
            if (family > 0) return all ? "as families in their Revit categories" : "as families";
            return all ? "as fixed geometry in their Revit categories" : "as fixed geometry";
        }
        var parts = new List<string>();
        if (native > 0) parts.Add($"{native:N0} native");
        if (family > 0) parts.Add($"{family:N0} as families");
        if (fixedGeometry > 0) parts.Add($"{fixedGeometry:N0} as fixed geometry");
        return string.Join(", ", parts);
    }

    // STEP writes entity names in capitals; the schema's own spelling reads
    // better. Only the common ones — anything else is shown as the file has it.
    private static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        ["IFCWALL"] = "IfcWall", ["IFCWALLSTANDARDCASE"] = "IfcWallStandardCase",
        ["IFCWALLELEMENTEDCASE"] = "IfcWallElementedCase", ["IFCCURTAINWALL"] = "IfcCurtainWall",
        ["IFCDOOR"] = "IfcDoor", ["IFCWINDOW"] = "IfcWindow", ["IFCSLAB"] = "IfcSlab",
        ["IFCROOF"] = "IfcRoof", ["IFCCOLUMN"] = "IfcColumn", ["IFCBEAM"] = "IfcBeam",
        ["IFCMEMBER"] = "IfcMember", ["IFCPLATE"] = "IfcPlate", ["IFCSTAIR"] = "IfcStair",
        ["IFCSTAIRFLIGHT"] = "IfcStairFlight", ["IFCRAMP"] = "IfcRamp", ["IFCRAMPFLIGHT"] = "IfcRampFlight",
        ["IFCRAILING"] = "IfcRailing", ["IFCCOVERING"] = "IfcCovering", ["IFCFOOTING"] = "IfcFooting",
        ["IFCPILE"] = "IfcPile", ["IFCBUILDINGELEMENTPROXY"] = "IfcBuildingElementProxy",
        ["IFCBUILDINGELEMENTPART"] = "IfcBuildingElementPart", ["IFCFURNISHINGELEMENT"] = "IfcFurnishingElement",
        ["IFCFURNITURE"] = "IfcFurniture", ["IFCSANITARYTERMINAL"] = "IfcSanitaryTerminal",
        ["IFCFLOWTERMINAL"] = "IfcFlowTerminal", ["IFCFLOWSEGMENT"] = "IfcFlowSegment",
        ["IFCFLOWFITTING"] = "IfcFlowFitting", ["IFCFLOWCONTROLLER"] = "IfcFlowController",
        ["IFCPIPESEGMENT"] = "IfcPipeSegment", ["IFCPIPEFITTING"] = "IfcPipeFitting",
        ["IFCDUCTSEGMENT"] = "IfcDuctSegment", ["IFCDUCTFITTING"] = "IfcDuctFitting",
        ["IFCLIGHTFIXTURE"] = "IfcLightFixture", ["IFCELEMENTASSEMBLY"] = "IfcElementAssembly",
        ["IFCREINFORCINGBAR"] = "IfcReinforcingBar", ["IFCTRANSPORTELEMENT"] = "IfcTransportElement",
        ["IFCGEOGRAPHICELEMENT"] = "IfcGeographicElement", ["IFCCIVILELEMENT"] = "IfcCivilElement",
        ["IFCCHIMNEY"] = "IfcChimney", ["IFCSHADINGDEVICE"] = "IfcShadingDevice",
        ["IFCDISTRIBUTIONELEMENT"] = "IfcDistributionElement", ["IFCSPACE"] = "IfcSpace",
    };

    internal static string TypeName(string type) => Names.TryGetValue(type, out var name) ? name : type;
}
