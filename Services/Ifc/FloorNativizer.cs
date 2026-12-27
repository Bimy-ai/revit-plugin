using Autodesk.Revit.DB;
using BimyRevit.Services.Import;

namespace BimyRevit.Services.Ifc;

/// <summary>
/// Rebuilds the slabs Revit's IFC importer left as families into real Revit
/// floors.
///
/// The importer makes a <c>Wall</c> of a wall and a hosted family instance of a
/// door, but a slab usually arrives as a one-off family in the Floors category:
/// right shape, right place, no sketch to edit, no layers, and walls cannot
/// attach to it. Most slabs are nothing more exotic than a flat plate — a
/// horizontal outline, possibly with holes, pushed down by a thickness — which
/// is exactly what <c>Floor.Create</c> takes. So for each such family this
/// reads the outline off its top face, creates the floor at the same height
/// with a type of the same thickness and material, carries the IFC identity
/// and properties across, and removes the family.
///
/// It is deliberately timid. A slab is only rebuilt when it is provably a flat
/// plate (one solid, horizontal top, volume equal to area × thickness), and the
/// new floor is kept only if Revit built it with the same volume. Anything
/// else — a sloped slab, a stepped one, a waffle — stays the family it was,
/// which loses nothing.
///
/// All the floors are made first and checked after one regeneration: a
/// regeneration per slab cost 8 s each on a domed model (38 slabs, five
/// minutes). If that pass fails as a whole, it falls back to one slab at a
/// time, each in its own sub-transaction, so a slab Revit refuses costs that
/// slab's upgrade and nothing more.
/// </summary>
internal static class FloorNativizer
{
    /// <summary>How far the plate test and the result check may be off, as a fraction of volume.</summary>
    private const double VolumeTolerance = 0.02;

    internal sealed record Outcome(int Rebuilt, int Kept);

    public static Outcome Run(Document doc)
    {
        List<FamilyInstance> candidates;
        try
        {
            candidates = new FilteredElementCollector(doc)
                .OfCategory(BuiltInCategory.OST_Floors)
                .OfClass(typeof(FamilyInstance))
                .Cast<FamilyInstance>()
                .ToList();
        }
        catch (Exception ex)
        {
            Log.Warn($"Floor rebuild skipped: {ex.Message}");
            return new Outcome(0, 0);
        }
        if (candidates.Count == 0) return new Outcome(0, 0);

        var levels = new FilteredElementCollector(doc).OfClass(typeof(Level)).Cast<Level>()
            .OrderBy(l => l.Elevation).ToList();
        if (levels.Count == 0) return new Outcome(0, candidates.Count);

        var clock = System.Diagnostics.Stopwatch.StartNew();
        var outcome = Together(doc, candidates, levels) ?? OneByOne(doc, candidates, levels);
        Log.Info($"Rebuilt {outcome.Rebuilt} of {candidates.Count} imported slab(s) as native Revit floors in {clock.Elapsed.TotalSeconds:0}s.");
        return outcome;
    }

    private static void Quiet(Transaction tx)
    {
        var options = tx.GetFailureHandlingOptions();
        options.SetFailuresPreprocessor(new SuppressWarningsPreprocessor());
        options.SetClearAfterRollback(true);
        options.SetForcedModalHandling(true);
        tx.SetFailureHandlingOptions(options);
    }

