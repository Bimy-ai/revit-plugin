using System.Text.RegularExpressions;
using Autodesk.Revit.DB;

namespace BimyRevit.Services.Ifc;

/// <summary>
/// One Revit material per IFC material.
///
/// Revit's IFC importer can make two materials of one: "White render" through
/// the element's material (what a native wall's layers use) and "White render
/// 6987" through the style on its geometry (what everything built as a family
/// uses) — same colour, same thing, two entries in the Material Browser and two
/// rows in a material takeoff. This folds the first into the second and gives
/// it the plain name back.
///
/// Only where that is provably harmless: both materials were made by the import
/// (no render appearance; a template material such as Revit's own "Concrete,
/// Cast-in-Place gray" is never touched), they look the same, every use of the
/// old one can be moved (a type's layers, a material parameter), and after the
/// move nothing in the model still shows it. Anything else stays as the
/// importer left it, which looks right and is merely untidy.
/// </summary>
internal static class MaterialTidy
{
    private static readonly Regex Suffixed = new(@"^(?<name>.+) (?<id>\d+)$", RegexOptions.CultureInvariant);

    /// <summary>"White render 6987" → "White render"; a name without an id suffix → null.</summary>
    internal static string? PlainName(string name)
    {
        var m = Suffixed.Match(name);
        return m.Success ? m.Groups["name"].Value : null;
    }

    public static int Run(Document doc)
    {
        var materials = new FilteredElementCollector(doc).OfClass(typeof(Material)).Cast<Material>().ToList();
        var byName = new Dictionary<string, Material>(StringComparer.Ordinal);
        foreach (var m in materials) byName.TryAdd(m.Name, m);
        // Ids, not elements, for after deletions: a deleted element cannot be asked its id.
        var idByName = byName.ToDictionary(kv => kv.Key, kv => kv.Value.Id, StringComparer.Ordinal);

        // Each plain name with the same-looking copies the import made of it:
        // "White render", "White render 1", "White render 6987".
        var groups = new List<(string Name, List<Material> Members)>();
        foreach (var family in materials.Where(m => MadeByImport(m) && PlainName(m.Name) is not null)
                     .GroupBy(m => PlainName(m.Name)!, StringComparer.Ordinal))
        {
            var members = new List<Material>();
            if (byName.TryGetValue(family.Key, out var plain) && MadeByImport(plain)) members.Add(plain);
            members.AddRange(family);
            members = members.Where(m => LookAlike(m, members[0])).ToList();
            if (members.Count > 1) groups.Add((family.Key, members));
        }
        if (groups.Count == 0) return 0;

        // A material shown inside a family's geometry cannot be swapped for
        // another: it is the one its group keeps. A group with two such
        // members can only fold the rest into one of them.
        var elements = new FilteredElementCollector(doc).WhereElementIsNotElementType()
            .Where(e => e.Category is { CategoryType: CategoryType.Model }).ToList();
        var fixedIn = new HashSet<ElementId>();
        var interesting = groups.SelectMany(g => g.Members).Select(m => m.Id).ToHashSet();
        foreach (var e in elements)
            foreach (var id in Shown(e))
                if (interesting.Contains(id) && !fixedIn.Contains(id) && !Movable(doc, e, id)) fixedIn.Add(id);

        var pairs = new Dictionary<ElementId, (Material Old, Material Keep, string Name)>();
        foreach (var (name, members) in groups)
        {
            var keep = members.FirstOrDefault(m => fixedIn.Contains(m.Id))
                       ?? members.FirstOrDefault(m => m.Name == name)
                       ?? members[0];
            foreach (var old in members)
                if (old.Id != keep.Id && !fixedIn.Contains(old.Id)) pairs[old.Id] = (old, keep, name);
        }
        if (pairs.Count == 0) return 0;

        var merged = 0;
        using var tx = new Transaction(doc, "BIMy · One material per IFC material");
        try
        {
            tx.Start();
            var map = pairs.ToDictionary(kv => kv.Key, kv => kv.Value.Keep.Id);

            foreach (var type in new FilteredElementCollector(doc).OfClass(typeof(HostObjAttributes)).Cast<HostObjAttributes>())
            {
                var structure = type.GetCompoundStructure();
                if (structure is null) continue;
                var changed = false;
                for (var i = 0; i < structure.LayerCount; i++)
                    if (map.TryGetValue(structure.GetMaterialId(i), out var to)) { structure.SetMaterialId(i, to); changed = true; }
                if (changed) type.SetCompoundStructure(structure);
            }
            foreach (var e in new FilteredElementCollector(doc).WherePasses(new LogicalOrFilter(
                         new ElementClassFilter(typeof(FamilyInstance)), new ElementClassFilter(typeof(FamilySymbol)))))
                foreach (Parameter p in e.Parameters)
                    if (p.StorageType == StorageType.ElementId && !p.IsReadOnly && map.TryGetValue(p.AsElementId(), out var to))
                        p.Set(to);
            doc.Regenerate();

            // Believe the model, not the plan: delete only what nothing shows now.
            var stillShown = new HashSet<ElementId>();
            foreach (var e in elements)
                foreach (var id in Shown(e))
                    if (map.ContainsKey(id)) stillShown.Add(id);

            var gone = new HashSet<ElementId>();
            foreach (var (oldId, _) in pairs)
            {
                if (stillShown.Contains(oldId)) continue;
                doc.Delete(oldId);
                gone.Add(oldId);
                merged++;
            }
            // The keeper takes the plain name once nothing else holds it.
            foreach (var (_, keep, name) in pairs.Values.DistinctBy(p => p.Keep.Id))
            {
                if (keep.Name == name) continue;
                if (!idByName.TryGetValue(name, out var holder) || gone.Contains(holder)) keep.Name = name;
            }
            tx.Commit();
        }
        catch (Exception ex)
        {
            Log.Warn($"Material tidy-up rolled back: {ex.Message}");
            try { if (tx.HasStarted() && !tx.HasEnded()) tx.RollBack(); } catch { /* already undone */ }
            return 0;
        }
        if (merged > 0) Log.Info($"Merged {merged} material(s) the importer had made twice.");
        return merged;
    }

    /// <summary>The importer makes plain materials; a template's carry a render appearance.</summary>
    private static bool MadeByImport(Material m) => m.AppearanceAssetId == ElementId.InvalidElementId;

    private static bool LookAlike(Material a, Material b)
        => a.Color.IsValid && b.Color.IsValid
           && a.Color.Red == b.Color.Red && a.Color.Green == b.Color.Green && a.Color.Blue == b.Color.Blue
           && a.Transparency == b.Transparency;

    private static ICollection<ElementId> Shown(Element e)
    {
        try { return e.GetMaterialIds(false); }
        catch { return Array.Empty<ElementId>(); }
    }

    /// <summary>Is the material there through something this can repoint — a layer of its type, or a material parameter?</summary>
    private static bool Movable(Document doc, Element e, ElementId material)
    {
        if (e is HostObject && doc.GetElement(e.GetTypeId()) is HostObjAttributes type
            && type.GetCompoundStructure() is { } structure)
        {
            for (var i = 0; i < structure.LayerCount; i++)
                if (structure.GetMaterialId(i) == material) return true;
        }
        if (e is FamilyInstance instance)
        {
            if (Holds(instance, material) || Holds(instance.Symbol, material)) return true;
        }
        return false;
    }

    private static bool Holds(Element? e, ElementId material)
    {
        if (e is null) return false;
        foreach (Parameter p in e.Parameters)
            if (p.StorageType == StorageType.ElementId && !p.IsReadOnly && p.AsElementId() == material) return true;
        return false;
    }
}
