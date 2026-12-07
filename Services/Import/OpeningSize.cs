using BimyRevit.Models;

namespace BimyRevit.Services.Import;

/// <summary>
/// How big a door or window actually is, and which Revit type it therefore
/// needs.
///
/// The payload's element TYPE carries a nominal size, but the opening carries
/// the real one — and for an imported floorplan one type covers every door in
/// the building: 19 doors sharing "Door - 1" (900 × 2100) while their own
/// widths run from 1012 to 2941 mm. Taking the type's size, and keying the
/// Revit symbol by type id, produced one 900 mm door symbol and 19 identical
/// doors in openings of the right size — the hole was right and the door in it
/// was wrong.
///
/// In Revit a door's width and height ARE its type, so the symbol has to be
/// keyed by the effective size: one type per distinct size, which is also how a
/// Revit user would have built it.
/// </summary>
internal static class OpeningSize
{
    /// <summary>Sizes within a millimetre of each other are the same type.</summary>
    public readonly record struct Size(double WidthMm, double HeightMm)
    {
        public bool IsUsable => WidthMm > 0 && HeightMm > 0;
    }

    /// <summary>
    /// The opening's own size, falling back to its type's nominal size for a
    /// payload that only states the size once.
    /// </summary>
    public static Size Effective(OpeningDto op, ElementTypeDto? type) => new(
        op.WidthMm > 0 ? op.WidthMm : type?.WidthMm ?? 0,
        op.HeightMm > 0 ? op.HeightMm : type?.HeightMm ?? 0);

    /// <summary>
    /// Identity of the Revit symbol this opening needs: its kind, its type (so
    /// two payload types of the same size stay apart) and its real size.
    /// </summary>
    public static string SymbolKey(OpeningDto op, Size size)
        => $"{op.Kind}:{op.TypeId ?? "-"}:{Math.Round(size.WidthMm)}x{Math.Round(size.HeightMm)}";

    /// <summary>
    /// What the type is called in the Project Browser: the payload's own type
    /// name plus the size, in Revit's own "width × height" style, so a schedule
    /// reads the way a Revit user expects.
    /// </summary>
    public static string SymbolName(OpeningDto op, ElementTypeDto? type, Size size)
    {
        var stem = !string.IsNullOrWhiteSpace(type?.Name)
            ? type!.Name!.Trim()
            : op.Kind == "door" ? "BIMy Door" : "BIMy Window";
        return size.IsUsable
            ? $"{stem} {Math.Round(size.WidthMm)}×{Math.Round(size.HeightMm)}"
            : stem;
    }
}
