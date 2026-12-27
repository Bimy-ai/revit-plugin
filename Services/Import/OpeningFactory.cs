using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Structure;

namespace BimyRevit.Services.Import;

/// <summary>
/// Doors, windows and plain openings, hosted on their payload walls.
///
/// Placement is BY WORLD POINT: the payload carries each opening's centre, the
/// family instance is created at that point on its host, and Revit projects it
/// onto the wall — which makes a door in an arc wall exactly as easy as one in
/// a straight wall. The wall cuts itself around the hosted instance; `unfilled`
/// records (a hole, nothing built in it) and machines with no door/window
/// family fall back to a real rectangular wall opening instead, so geometry
/// never silently diverges from the app.
/// </summary>
internal static class OpeningFactory
{
    public static void Build(BuildContext ctx)
    {
        // Two passes. Revit cuts a host around an insert when it first
        // regenerates the insert; set the insert's parameters before that and
        // the cut is skipped and stays skipped: Revit 2027 left every window
        // (whose sill is set here) standing in a solid wall, while the doors
        // (which have no sill to set) cut theirs. So: place everything, let
        // Revit regenerate once, and only then dress the instances.
        var placed = new List<(FamilyInstance Instance, Models.OpeningDto Op, double BaseOffset)>();
        foreach (var op in ctx.Model.Openings)
        {
            try
            {
                if (!ctx.WallsById.TryGetValue(op.HostWallId, out var host))
                {
                    ctx.Warn($"Opening {op.Id}: host wall {op.HostWallId} was not built — skipped.");
                    continue;
                }
                var level = ctx.LevelAt(op.Storey);

                var isPlainHole = op.Unfilled || op.Kind == "opening";
                var symbol = isPlainHole ? null : TypeFactory.OpeningSymbolFor(ctx, op);
                var countAs = isPlainHole ? "Openings" : op.Kind == "window" ? "Windows" : "Doors";
                if (symbol is null)
                {
                    CutOpening(ctx, host, op, level, countAs);
                    continue;
                }

                // The sill in the payload is measured from the WALL's base (the
                // storey base plus the wall's own base offset carries it).
                var baseOffset = host.get_Parameter(BuiltInParameter.WALL_BASE_OFFSET)?.AsDouble() ?? 0;
                var zSill = level.Elevation + baseOffset + ImportGeometry.Ft(op.SillMm);

                var instance = Place(ctx, op, host, level, symbol, zSill);
                if (instance is null)
                {
                    // A door that didn't take its host floats inside the wall
                    // and cuts nothing — worse than an honest hole, because it
                    // looks right until you walk into it.
                    CutOpening(ctx, host, op, level, countAs);
                    continue;
                }
                placed.Add((instance, op, baseOffset));
            }
            catch (Exception ex)
            {
                ctx.Warn($"Opening {op.Id}: {ex.Message}");
            }
        }

        if (placed.Count == 0) return;
        ctx.Doc.Regenerate();

        foreach (var (instance, op, baseOffset) in placed)
        {
            try
            {
                // Windows hang off their sill-height instance parameter; doors
                // sit on the wall base by construction.
                if (op.Kind == "window" || op.SillMm > 0)
                    ParamSet.TrySet(instance, BuiltInParameter.INSTANCE_SILL_HEIGHT_PARAM,
                        baseOffset + ImportGeometry.Ft(op.SillMm));

                try
                {
                    if (op.FlipHand) instance.flipHand();
                    if (op.FlipFacing) instance.flipFacing();
                }
                catch { /* some families refuse a flip — non-fatal */ }

                ctx.Brand(instance, op.Guid ?? op.Id);
                if (!string.IsNullOrWhiteSpace(op.Name))
                    ParamSet.TrySet(instance, BuiltInParameter.ALL_MODEL_MARK, op.Name!);
                ctx.Count(op.Kind == "window" ? "Windows" : "Doors");
            }
            catch (Exception ex)
            {
                ctx.Warn($"Opening {op.Id}: {ex.Message}");
            }
        }
    }

