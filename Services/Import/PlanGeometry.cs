namespace BimyRevit.Services.Import;

/// <summary>
/// The plan-geometry arithmetic behind <see cref="ImportGeometry"/>, in payload
/// millimetres and free of any Revit type — ring clean-up, winding, signed
/// area, arc sweeps. It lives apart for one reason: this is the part that can be
/// wrong in a way no eye catches (a reversed hole, an arc bulging the long way
/// round), and only code with no Revit dependency can be unit-tested. Scale is
/// irrelevant to every formula here, so working in millimetres rather than
/// Revit's feet changes nothing but the tolerance's units.
/// </summary>
internal static class PlanGeometry
{
    /// <summary>Millimetres in one Revit internal unit (a foot).</summary>
    public const double MmPerFoot = 304.8;

    /// <summary>Sub-millimetre edges are measurement noise; Revit rejects
    /// curves shorter than its ~1/256 ft tolerance anyway.</summary>
    public const double MinEdgeFt = 0.0035;

    /// <summary>The same threshold in payload units: ≈1.07 mm.</summary>
    public const double MinEdgeMm = MinEdgeFt * MmPerFoot;

    public readonly record struct PlanPoint(double X, double Y);

    /// <summary>
    /// A payload ring reduced to the corners that survive: points that aren't
    /// pairs are ignored, consecutive duplicates merged, an explicit closing
    /// point dropped, and the winding normalised to
    /// <paramref name="counterClockwise"/> (outer loops CCW, holes CW keeps
    /// every Revit consumer happy). Empty when fewer than three corners remain,
    /// which is the caller's signal that the ring has collapsed.
    /// </summary>
    public static List<PlanPoint> CleanRing(IReadOnlyList<double[]>? ringMm, bool counterClockwise = true)
    {
        var pts = new List<PlanPoint>();
        if (ringMm is null || ringMm.Count < 3) return pts;

        foreach (var p in ringMm)
        {
            if (p is null || p.Length < 2) continue;
            var next = new PlanPoint(p[0], p[1]);
            if (pts.Count > 0 && Distance(pts[^1], next) < MinEdgeMm) continue;
            pts.Add(next);
        }
        if (pts.Count > 1 && Distance(pts[0], pts[^1]) < MinEdgeMm) pts.RemoveAt(pts.Count - 1);
        if (pts.Count < 3)
        {
            pts.Clear();
            return pts;
        }

        if (SignedArea(pts) < 0 == counterClockwise) pts.Reverse();
        return pts;
    }

    /// <summary>Shoelace area: positive counter-clockwise, negative clockwise.</summary>
    public static double SignedArea(IReadOnlyList<PlanPoint> pts)
    {
        double sum = 0;
        for (var i = 0; i < pts.Count; i++)
        {
            var a = pts[i];
            var b = pts[(i + 1) % pts.Count];
            sum += a.X * b.Y - b.X * a.Y;
        }
        return sum / 2;
    }

    /// <summary>
    /// The point halfway along the arc that runs from <paramref name="aMm"/> to
    /// <paramref name="bMm"/> about <paramref name="centerMm"/> in the stated
    /// direction — the third point Revit's <c>Arc.Create</c> wants, and what
    /// decides whether a curved wall bulges the way it was drawn or the long
    /// way round. Null when the arc is degenerate: no radius, no sweep, or a
    /// full turn (which Revit refuses as a single bounded arc).
    /// </summary>
    public static PlanPoint? ArcMidpoint(double[]? aMm, double[]? bMm, double[]? centerMm, double rMm, bool ccw)
    {
        if (aMm is not { Length: >= 2 } || bMm is not { Length: >= 2 } || centerMm is not { Length: >= 2 })
            return null;
        if (rMm < MinEdgeMm) return null;

        var a0 = Math.Atan2(aMm[1] - centerMm[1], aMm[0] - centerMm[0]);
        var a1 = Math.Atan2(bMm[1] - centerMm[1], bMm[0] - centerMm[0]);
        var sweep = a1 - a0;
        // Normalise the sweep into the direction the payload states.
        if (ccw && sweep <= 0) sweep += 2 * Math.PI;
        if (!ccw && sweep >= 0) sweep -= 2 * Math.PI;
        if (Math.Abs(sweep) < 1e-4 || Math.Abs(sweep) > 2 * Math.PI - 1e-4) return null;

        var mid = a0 + sweep / 2;
        return new PlanPoint(
            centerMm[0] + rMm * Math.Cos(mid),
            centerMm[1] + rMm * Math.Sin(mid));
    }

    public static double Distance(PlanPoint a, PlanPoint b)
    {
        var dx = a.X - b.X;
        var dy = a.Y - b.Y;
        return Math.Sqrt(dx * dx + dy * dy);
    }
}