    /// <summary>Every plate at once, one regeneration; null if the pass failed and nothing changed.</summary>
    private static Outcome? Together(Document doc, List<FamilyInstance> candidates, List<Level> levels)
    {
        var types = new Dictionary<(long ThicknessMm, ElementId Material), ElementId>();
        var made = new List<(ElementId Slab, Floor Floor, double Volume, double TopZ, List<Value> Carried)>();
        using var tx = new Transaction(doc, "BIMy · Rebuild slabs as floors");
        try
        {
            tx.Start();
            Quiet(tx);
            foreach (var slab in candidates)
            {
                using var step = new SubTransaction(doc);
                try
                {
                    step.Start();
                    var plan = Plan(doc, slab, levels, types);
                    if (plan is null) { step.RollBack(); continue; }
                    var floor = Floor.Create(doc, plan.Loops, plan.Type, plan.Level.Id);
                    floor.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)?.Set(plan.TopZ - plan.Level.Elevation);
                    step.Commit();
                    made.Add((slab.Id, floor, plan.Volume, plan.TopZ, Carry(slab)));
                }
                catch (Exception ex)
                {
                    Log.Warn($"Slab {slab.Id} stays a family: {ex.Message}");
                    try { if (step.HasStarted() && !step.HasEnded()) step.RollBack(); } catch { /* already undone */ }
                    types.Clear(); // a rolled-back step may have taken a new type with it
                }
            }
            if (made.Count == 0) { tx.RollBack(); return new Outcome(0, candidates.Count); }
            doc.Regenerate();

            var drop = new List<ElementId>();
            var rebuilt = 0;
            foreach (var m in made)
            {
                if (Same(m.Floor, m.Volume, m.TopZ))
                {
                    drop.Add(m.Slab);
                    Restore(m.Floor, m.Carried);
                    rebuilt++;
                }
                else drop.Add(m.Floor.Id);
            }
            doc.Delete(drop);
            if (rebuilt == 0) { tx.RollBack(); return new Outcome(0, candidates.Count); }
            if (tx.Commit() != TransactionStatus.Committed)
            {
                Log.Warn("Rebuilding the slabs together was rolled back by Revit; rebuilding them one at a time.");
                return null;
            }
            return new Outcome(rebuilt, candidates.Count - rebuilt);
        }
        catch (Exception ex)
        {
            Log.Warn($"Rebuilding the slabs together failed ({ex.Message}); rebuilding them one at a time.");
            try { if (tx.HasStarted() && !tx.HasEnded()) tx.RollBack(); } catch { /* already undone */ }
            return null;
        }
    }

    private static Outcome OneByOne(Document doc, List<FamilyInstance> candidates, List<Level> levels)
    {
        var types = new Dictionary<(long ThicknessMm, ElementId Material), ElementId>();
        var rebuilt = 0;

        using var tx = new Transaction(doc, "BIMy · Rebuild slabs as floors");
        try
        {
            tx.Start();
            Quiet(tx);

            foreach (var slab in candidates)
            {
                using var step = new SubTransaction(doc);
                try
                {
                    step.Start();
                    if (Rebuild(doc, slab, levels, types))
                    {
                        step.Commit();
                        rebuilt++;
                    }
                    else
                    {
                        step.RollBack();
                        types.Clear(); // the rolled-back step may have taken a new floor type with it
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn($"Slab {slab.Id} stays a family: {ex.Message}");
                    try { if (step.HasStarted() && !step.HasEnded()) step.RollBack(); } catch { /* already undone */ }
                    types.Clear();
                }
            }

            if (rebuilt == 0) tx.RollBack();
            else if (tx.Commit() != TransactionStatus.Committed) rebuilt = 0;
        }
        catch (Exception ex)
        {
            // The import itself is intact: every slab is still its family.
            Log.Warn($"Floor rebuild rolled back: {ex.Message}");
            try { if (tx.HasStarted() && !tx.HasEnded()) tx.RollBack(); } catch { /* already undone */ }
            return new Outcome(0, candidates.Count);
        }

        return new Outcome(rebuilt, candidates.Count - rebuilt);
    }

    private sealed record PlateFloor(IList<CurveLoop> Loops, ElementId Type, Level Level, double TopZ, double Volume);

    /// <summary>What floor would be this slab, if the slab is a flat plate: null otherwise.</summary>
    private static PlateFloor? Plan(
        Document doc, FamilyInstance slab, List<Level> levels,
        Dictionary<(long, ElementId), ElementId> types)
    {
        var solid = SingleSolid(slab);
        if (solid is null) return null;

        // The plate test: a horizontal top face whose area times the solid's
        // height is the solid's volume. Anything stepped, sloped or hollowed
        // fails it and is left alone.
        PlanarFace? top = null;
        var bottomZ = double.MaxValue;
        foreach (Face face in solid.Faces)
        {
            if (face is not PlanarFace planar) continue;
            if (planar.FaceNormal.IsAlmostEqualTo(XYZ.BasisZ) && (top is null || planar.Origin.Z > top.Origin.Z))
                top = planar;
            if (planar.FaceNormal.IsAlmostEqualTo(-XYZ.BasisZ)) bottomZ = Math.Min(bottomZ, planar.Origin.Z);
        }
        if (top is null || bottomZ == double.MaxValue) return null;
        var thickness = top.Origin.Z - bottomZ;
        if (thickness <= 1e-4 || solid.Volume <= 1e-9) return null;
        if (Math.Abs(top.Area * thickness - solid.Volume) > solid.Volume * VolumeTolerance) return null;

        var loops = top.GetEdgesAsCurveLoops();
        if (loops is null || loops.Count == 0) return null;

        // The level the importer put the slab on, else the highest one at or
        // below its top — where a user would have drawn it.
        var topZ = top.Origin.Z;
        var level = doc.GetElement(slab.LevelId) as Level
                    ?? levels.LastOrDefault(l => l.Elevation <= topZ + 1e-6)
                    ?? levels[0];

        var material = MaterialOf(solid);
        var typeId = TypeFor(doc, thickness, material, types);
        if (typeId == ElementId.InvalidElementId) return null;
        return new PlateFloor(loops, typeId, level, topZ, solid.Volume);
    }

    /// <summary>Believe the result, not the intent: the floor must be the same body, at the same height.</summary>
    private static bool Same(Floor floor, double volume, double topZ)
    {
        var made = SingleSolid(floor);
        if (made is null || Math.Abs(made.Volume - volume) > volume * VolumeTolerance) return false;
        var box = floor.get_BoundingBox(null);
        return box is not null && Math.Abs(box.Max.Z - topZ) <= 0.01;
    }

    private static bool Rebuild(
        Document doc, FamilyInstance slab, List<Level> levels,
        Dictionary<(long, ElementId), ElementId> types)
    {
        var plan = Plan(doc, slab, levels, types);
        if (plan is null) return false;

        var carried = Carry(slab);
        var floor = Floor.Create(doc, plan.Loops, plan.Type, plan.Level.Id);
        floor.get_Parameter(BuiltInParameter.FLOOR_HEIGHTABOVELEVEL_PARAM)?.Set(plan.TopZ - plan.Level.Elevation);
        doc.Regenerate();
        if (!Same(floor, plan.Volume, plan.TopZ)) return false;

        doc.Delete(slab.Id);
        Restore(floor, carried);
        return true;
    }

    private static Solid? SingleSolid(Element element)
    {
        var geometry = element.get_Geometry(new Options { DetailLevel = ViewDetailLevel.Fine });
        if (geometry is null) return null;
        var solids = new List<Solid>();
        Collect(geometry, solids);
        return solids.Count == 1 ? solids[0] : null;
    }

    private static void Collect(GeometryElement geometry, List<Solid> solids)
    {
        foreach (var item in geometry)
        {
            switch (item)
            {
                case Solid { Volume: > 1e-9 } solid:
                    solids.Add(solid);
                    break;
                case GeometryInstance instance:
                    Collect(instance.GetInstanceGeometry(), solids);
                    break;
            }
        }
    }

    private static ElementId MaterialOf(Solid solid)
    {
        foreach (Face face in solid.Faces)
        {
            if (face.MaterialElementId != ElementId.InvalidElementId) return face.MaterialElementId;
        }
        return ElementId.InvalidElementId;
    }

    /// <summary>One floor type per thickness and material: a single structural layer of exactly that.</summary>
    private static ElementId TypeFor(
        Document doc, double thickness, ElementId material, Dictionary<(long, ElementId), ElementId> types)
    {
        var mm = (long)Math.Round(UnitUtils.ConvertFromInternalUnits(thickness, UnitTypeId.Millimeters));
        if (types.TryGetValue((mm, material), out var known)) return known;

        var seed = doc.GetElement(Floor.GetDefaultFloorType(doc, false)) as FloorType
                   ?? new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>()
                       .FirstOrDefault(t => !t.IsFoundationSlab);
        if (seed is null) return ElementId.InvalidElementId;

        var materialName = (doc.GetElement(material) as Material)?.Name;
        var name = $"IFC Slab {mm} mm" + (string.IsNullOrWhiteSpace(materialName) ? "" : $" – {materialName}");
        var existing = new FilteredElementCollector(doc).OfClass(typeof(FloorType)).Cast<FloorType>()
            .FirstOrDefault(t => t.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var type = existing ?? (FloorType)seed.Duplicate(name);
        if (existing is null)
        {
            // Start from the seed type's own structure: one built from scratch
            // carries wall settings (end caps) a floor type refuses.
            var structure = type.GetCompoundStructure();
            if (structure is null) return ElementId.InvalidElementId;
            structure.SetLayers(new List<CompoundStructureLayer>
            {
                new(thickness, MaterialFunctionAssignment.Structure, material),
            });
            structure.SetNumberOfShellLayers(ShellLayerType.Exterior, 0);
            structure.SetNumberOfShellLayers(ShellLayerType.Interior, 0);
            type.SetCompoundStructure(structure);
        }
        return types[(mm, material)] = type.Id;
    }

    // ── Carrying the IFC identity across ────────────────────────────────────

    private sealed record Value(string Name, BuiltInParameter BuiltIn, StorageType Storage, object? Data);

    // Built-in parameters that are part of what the element IS in IFC terms.
    // Every other built-in (level, offset, phase, …) belongs to the new floor.
    private static readonly BuiltInParameter[] Identity =
    {
        BuiltInParameter.IFC_GUID,
        BuiltInParameter.IFC_EXPORT_ELEMENT_AS,
        BuiltInParameter.IFC_EXPORT_PREDEFINEDTYPE,
        BuiltInParameter.ALL_MODEL_MARK,
        BuiltInParameter.ALL_MODEL_INSTANCE_COMMENTS,
    };

    /// <summary>
    /// Everything the importer wrote on the family that must survive: the
    /// GlobalId, and every property-set value (the importer creates those as
    /// project parameters bound to the category, so the floor has them too).
    /// </summary>
    private static List<Value> Carry(Element source)
    {
        var values = new List<Value>();
        foreach (Parameter p in source.Parameters)
        {
            if (!p.HasValue || p.Definition is not InternalDefinition definition) continue;
            var builtIn = definition.BuiltInParameter;
            if (builtIn != BuiltInParameter.INVALID && Array.IndexOf(Identity, builtIn) < 0) continue;

            object? data = p.StorageType switch
            {
                StorageType.String => p.AsString(),
                StorageType.Double => p.AsDouble(),
                StorageType.Integer => p.AsInteger(),
                _ => null, // an element id points into the family being deleted
            };
            if (data is null) continue;
            values.Add(new Value(definition.Name, builtIn, p.StorageType, data));
        }
        return values;
    }

    private static void Restore(Element target, List<Value> values)
    {
        foreach (var value in values)
        {
            try
            {
                var p = value.BuiltIn != BuiltInParameter.INVALID
                    ? target.get_Parameter(value.BuiltIn)
                    : target.LookupParameter(value.Name);
                if (p is null || p.IsReadOnly || p.StorageType != value.Storage) continue;
                switch (value.Data)
                {
                    case string s: p.Set(s); break;
                    case double d: p.Set(d); break;
                    case int i: p.Set(i); break;
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Could not carry “{value.Name}” onto the rebuilt floor: {ex.Message}");
            }
        }
    }
}
