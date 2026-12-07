using System.Globalization;

namespace BimyRevit.Tests;

/// <summary>
/// Pins the thread's culture for the body of a test. Two things the add-in
/// shows users — a date and a megabyte count — are formatted in the user's own
/// culture, so asserting on them means saying which culture the assertion is
/// about.
/// </summary>
internal sealed class CultureScope : IDisposable
{
    private readonly CultureInfo _previous = CultureInfo.CurrentCulture;

    public CultureScope(string name) => CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(name);

    public static CultureScope Invariant() => new("");

    public void Dispose() => CultureInfo.CurrentCulture = _previous;
}
