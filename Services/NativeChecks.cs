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
        // Asked of the geometry, not of Wall.FindInserts: Revit 2027 returns
        // nothing from FindInserts for walls whose plan plainly shows every
        // window cut, so a list of inserts proves nothing either way.
        var uncut = instances.Where(i => i.Host is Wall w && !CutAtCentre(w, i)).ToList();
        sb.AppendLine($"  door/window instances: {instances.Count}");
        Check(instances.Count > 0, "doors and windows were placed as family instances");
        Check(hostedByWall == instances.Count, "every instance is hosted BY A WALL",
            $"{hostedByWall}/{instances.Count}");
        Check(uncut.Count == 0, "every instance cuts its wall (no wall solid across its centre)",
            $"{instances.Count - uncut.Count}/{instances.Count}");
        foreach (var orphan in instances.Where(i => i.Host is not Wall).Concat(uncut).Take(5))
            sb.AppendLine($"    · {orphan.Name} host={Describe(orphan.Host)} cut={!uncut.Contains(orphan)}");
        if (uncut.FirstOrDefault() is { Host: Wall pw })
        {
            // A wall with no hole in it is still the six faces of a box.
            var faces = (pw.get_Geometry(new Options()) ?? Enumerable.Empty<GeometryObject>()).OfType<Solid>()
                .Where(s => s.Volume > 1e-9).Sum(s => s.Faces.Size);
            sb.AppendLine($"    first uncut host {Describe(pw)}: {faces} face(s)");
        }

        // ── 1b. Rooms ───────────────────────────────────────────────────────
        // Placed by a point, a room takes whatever the walls around that point
        // enclose at its level's computation height, or nothing: an unenclosed
        // room has no area and draws a warning nobody sees.
        var revitRooms = new FilteredElementCollector(doc)
            .OfCategory(BuiltInCategory.OST_Rooms)
            .OfType<Autodesk.Revit.DB.Architecture.Room>()
            .ToList();
        if (centred.Rooms.Count > 0)
        {
            sb.AppendLine("\n== rooms");
            var enclosed = revitRooms.Count(r => r.Area > 1e-6);
            Check(revitRooms.Count == centred.Rooms.Count, "every payload room was placed",
                $"{revitRooms.Count}/{centred.Rooms.Count}");
            Check(enclosed == revitRooms.Count, "every room is enclosed (has an area)",
                $"{enclosed}/{revitRooms.Count}");
            if (revitRooms.FirstOrDefault(r => r.Area <= 1e-6) is { Level: { } open })
                sb.AppendLine($"    first open room's level {open.Name}: computation height " +
                              $"{Mm(open.get_Parameter(BuiltInParameter.LEVEL_ROOM_COMPUTATION_HEIGHT)?.AsDouble() ?? 0):0} mm");
            var off = new List<string>();
            foreach (var r in revitRooms.Where(r => r.Area > 1e-6))
            {
                var comment = r.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() ?? "";
                var dto = centred.Rooms.FirstOrDefault(d => d.Guid is { Length: > 0 } g && comment.EndsWith(g));
                if (dto is null || dto.Ring.Count < 3) continue;
                var want = Math.Abs(ShoelaceMm2(dto.Ring)) / 1e6;
                var area = r.Area * 0.09290304;
                if (Math.Abs(area - want) > Math.Max(0.5, want * 0.10))
                    off.Add($"{r.Number} {area:0.0} m² vs payload {want:0.0} m²");
            }
            Check(off.Count == 0, "each enclosed room's area is within 10% of its payload ring",
                off.Count == 0 ? "" : $"{off.Count} differ");
            foreach (var line in off.Take(6)) sb.AppendLine("    · " + line);
        }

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
            // On the instance's own storey: in plan, a door is often nearest
            // to the window stacked above it.
            var levelElev = (doc.GetElement(instance.LevelId) as Level)?.Elevation;
            var storeys = centred.Storeys
                .Where(st => levelElev is null || Math.Abs(ImportGeometry.Ft(st.ElevationMm) - levelElev.Value) < 0.05)
                .Select(st => st.Index).ToHashSet();
            var nearest = centred.Openings
                .Where(o => !o.Unfilled && o.Kind != "opening" && (storeys.Count == 0 || storeys.Contains(o.Storey)))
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

        // ── 2b. Every wall as thick as drawn ────────────────────────────────
        // A type whose layers add up to something else must not win: built at
        // the type, Courtyard Residences' 129 mm walls came out 500 mm.
        sb.AppendLine("\n== wall thickness");
        var thick = new List<string>();
        var matched = 0;
        var drawn = centred.Walls.Where(w => w.ThicknessMm > 0).ToList();
        foreach (var wall in walls)
        {
            var comment = wall.get_Parameter(BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS)?.AsString() ?? "";
            var dto = drawn.FirstOrDefault(d => comment.EndsWith(" · " + (d.Guid ?? d.Id)));
            if (dto is null) continue;
            matched++;
            var width = Mm(wall.Width);
            if (Math.Abs(width - dto.ThicknessMm) > 6)
                thick.Add($"{wall.WallType.Name}: {width:0} mm, drawn {dto.ThicknessMm:0} mm");
        }
        Check(matched > 0 && thick.Count == 0, "every wall is as thick as drawn (within 6 mm)",
            thick.Count == 0 ? $"{matched} wall(s)" : $"{thick.Count} of {matched} differ");
        foreach (var line in thick.Distinct().Take(4)) sb.AppendLine("    · " + line);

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

    /// <summary>
    /// Whether <paramref name="wall"/> is open where <paramref name="instance"/>
    /// stands: a line straight through the wall at the instance's centre meets
    /// no wall solid when the opening was cut, and crosses the full thickness
    /// when it was not.
    /// </summary>
    private static bool CutAtCentre(Wall wall, FamilyInstance instance)
    {
        var box = instance.get_BoundingBox(null);
        if (box is null) return false;
        var centre = (box.Min + box.Max) / 2;
        var normal = wall.Orientation;
        var reach = Math.Max(wall.Width, 0.1) * 2;
        var through = Line.CreateBound(centre - normal * reach, centre + normal * reach);

        var options = new SolidCurveIntersectionOptions();
        foreach (var obj in wall.get_Geometry(new Options()) ?? Enumerable.Empty<GeometryObject>())
        {
            if (obj is not Solid { Volume: > 1e-9 } solid) continue;
            if (solid.IntersectWithCurve(through, options).SegmentCount > 0) return false;
        }
        return true;
    }

    private static double ShoelaceMm2(IReadOnlyList<double[]> ring)
    {
        double a = 0;
        for (var i = 0; i < ring.Count; i++)
        {
            var p = ring[i];
            var q = ring[(i + 1) % ring.Count];
            a += p[0] * q[1] - q[0] * p[1];
        }
        return a / 2;
    }

    private static string Describe(Element? e)
        => e is null ? "none" : $"{e.GetType().Name}#{e.Id}";

    private static string Sizes(IEnumerable<(double W, double H)> sizes)
        => string.Join(", ", sizes.Select(s => $"{s.W:0}×{s.H:0}"));
}
#endif
