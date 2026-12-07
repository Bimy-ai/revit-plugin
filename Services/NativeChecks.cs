#if BIMY_SELFTEST
using System.Text;
using Autodesk.Revit.DB;
using BimyRevit.Models;
using BimyRevit.Services.Import;

namespace BimyRevit.Services;

/// <summary>
/// Developer-only (<c>-p:SelfTest=true</c>): reads a freshly built document and
/// writes down what Revit actually made of the payload.
///
/// Every check here exists because the thing it checks shipped broken once —
/// doors hosted by nothing, every door the same width, a building 45 m from the
/// origin, concrete walls nobody asked for, floors that lost their layers. They
/// are assertions about the finished Revit model, which is the only place those
/// questions can be answered.
/// </summary>
internal static class NativeChecks
{
    internal sealed record Report(string Text, int Failed);

    public static Report Run(NativeModelBuilder.Result built, RevitModel centred, RevitModel asSent)
    {
        var doc = built.Document;
        var sb = new StringBuilder();
        var failed = 0;

        void Check(bool ok, string what, string detail = "")
        {
            if (!ok) failed++;
            sb.AppendLine($"  [{(ok ? "PASS" : "FAIL")}] {what}{(detail.Length > 0 ? " — " + detail : "")}");
        }

        sb.AppendLine("== built");
        sb.AppendLine("  counts: " + (built.Counts.Count == 0
            ? "(nothing)"
            : string.Join(", ", built.Counts.Select(kv => $"{kv.Value} {kv.Key}"))));
        sb.AppendLine("  payload stats: " + string.Join(", ", asSent.Stats.Select(kv => $"{kv.Value} {kv.Key}")));
        sb.AppendLine($"  warnings: {built.Warnings.Count}");
        foreach (var w in built.Warnings.Take(20)) sb.AppendLine("    · " + w);

        var instances = new FilteredElementCollector(doc)
            .OfClass(typeof(FamilyInstance))
            .Cast<FamilyInstance>()
            .Where(i => Category(i) is BuiltInCategory.OST_Doors or BuiltInCategory.OST_Windows)
            .ToList();
        var walls = new FilteredElementCollector(doc).OfClass(typeof(Wall)).Cast<Wall>().ToList();

        // ── 1. Hosting ──────────────────────────────────────────────────────
        sb.AppendLine("\n== hosting");
        var hostedByWall = instances.Count(i => i.Host is Wall);
        var inserts = new HashSet<ElementId>();
        foreach (var wall in walls)
        {
            try { foreach (var id in wall.FindInserts(true, false, true, true)) inserts.Add(id); }
            catch { /* a wall with no inserts can throw on some versions */ }
        }
        var knownToTheirWall = instances.Count(i => inserts.Contains(i.Id));
        sb.AppendLine($"  door/window instances: {instances.Count}");
        Check(instances.Count > 0, "doors and windows were placed as family instances");
        Check(hostedByWall == instances.Count, "every instance is hosted BY A WALL",
            $"{hostedByWall}/{instances.Count}");
        Check(knownToTheirWall == instances.Count, "every instance is an insert IN its wall (so the wall is cut)",
            $"{knownToTheirWall}/{instances.Count}");
        foreach (var orphan in instances.Where(i => i.Host is not Wall || !inserts.Contains(i.Id)).Take(5))
            sb.AppendLine($"    · {orphan.Name} host={Describe(orphan.Host)} insert={inserts.Contains(orphan.Id)}");

        // ── 2. Sizes ────────────────────────────────────────────────────────
        sb.AppendLine("\n== sizes");
        var wanted = asSent.Openings
            .Where(o => !o.Unfilled && o.Kind != "opening")
            .Select(o => OpeningSize.Effective(o, Type(asSent, o.TypeId)))
            .Select(s => (W: Math.Round(s.WidthMm), H: Math.Round(s.HeightMm)))
            .ToList();
        var wantedSet = wanted.Distinct().OrderBy(s => s.W).ToList();
        var got = instances
            .Select(i => (W: Math.Round(Mm(SizeParam(i.Symbol, width: true))), H: Math.Round(Mm(SizeParam(i.Symbol, width: false)))))
            .ToList();
        var gotSet = got.Distinct().OrderBy(s => s.W).ToList();
        sb.AppendLine($"  payload wants {wantedSet.Count} distinct size(s): {Sizes(wantedSet)}");
        sb.AppendLine($"  revit produced {gotSet.Count} distinct size(s): {Sizes(gotSet)}");
        Check(gotSet.Count == wantedSet.Count, "one Revit type per distinct payload size");
        Check(wantedSet.All(s => gotSet.Any(g => Math.Abs(g.W - s.W) <= 1 && Math.Abs(g.H - s.H) <= 1)),
            "every payload size exists in the model");

        // Per-instance: the nearest payload opening should have this size.
        var mismatched = 0;
        foreach (var instance in instances)
        {
            var at = (instance.Location as LocationPoint)?.Point;
            if (at is null) continue;
            var nearest = centred.Openings
                .Where(o => !o.Unfilled && o.Kind != "opening")
                .OrderBy(o => Math.Pow(ImportGeometry.Ft(o.Center[0]) - at.X, 2)
                              + Math.Pow(ImportGeometry.Ft(o.Center[1]) - at.Y, 2))
                .FirstOrDefault();
            if (nearest is null) continue;
            var want = OpeningSize.Effective(nearest, Type(centred, nearest.TypeId));
            var w = Mm(SizeParam(instance.Symbol, width: true));
            if (Math.Abs(w - want.WidthMm) > 2) mismatched++;
        }
        Check(mismatched == 0, "each instance carries the size of the opening it stands in",
            $"{mismatched} mismatched");

        // ── 3. Where the building sits ──────────────────────────────────────
        sb.AppendLine("\n== position");
        double minX = double.MaxValue, maxX = double.MinValue, minY = double.MaxValue, maxY = double.MinValue;
        foreach (var wall in walls)
        {
            if (wall.Location is not LocationCurve lc) continue;
            foreach (var p in new[] { lc.Curve.GetEndPoint(0), lc.Curve.GetEndPoint(1) })
            {
                minX = Math.Min(minX, p.X); maxX = Math.Max(maxX, p.X);
                minY = Math.Min(minY, p.Y); maxY = Math.Max(maxY, p.Y);
            }
        }
        var centreX = Mm((minX + maxX) / 2);
        var centreY = Mm((minY + maxY) / 2);
        sb.AppendLine($"  wall bbox centre: {centreX:0} mm, {centreY:0} mm from the project origin");
        sb.AppendLine($"  span: {Mm(maxX - minX):0} × {Mm(maxY - minY):0} mm");
        Check(Math.Abs(centreX) < 1000 && Math.Abs(centreY) < 1000,
            "the plan is centred on the project origin (within a metre)");

        // ── 4. Wall types and their material ────────────────────────────────
        sb.AppendLine("\n== wall types");
        var payloadWallTypeNames = asSent.ElementTypes
            .Where(t => t.Category == "wall")
            .Select(t => t.Name)
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ours = new FilteredElementCollector(doc)
            .OfClass(typeof(WallType))
            .Cast<WallType>()
            .Where(w => payloadWallTypeNames.Contains(w.Name) || w.Name.StartsWith("BIMy Wall", StringComparison.Ordinal))
            .ToList();
        var defaultWalled = 0;
        foreach (var wt in ours)
        {
            var cs = wt.GetCompoundStructure();
            var layers = cs is null
                ? "(no compound structure)"
                : string.Join(" | ", Enumerable.Range(0, cs.LayerCount).Select(i =>
                    $"{Mm(cs.GetLayerWidth(i)):0}mm {MaterialName(doc, cs.GetMaterialId(i))}"));
            sb.AppendLine($"  {wt.Name}: {layers}");
            if (cs is not null && Enumerable.Range(0, cs.LayerCount)
                    .All(i => MaterialName(doc, cs.GetMaterialId(i)) == WallDefaults.DefaultMaterialName))
                defaultWalled++;
        }
        Check(ours.Count > 0, "the payload's wall types were created");
        Check(defaultWalled == ours.Count, $"placeholder wall materials became '{WallDefaults.DefaultMaterialName}'",
            $"{defaultWalled}/{ours.Count}");
        var generic = new FilteredElementCollector(doc).OfClass(typeof(WallType)).Cast<WallType>()
            .Any(w => w.Kind == WallKind.Basic && WallDefaults.BaseTypeRank(w.Name) == 0);
        sb.AppendLine($"  template offers a Generic basic wall: {generic}");

        // ── 5. Floors and ceilings kept their layers ────────────────────────
        sb.AppendLine("\n== slab types");
        foreach (var t in asSent.ElementTypes.Where(t => t.Category is "floor" or "ceiling"))
        {
            var layerCount = t.Layers?.Count(l => l.ThicknessMm > 0) ?? 0;
            var type = new FilteredElementCollector(doc)
                .OfClass(t.Category == "floor" ? typeof(FloorType) : typeof(CeilingType))
                .Cast<HostObjAttributes>()
                .FirstOrDefault(x => x.Name.Equals(t.Name, StringComparison.OrdinalIgnoreCase));
            var cs = type?.GetCompoundStructure();
            sb.AppendLine($"  {t.Category} '{t.Name}': payload {layerCount} layer(s), revit {cs?.LayerCount ?? 0}");
            Check(cs is not null && cs.LayerCount >= layerCount, $"'{t.Name}' kept its layers");
        }

        return new Report(sb.ToString(), failed);
    }

