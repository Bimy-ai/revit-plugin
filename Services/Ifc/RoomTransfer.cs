using System.Diagnostics;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Architecture;
using BimyRevit.Services.Import;

namespace BimyRevit.Services.Ifc;

/// <summary>
/// Brings into the converted model the rooms Revit made of the spaces-only copy
/// (see <see cref="SpaceSplitter"/>): the same rooms, with the same names,
/// numbers, limits, GlobalIds and property-set values, made by Revit's own
/// importer — only now added to the finished building, where Revit works out
/// each room once instead of after every wall and vault.
///
/// Room volumes are the one thing that can still not finish. Revit computes a
/// volume by intersecting the room with everything that bounds it, and under a
/// faceted dome (St Peter's Basilica) that intersection never returns — with
/// the rooms added during the import or after it. The importer's template has
/// volumes on; for a model with faceted shapes they are switched off first
/// (Areas only), and the report says so.
/// </summary>
internal static class RoomTransfer
{
    internal sealed record Outcome(int Made, int Added, int Enclosed, bool VolumesOff, double Seconds, int Separators = 0)
    {
        /// <summary>Copies whose number (name) differed from their room's and was set back.</summary>
        public int Renumbered { get; init; }
        public int Renamed { get; init; }
    }

    /// <param name="source">The spaces-only copy, opened the way the model was (the caller closes it).</param>
    /// <param name="keepVolumes">False: switch room volumes off before adding the rooms.</param>
    /// <param name="unbounded">GlobalIds of the spaces the file gives no boundaries (see <see cref="SpaceSplitter.Outcome"/>).</param>
    /// <remarks>
    /// Run it with Revit's errors answered (as the importer does): adding rooms and
    /// their separation lines regenerates the walls, and a wall join the importer
    /// had to let go of ("Can't keep elements joined") is raised again here.
    /// </remarks>
    public static Outcome Run(Document model, Document source, bool keepVolumes, IReadOnlySet<string> unbounded)
    {
        var clock = Stopwatch.StartNew();
        var rooms = new FilteredElementCollector(source)
            .OfCategory(BuiltInCategory.OST_Rooms)
            .WhereElementIsNotElementType()
            .ToList();
        if (rooms.Count == 0) return new Outcome(0, 0, 0, false, clock.Elapsed.TotalSeconds);

        var added = new List<Room>();
        var volumesOff = false;
        int separators = 0, renumbered = 0, renamed = 0;
        using (var tx = new Transaction(model, "BIMy · Rooms"))
        {
            tx.Start();
            Quiet(tx);
            var volumes = AreaVolumeSettings.GetAreaVolumeSettings(model);
            if (!keepVolumes && volumes.ComputeVolumes)
            {
                volumes.ComputeVolumes = false;
                volumesOff = true;
            }

            var options = new CopyPasteOptions();
            options.SetDuplicateTypeNamesHandler(new UseDestinationTypes());

            // The importer outlines a space the file gives no boundaries with
            // room-separation lines — in an ordinary import as here. A bounded
            // space it leaves to its walls, which the spaces copy does not have,
            // so its outline here is an artefact of the copy and stays behind.
            var lines = OutlinesOf(source, rooms, unbounded);
            if (lines.Count > 0)
                separators = ElementTransformUtils.CopyElements(source, lines, model, Transform.Identity, options).Count;

            // One at a time, so each copy is known to be its room's (in one
            // copy of all of them, a copy can only be told by where it stands,
            // and that missed a third of a school's 379). A copy is not quite its
            // room: Revit gives it a new IfcGUID — the GlobalId that ties a room
            // to its IfcSpace — and a new number when another room already has
            // the room's, as the file's repeated names do. Both are set back,
            // and the name with them.
            foreach (var room in rooms)
            {
                foreach (var id in ElementTransformUtils.CopyElements(source, new[] { room.Id }, model, Transform.Identity, options))
                {
                    if (model.GetElement(id) is not Room copy) continue;
                    added.Add(copy);
                    if (Restore(room, copy, BuiltInParameter.ROOM_NUMBER)) renumbered++;
                    if (Restore(room, copy, BuiltInParameter.ROOM_NAME)) renamed++;
                    Restore(room, copy, BuiltInParameter.IFC_GUID);
                }
            }
            if (tx.Commit() != TransactionStatus.Committed)
            {
                Log.Warn("Rooms were not added: Revit rolled the copy back.");
                return new Outcome(rooms.Count, 0, 0, false, clock.Elapsed.TotalSeconds);
            }
        }

        var enclosed = added.Count(r => r.IsValidObject && r.Area > 1e-6);
        return new Outcome(rooms.Count, added.Count, enclosed, volumesOff, clock.Elapsed.TotalSeconds, separators)
        {
            Renumbered = renumbered,
            Renamed = renamed,
        };
    }

    /// <summary>Sets <paramref name="to"/>'s text parameter to <paramref name="from"/>'s; true when it changed.</summary>
    private static bool Restore(Element from, Element to, BuiltInParameter which)
    {
        var value = from.get_Parameter(which)?.AsString();
        var target = to.get_Parameter(which);
        if (value is null || target is null || target.IsReadOnly || target.AsString() == value) return false;
        return target.Set(value);
    }

    /// <summary>
    /// The separation lines of the unbounded spaces: all the importer drew when
    /// no space has boundaries (the usual case — an exporter writes them for all
    /// or for none), none when every space has them, and otherwise the lines
    /// that enclose an unbounded space's room.
    /// </summary>
    private static List<ElementId> OutlinesOf(Document source, List<Element> rooms, IReadOnlySet<string> unbounded)
    {
        if (unbounded.Count == 0) return new List<ElementId>();
        var guids = rooms.Select(r => r.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString()).ToList();
        if (guids.All(g => g is not null && unbounded.Contains(g)))
            return new FilteredElementCollector(source)
                .OfCategory(BuiltInCategory.OST_RoomSeparationLines)
                .WhereElementIsNotElementType()
                .ToElementIds()
                .ToList();

        var lines = new HashSet<ElementId>();
        var separation = new ElementId(BuiltInCategory.OST_RoomSeparationLines);
        var options = new SpatialElementBoundaryOptions();
        foreach (var room in rooms.OfType<Room>())
        {
            var guid = room.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString();
            if (guid is null || !unbounded.Contains(guid)) continue;
            var loops = room.GetBoundarySegments(options);
            if (loops is null) continue;
            foreach (var loop in loops)
            foreach (var segment in loop)
                if (source.GetElement(segment.ElementId) is CurveElement { Category: { } category } && category.Id == separation)
                    lines.Add(segment.ElementId);
        }
        return lines.ToList();
    }

    private static void Quiet(Transaction tx)
    {
        var options = tx.GetFailureHandlingOptions();
        options.SetFailuresPreprocessor(new SuppressWarningsPreprocessor());
        options.SetClearAfterRollback(true);
        options.SetForcedModalHandling(true);
        tx.SetFailureHandlingOptions(options);
    }

    private sealed class UseDestinationTypes : IDuplicateTypeNamesHandler
    {
        public DuplicateTypeAction OnDuplicateTypeNamesFound(DuplicateTypeNamesHandlerArgs args) => DuplicateTypeAction.UseDestinationTypes;
    }
}
