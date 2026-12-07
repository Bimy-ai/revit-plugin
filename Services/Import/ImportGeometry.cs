using Autodesk.Revit.DB;

namespace BimyRevit.Services.Import;

/// <summary>
/// Unit and geometry converters for the `bimy-revit-model/1` payload. The
/// payload speaks integer millimetres in Revit's own plan frame (+x east,
/// +y north, z up), so conversion is unit-only — no axis gymnastics here.
///
/// The arithmetic itself lives in <see cref="PlanGeometry"/>, which knows
/// nothing about Revit and is therefore unit-tested; this file is the thin
/// layer that turns the result into Revit objects.
/// </summary>
internal static class ImportGeometry
{
    /// <summary>Sub-millimetre edges are measurement noise; Revit rejects
    /// curves shorter than its ~1/256 ft tolerance anyway.</summary>
    public const double MinEdgeFt = PlanGeometry.MinEdgeFt;

    public static double Ft(double mm) => UnitUtils.ConvertToInternalUnits(mm, UnitTypeId.Millimeters);

    public static XYZ Pt(double[] xyMm, double zFt = 0)
        => new(Ft(xyMm[0]), Ft(xyMm[1]), zFt);

    public static XYZ Pt(PlanGeometry.PlanPoint xyMm, double zFt = 0)
        => new(Ft(xyMm.X), Ft(xyMm.Y), zFt);

    /// <summary>
    /// A closed, planar CurveLoop from a payload ring at elevation
    /// <paramref name="zFt"/> — consecutive duplicates merged, sub-mm edges
    /// dropped, winding normalized to <paramref name="counterClockwise"/>
    /// (outer loops CCW, holes CW keeps every Revit consumer happy).
    /// Null when fewer than three usable points survive.
    /// </summary>
    public static CurveLoop? Loop(IReadOnlyList<double[]> ringMm, double zFt, bool counterClockwise = true)
    {
        var pts = PlanGeometry.CleanRing(ringMm, counterClockwise);
        if (pts.Count < 3) return null;

        var loop = new CurveLoop();
        var added = 0;
        for (var i = 0; i < pts.Count; i++)
        {
            var a = Pt(pts[i], zFt);
            var b = Pt(pts[(i + 1) % pts.Count], zFt);
            if (a.DistanceTo(b) < MinEdgeFt) continue;
            try
            {
                loop.Append(Line.CreateBound(a, b));
                added++;
            }
            catch
            {
                // Degenerate segment — skip and hope the rest still closes.
            }
        }
        return added >= 3 ? loop : null;
    }

    /// <summary>Outer ring + holes → the loop list Floor/Ceiling.Create and
    /// CreateExtrusionGeometry expect. Empty when the outer ring is unusable.</summary>
    public static IList<CurveLoop> Loops(
        IReadOnlyList<double[]> outerMm,
        IEnumerable<IReadOnlyList<double[]>>? holesMm,
        double zFt)
    {
        var loops = new List<CurveLoop>();
        var outer = Loop(outerMm, zFt, counterClockwise: true);
        if (outer is null) return loops;
        loops.Add(outer);
        foreach (var hole in holesMm ?? Enumerable.Empty<IReadOnlyList<double[]>>())
        {
            var inner = Loop(hole, zFt, counterClockwise: false);
            if (inner is not null) loops.Add(inner);
        }
        return loops;
    }

    /// <summary>A full-circle loop (two semicircular arcs — Revit refuses a
    /// single 360° arc in a CurveLoop).</summary>
    public static CurveLoop? Circle(double[] centerMm, double rMm, double zFt)
    {
        var r = Ft(rMm);
        if (r < MinEdgeFt) return null;
        var c = Pt(centerMm, zFt);
        var p0 = c + new XYZ(r, 0, 0);
        var p1 = c - new XYZ(r, 0, 0);
        var top = c + new XYZ(0, r, 0);
        var bottom = c - new XYZ(0, r, 0);
        var loop = new CurveLoop();
        loop.Append(Arc.Create(p0, p1, top));
        loop.Append(Arc.Create(p1, p0, bottom));
        return loop;
    }

    /// <summary>
    /// The wall's location curve: the payload's true arc when it carries one
    /// (start → end the way round the stored centre that `ccw` states), else
    /// the straight line. Null when the geometry is degenerate.
    /// </summary>
    public static Curve? WallCurve(Models.WallDto w, double zFt)
    {
        var a = Pt(w.A, zFt);
        var b = Pt(w.B, zFt);
        if (w.Arc is null)
            return a.DistanceTo(b) < MinEdgeFt ? null : Line.CreateBound(a, b);

        var mid = PlanGeometry.ArcMidpoint(w.A, w.B, w.Arc.Center, w.Arc.RMm, w.Arc.Ccw);
        if (mid is null) return null;
        try { return Arc.Create(a, b, Pt(mid.Value, zFt)); }
        catch { return a.DistanceTo(b) < MinEdgeFt ? null : Line.CreateBound(a, b); }
    }
}
