using BimyRevit.Models;

namespace BimyRevit.Services.Import;

/// <summary>
/// When a wall is drawn thicker or thinner than its type adds up to, the wall
/// wins: it is what the app draws and what its rooms are measured against.
/// A Courtyard Residences payload sends 119 walls of 129 mm with a type of one
/// 500 mm layer; built at the type, every wall swelled 37 cm into its rooms and
/// each 84 m² flat came out at 77 m².
/// </summary>
internal static class WallLayers
{
    /// <summary>How far a wall may differ from its type before it gets its own.</summary>
    public const double ToleranceMm = 3;

    public static double Total(IEnumerable<TypeLayerDto>? layers)
        => layers?.Where(l => l.ThicknessMm > 0).Sum(l => l.ThicknessMm) ?? 0;

    /// <summary>
    /// True when <paramref name="wallMm"/> is a real thickness that the type's
    /// layers do not add up to.
    /// </summary>
    public static bool Differs(double wallMm, IEnumerable<TypeLayerDto>? layers)
    {
        var total = Total(layers);
        return wallMm > 0 && total > 0 && Math.Abs(total - wallMm) > ToleranceMm;
    }

    /// <summary>
    /// The type's build-up at <paramref name="wallMm"/>: the thickest layer —
    /// the core — takes up the difference, so finishes and insulation keep
    /// their thickness. When the other layers alone are already too thick for
    /// the wall, every layer shrinks in proportion instead. Membranes (no
    /// thickness) stay where they were.
    /// </summary>
    public static List<TypeLayerDto> Fit(IReadOnlyList<TypeLayerDto> layers, double wallMm)
    {
        var copy = layers.Select(l => new TypeLayerDto
        {
            Function = l.Function,
            MaterialId = l.MaterialId,
            ThicknessMm = l.ThicknessMm,
        }).ToList();
        var total = Total(copy);
        if (!(wallMm > 0) || !(total > 0)) return copy;

        var core = 0;
        for (var i = 1; i < copy.Count; i++)
            if (copy[i].ThicknessMm > copy[core].ThicknessMm) core = i;

        var rest = total - copy[core].ThicknessMm;
        if (wallMm - rest >= 1)
        {
            copy[core].ThicknessMm = wallMm - rest;
            return copy;
        }

        var k = wallMm / total;
        foreach (var l in copy.Where(l => l.ThicknessMm > 0))
            l.ThicknessMm *= k;
        return copy;
    }
}