    private static ElementTypeDto? Type(RevitModel model, string? id)
        => id is null ? null : model.ElementTypes.FirstOrDefault(t => t.Id == id);

    private static BuiltInCategory Category(Element e)
        => e.Category is null ? BuiltInCategory.INVALID : (BuiltInCategory)e.Category.Id.Value;

    private static double Mm(double feet) => UnitUtils.ConvertFromInternalUnits(feet, UnitTypeId.Millimeters);

    private static double SizeParam(FamilySymbol symbol, bool width)
    {
        var candidates = width
            ? new[] { BuiltInParameter.DOOR_WIDTH, BuiltInParameter.WINDOW_WIDTH, BuiltInParameter.FAMILY_WIDTH_PARAM }
            : new[] { BuiltInParameter.DOOR_HEIGHT, BuiltInParameter.WINDOW_HEIGHT, BuiltInParameter.FAMILY_HEIGHT_PARAM };
        foreach (var bip in candidates)
        {
            var p = symbol.get_Parameter(bip);
            if (p is not null && p.StorageType == StorageType.Double) return p.AsDouble();
        }
        var byName = symbol.LookupParameter(width ? "Width" : "Height");
        return byName is not null && byName.StorageType == StorageType.Double ? byName.AsDouble() : 0;
    }

    private static string MaterialName(Document doc, ElementId id)
        => id == ElementId.InvalidElementId ? "<by category>" : doc.GetElement(id)?.Name ?? "<missing>";

    private static string Describe(Element? e)
        => e is null ? "none" : $"{e.GetType().Name}#{e.Id}";

    private static string Sizes(IEnumerable<(double W, double H)> sizes)
        => string.Join(", ", sizes.Select(s => $"{s.W:0}×{s.H:0}"));
}
#endif
