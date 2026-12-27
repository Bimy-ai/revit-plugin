using BimyRevit.Models;

namespace BimyRevit.Services.Import;

/// <summary>
/// The height above its level at which Revit looks for a room's boundaries.
///
/// Revit floods a room along one horizontal plane per level, its "computation
/// height", and only walls that plane passes through bound it. The stock
/// templates put the plane at 0 mm: on the level itself. The app's walls
/// start a slab's thickness above their level (150 mm in the house that showed
/// it), so the plane ran underneath every wall and all fourteen rooms came out
/// "not enclosed", with no area. The plane has to sit inside the walls.
/// </summary>
internal static class RoomComputationHeight
{
    /// <summary>Revit's own suggestion, and what most templates outside the stock ones use.</summary>
    public const double PreferredMm = 1200;

    /// <summary>How far inside a wall's base and top the plane must stay.</summary>
    private const double MarginMm = 50;

    /// <summary>
    /// The computation height for <paramref name="storey"/>, or null when
    /// <paramref name="currentMm"/> (the template's value) already passes
    /// through every wall on it.
    /// </summary>
    public static double? For(RevitModel model, int storey, double currentMm)
    {
        var walls = model.Walls.Where(w => w.Storey == storey).ToList();
        if (walls.Count == 0) return null;

        // Through EVERY wall on the storey: above the highest base, below
        // the lowest top.
        var low = walls.Max(w => w.BaseOffsetMm) + MarginMm;
        var high = walls.Where(w => w.HeightMm > 0)
            .Select(w => w.BaseOffsetMm + w.HeightMm)
            .DefaultIfEmpty(double.MaxValue)
            .Min() - MarginMm;

        if (currentMm >= low && currentMm <= high) return null;
        if (PreferredMm >= low && PreferredMm <= high) return PreferredMm;
        // A storey too short or too odd for 1200 mm: the middle of the band
        // the walls share, or failing that just above the highest base.
        return high > low ? (low + high) / 2 : low;
    }
}
