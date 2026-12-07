namespace BimyRevit.Services;

/// <summary>
/// The expandable "what didn't come across" block under a native pull's summary
/// dialog: the payload's own declared counts against what the build actually
/// produced, then the warnings the factories raised. The one place the add-in
/// admits to losing something, so it is worth a test rather than a glance.
/// </summary>
internal static class PullSummary
{
    /// <summary>Warnings listed in full before the rest is folded into a count.</summary>
    public const int MaxWarningLines = 12;

    /// <summary>The element kinds whose declared-vs-built totals are comparable:
    /// one payload element becomes one Revit element for each of them.</summary>
    private static readonly (string Stat, string Count)[] Comparable =
    {
        ("walls", "Walls"),
        ("floors", "Floors"),
        ("ceilings", "Ceilings"),
        ("roofs", "Roofs"),
    };

    /// <summary>Null when the build has nothing to apologise for.</summary>
    public static string? Detail(
        IReadOnlyDictionary<string, int>? counts,
        IReadOnlyList<string>? warnings,
        IReadOnlyDictionary<string, int>? stats)
    {
        var lines = new List<string>();

        var declared = 0;
        var built = 0;
        foreach (var (stat, count) in Comparable)
        {
            declared += Value(stats, stat);
            built += Value(counts, count);
        }
        if (declared > built)
            lines.Add($"{declared - built} element(s) could not be built — see the log.");

        if (warnings is { Count: > 0 })
        {
            lines.Add("Warnings:");
            lines.AddRange(warnings.Take(MaxWarningLines).Select(w => " · " + w));
            if (warnings.Count > MaxWarningLines)
                lines.Add($" · …and {warnings.Count - MaxWarningLines} more (see the log).");
        }

        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    private static int Value(IReadOnlyDictionary<string, int>? source, string key)
        => source is not null && source.TryGetValue(key, out var n) ? n : 0;
}
