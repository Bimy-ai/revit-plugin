using BimyRevit.Models;

namespace BimyRevit.Services.Import;

/// <summary>
/// Moves a payload's plan so the building sits on Revit's internal origin.
///
/// The app's coordinates are whatever its own frame says — a floorplan imported
/// from a drawing routinely lands tens of metres from zero (the project that
/// prompted this was centred 26 m east and 37 m north). Revit puts its project
/// base point, its default view extents and its 3D view target at the origin,
/// so that building opens off in a corner of the screen with nothing visible
/// until the user zooms to fit. Every importer worth using centres instead.
///
/// It is done here, once, by translating the payload itself: every factory then
/// reads already-centred numbers, and nothing has to remember to apply an
/// offset. Only WORLD-frame coordinates move — a furniture type's mesh is local
/// to its instance, and a slope's uphill vector is a direction, not a place.
/// </summary>
internal static class PlanCentering
{
    /// <summary>A plan translation in payload millimetres.</summary>
    public readonly record struct Offset(double Dx, double Dy)
    {
        public static readonly Offset None = new(0, 0);

        /// <summary>Sub-millimetre offsets are not worth the log line.</summary>
        public bool IsNegligible => Math.Abs(Dx) < 1 && Math.Abs(Dy) < 1;

        public override string ToString() => $"{Dx:0} mm east, {Dy:0} mm north";
    }

    /// <summary>
    /// Centres <paramref name="model"/> on the origin and returns the
    /// translation that was applied (<see cref="Offset.None"/> when there was
    /// nothing to move).
    /// </summary>
    public static Offset Center(RevitModel model)
    {
        var offset = For(model);
        if (!offset.IsNegligible) Apply(model, offset);
        return offset;
    }

    /// <summary>The translation that would put the plan's bounding box centre on the origin.</summary>
    public static Offset For(RevitModel model)
    {
        double minX = double.MaxValue, minY = double.MaxValue;
        double maxX = double.MinValue, maxY = double.MinValue;
        var seen = false;

        void See(double[]? p)
        {
            if (p is not { Length: >= 2 }) return;
            seen = true;
            minX = Math.Min(minX, p[0]);
            maxX = Math.Max(maxX, p[0]);
            minY = Math.Min(minY, p[1]);
            maxY = Math.Max(maxY, p[1]);
        }

        void SeeRing(IEnumerable<double[]>? ring)
        {
            if (ring is null) return;
            foreach (var p in ring) See(p);
        }

        // The building's footprint, not its construction aids: an arc's centre
        // can sit far outside the wall it belongs to, and would drag the box
        // with it.
        foreach (var w in model.Walls) { See(w.A); See(w.B); }

        // Walls are the building. When there are any, they alone set the box:
        // the rest is derived from them or hangs off them, and a derived shape
        // can be wrong. A traced plan's room ring with one stray vertex 53 m out
        // moved a 17 m house 27 m off the origin. Without walls, use what there is.
        if (seen) return new Offset(-(minX + maxX) / 2, -(minY + maxY) / 2);

        foreach (var g in model.Grids) { See(g.A); See(g.B); }
        foreach (var s in model.Floors.Concat(model.Ceilings)) SeeRing(s.Ring);
        foreach (var r in model.Roofs) SeeRing(r.Ring);
        foreach (var r in model.Rooms) { See(r.Point); SeeRing(r.Ring); }
        foreach (var o in model.Openings) See(o.Center);
        foreach (var f in model.Furniture) See(f.At);
        foreach (var e in model.SolidElements)
        {
            if (e.At is { Length: >= 2 }) See(e.At);
            else foreach (var x in e.Extrusions) SeeRing(x.Ring);
        }

        if (!seen) return Offset.None;
        return new Offset(-(minX + maxX) / 2, -(minY + maxY) / 2);
    }

    /// <summary>Translates every world-frame plan coordinate in the payload.</summary>
    public static void Apply(RevitModel model, Offset offset)
    {
        void Move(double[]? p)
        {
            if (p is not { Length: >= 2 }) return;
            p[0] += offset.Dx;
            p[1] += offset.Dy;
        }

        void MoveRing(IEnumerable<double[]>? ring)
        {
            if (ring is null) return;
            foreach (var p in ring) Move(p);
        }

        void MoveRings(IEnumerable<List<double[]>>? rings)
        {
            if (rings is null) return;
            foreach (var ring in rings) MoveRing(ring);
        }

        foreach (var g in model.Grids) { Move(g.A); Move(g.B); }

        foreach (var w in model.Walls)
        {
            Move(w.A);
            Move(w.B);
            Move(w.Arc?.Center);
        }

        foreach (var o in model.Openings) Move(o.Center);

        foreach (var s in model.Floors.Concat(model.Ceilings))
        {
            MoveRing(s.Ring);
            MoveRings(s.Holes);
            Move(s.Slope?.RefMm);   // a place; Slope.Uphill is a direction and stays
        }

        foreach (var r in model.Roofs)
        {
            MoveRing(r.Ring);
            MoveRings(r.Holes);
            // A roof's mesh is world-frame in plan (only its z is storey-relative).
            if (r.Mesh is { } mesh)
                for (var i = 0; i + 2 < mesh.Positions.Count; i += 3)
                {
                    mesh.Positions[i] += offset.Dx;
                    mesh.Positions[i + 1] += offset.Dy;
                }
        }

        foreach (var e in model.SolidElements)
        {
            // A placed solid carries its own local frame: move the anchor and
            // its extrusions follow. A world-frame solid has no anchor, so its
            // rings are the thing to move.
            if (e.At is { Length: >= 2 })
            {
                Move(e.At);
                continue;
            }
            foreach (var x in e.Extrusions)
            {
                MoveRing(x.Ring);
                MoveRings(x.Holes);
            }
            foreach (var c in e.Cylinders) Move(c.Center);
        }

        // Furniture TYPES are meshes in their own local frame — only the
        // placements move.
        foreach (var f in model.Furniture) Move(f.At);

        foreach (var r in model.Rooms)
        {
            Move(r.Point);
            MoveRing(r.Ring);
            MoveRings(r.Holes);
        }
    }
}