    /// <summary>
    /// Creates the instance and makes sure the wall really took it as its host.
    ///
    /// Revit will hand back a family instance that merely SITS at the point
    /// rather than being cut into the wall — and that is what shipped: doors
    /// and windows in exactly the right places, inside the wall, hosted by
    /// nothing, each one needing "Pick New Host" by hand. Two things fix it:
    /// placing the instance on the host's own location curve (the payload's
    /// centreline point is a few millimetres off it once Revit has rounded the
    /// wall, and half a wall thickness off it for a wall drawn on its face),
    /// and then checking <see cref="FamilyInstance.Host"/> instead of assuming.
    /// </summary>
    private static FamilyInstance? Place(
        BuildContext ctx, Models.OpeningDto op, Wall host, Level level, FamilySymbol symbol, double zSill)
    {
        var at = OnHostCurve(host, op, zSill);

        var instance = ctx.Doc.Create.NewFamilyInstance(at, symbol, host, level, StructuralType.NonStructural);
        if (Hosted(instance, host)) return instance;

        // Host is sometimes only populated once the model has regenerated.
        ctx.Doc.Regenerate();
        if (Hosted(instance, host)) return instance;

        // Try the overload that names the host and nothing else, so a level
        // cannot win the instance instead.
        try { ctx.Doc.Delete(instance.Id); } catch { /* it will be reported below */ }
        var retry = ctx.Doc.Create.NewFamilyInstance(at, symbol, host, StructuralType.NonStructural);
        if (Hosted(retry, host)) return retry;
        ctx.Doc.Regenerate();
        if (Hosted(retry, host)) return retry;

        try { ctx.Doc.Delete(retry.Id); } catch { /* ditto */ }
        ctx.Warn($"Opening {op.Id}: Revit would not host it in wall {op.HostWallId} — cut as a plain opening.");
        return null;
    }

    private static bool Hosted(FamilyInstance? instance, Wall host)
    {
        try { return instance?.Host?.Id == host.Id; }
        catch { return false; }
    }

    /// <summary>
    /// The opening's centre, moved onto the host wall's location curve and
    /// lifted to its sill. Projecting perpendicularly keeps the position ALONG
    /// the wall, which is the part the payload is authoritative about.
    /// </summary>
    private static XYZ OnHostCurve(Wall host, Models.OpeningDto op, double zSill)
    {
        var wanted = ImportGeometry.Pt(op.Center, zSill);
        if (host.Location is not LocationCurve lc) return wanted;
        try
        {
            var curve = lc.Curve;
            var inPlane = new XYZ(wanted.X, wanted.Y, curve.GetEndPoint(0).Z);
            var hit = curve.Project(inPlane);
            return hit is null ? wanted : new XYZ(hit.XYZPoint.X, hit.XYZPoint.Y, zSill);
        }
        catch
        {
            return wanted;
        }
    }

    /// <summary>A rectangular wall opening — the honest fallback that keeps the
    /// void exactly where and how big the app says.</summary>
    private static void CutOpening(BuildContext ctx, Wall host, Models.OpeningDto op, Level level, string countAs)
    {
        try
        {
            if (host.Location is not LocationCurve lc)
            {
                ctx.Warn($"Opening {op.Id}: host has no location curve.");
                return;
            }
            var curve = lc.Curve;
            var center = ImportGeometry.Pt(op.Center, level.Elevation);
            var at = curve.Project(center);
            if (at is null)
            {
                ctx.Warn($"Opening {op.Id}: centre does not project onto its wall.");
                return;
            }
            // Corners measured along the wall from the projected centre. For an
            // arc wall NewOpening still wants two points — Revit measures the
            // cut along the curve between them.
            var halfW = ImportGeometry.Ft(op.WidthMm) / 2;
            var p0 = PointAlong(curve, at.Parameter, -halfW);
            var p1 = PointAlong(curve, at.Parameter, +halfW);
            var baseOffset = host.get_Parameter(BuiltInParameter.WALL_BASE_OFFSET)?.AsDouble() ?? 0;
            var z0 = level.Elevation + baseOffset + ImportGeometry.Ft(op.SillMm);
            var z1 = z0 + ImportGeometry.Ft(Math.Max(50, op.HeightMm));

            var opening = ctx.Doc.Create.NewOpening(
                host,
                new XYZ(p0.X, p0.Y, z0),
                new XYZ(p1.X, p1.Y, z1));
            ctx.Brand(opening, op.Guid ?? op.Id);
            ctx.Count(countAs == "Openings" ? "Openings" : countAs + " (as openings)");
        }
        catch (Exception ex)
        {
            ctx.Warn($"Opening {op.Id}: {ex.Message}");
        }
    }

    private static XYZ PointAlong(Curve curve, double fromParameter, double distanceFt)
    {
        try
        {
            // Normalized-parameter walk: robust for lines and arcs alike.
            var p0 = curve.ComputeNormalizedParameter(fromParameter);
            var length = Math.Max(curve.Length, 1e-6);
            var p = Math.Max(0.0, Math.Min(1.0, p0 + distanceFt / length));
            return curve.Evaluate(p, normalized: true);
        }
        catch
        {
            return curve.Evaluate(0.5, normalized: true);
        }
    }
}
