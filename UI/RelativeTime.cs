using System.Globalization;

namespace BimyRevit.UI;

/// <summary>
/// "3 min ago" / "yesterday" / "12 Mar 2026" — the subtitle of every row in the
/// project picker. Takes the current instant as an argument so the buckets can
/// be tested; the picker calls the one-argument overload.
/// </summary>
internal static class RelativeTime
{
    public static string Ago(DateTimeOffset? when) => Ago(when, DateTimeOffset.Now);

    public static string Ago(DateTimeOffset? when, DateTimeOffset now)
    {
        if (when is null) return "at an unknown time";
        var delta = now - when.Value;
        // A future timestamp is a clock-skew artefact, not a prediction.
        if (delta < TimeSpan.Zero) return "just now";
        if (delta.TotalMinutes < 1) return "just now";
        if (delta.TotalMinutes < 60) return $"{(int)delta.TotalMinutes} min ago";
        if (delta.TotalHours < 24) return $"{(int)delta.TotalHours} h ago";
        if (delta.TotalDays < 2) return "yesterday";
        if (delta.TotalDays < 30) return $"{(int)delta.TotalDays} days ago";
        return when.Value.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture);
    }
}
