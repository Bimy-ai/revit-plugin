using Autodesk.Revit.DB;

namespace BimyRevit.Services.Ifc;

/// <summary>
/// Reads a freshly converted document for <see cref="IfcImportReport"/>: which
/// IFC GlobalIds are present, and whether each landed as a real Revit element
/// or as fixed geometry (a DirectShape — right category, right shape, right
/// properties, but no parameters to flex).
///
/// Revit's importer stamps every element it creates with the IFC GlobalId it
/// came from (the built-in "IfcGUID" parameter), which is what makes this an
/// audit rather than a guess.
/// </summary>
internal static class IfcImportAudit
{
    /// <param name="declared">Every GlobalId the file declares for an element or a space.</param>
    public static IfcArrival Read(Document doc, IReadOnlySet<string> declared)
    {
        var byGuid = new Dictionary<string, ArrivedElement>(StringComparer.Ordinal);
        var levels = 0;
        int strayNative = 0, strayFamily = 0, strayFixed = 0, straySpaces = 0;

        try
        {
            foreach (var element in new FilteredElementCollector(doc).WhereElementIsNotElementType())
            {
                if (element is Level) levels++;

                string? guid;
                try { guid = element.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString(); }
                catch { continue; }
                if (string.IsNullOrWhiteSpace(guid)) continue;

                if (declared.Contains(guid))
                {
                    // First one wins: an element split into several Revit elements
                    // (a wall and its sweeps) repeats the GlobalId on each.
                    byGuid.TryAdd(guid, new ArrivedElement(guid, element.Category?.Name ?? "", KindOf(element)));
                    continue;
                }

                // Not a GlobalId from the file. Every Revit element answers the
                // IfcGUID parameter with SOMETHING (it is derived from the
                // element's own id when nothing was stored), so this is how a
                // copy of a repeated element looks: a physical element, in the
                // model, that the file cannot be asked about by id.
                if (element is SpatialElement) straySpaces++;
                else if (IsPhysical(element))
                {
                    switch (KindOf(element))
                    {
                        case ArrivalKind.Fixed: strayFixed++; break;
                        case ArrivalKind.Family: strayFamily++; break;
                        default: strayNative++; break;
                    }
                }
            }
        }
        catch (Exception ex)
        {
            // An audit that cannot run must not cost the user the model it was
            // auditing: report what was read and say the rest is unknown.
            Log.Warn($"IFC import audit stopped early: {ex.Message}");
        }

        return new IfcArrival
        {
            ByGlobalId = byGuid,
            Levels = levels,
            UnidentifiedNative = strayNative,
            UnidentifiedFamily = strayFamily,
            UnidentifiedFixed = strayFixed,
            UnidentifiedSpaces = straySpaces,
        };
    }

    /// <summary>
    /// A thing in the building, as opposed to the furniture every Revit
    /// document carries (views, sun settings, base points, legend components).
    /// A document opened from an IFC holds no physical elements but the ones
    /// the importer made.
    /// </summary>
    private static bool IsPhysical(Element element)
        => (element is FamilyInstance or HostObject or DirectShape)
           && element.Category is { CategoryType: CategoryType.Model } category
           // The importer files a void it could not cut under a category of
           // this name. A void is not an element of the building.
           && !string.Equals(category.Name, "IfcOpeningElements", StringComparison.OrdinalIgnoreCase);

    // Categories whose native Revit element is a SYSTEM family. A family
    // instance in one of these is Revit's importer standing a family in for a
    // shape it could not sketch; a family instance anywhere else (doors,
    // windows, columns, framing, furniture) is exactly the native element.
    private static readonly HashSet<BuiltInCategory> SystemCategories = new()
    {
        BuiltInCategory.OST_Walls, BuiltInCategory.OST_Floors, BuiltInCategory.OST_Roofs,
        BuiltInCategory.OST_Ceilings, BuiltInCategory.OST_Stairs, BuiltInCategory.OST_Ramps,
        BuiltInCategory.OST_StairsRailing,
    };

    private static ArrivalKind KindOf(Element element)
    {
        if (element is DirectShape) return ArrivalKind.Fixed;
        if (element is FamilyInstance && element.Category is { } category
            && SystemCategories.Contains((BuiltInCategory)category.Id.Value))
            return ArrivalKind.Family;
        return ArrivalKind.Native;
    }
}
