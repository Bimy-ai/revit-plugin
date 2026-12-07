namespace BimyRevit.Services.Import;

/// <summary>
/// What an imported wall should be made of, and what it should be a copy of.
///
/// Both answers used to come from the user's template by accident. The base
/// type was whatever <c>GetDefaultElementTypeId</c> returned — in the
/// Imperial multi-discipline template a "Wall - Plan Partition" — so every
/// BIMy wall inherited that type's rules and graphics. And the material was
/// whatever the payload said, which for a floorplan import is the app's
/// placeholder <c>concrete</c> on every single wall, giving a building made
/// entirely of cast-in-place concrete that nobody chose.
///
/// Revit has conventional answers for both: Generic is the type you copy when
/// you mean "a wall, construction unspecified", and "Default Wall" is the
/// material that says the same thing about the material. Walls the app DOES
/// specify — a brick cavity, a timber frame — still come through as they are.
/// </summary>
internal static class WallDefaults
{
    /// <summary>Revit's own stock material for an unspecified wall.</summary>
    public const string DefaultMaterialName = "Default Wall";

    /// <summary>
    /// The app's placeholder material: its canonical id for "no material was
    /// chosen", which the bridge spells as cast-in-place concrete.
    /// </summary>
    public const string PlaceholderMaterialId = "concrete";

    /// <summary>
    /// True when a wall layer should get Revit's "Default Wall" rather than the
    /// payload's material — either because nothing was specified, or because
    /// what was specified is the app's placeholder.
    /// </summary>
    public static bool WantsRevitDefaultMaterial(string? payloadMaterialId)
        => string.IsNullOrWhiteSpace(payloadMaterialId)
           || string.Equals(payloadMaterialId.Trim(), PlaceholderMaterialId, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// How good a starting point a template's wall type is for a BIMy wall:
    /// lower sorts first. Generic wins; anything else is taken in name order so
    /// the choice is at least deterministic across machines and templates.
    /// </summary>
    public static int BaseTypeRank(string? revitTypeName)
        => revitTypeName is not null
           && revitTypeName.TrimStart().StartsWith("Generic", StringComparison.OrdinalIgnoreCase)
            ? 0
            : 1;
}
