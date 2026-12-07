using BimyRevit.Models;
using BimyRevit.Services;

namespace BimyRevit.UI;

/// <summary>One row of the project picker. Public getters only — the list is
/// rebuilt, never mutated. The property NAMES are the row template's data
/// bindings (see ProjectPickerDialog.RowTemplateXaml); renaming one silently
/// blanks a column.</summary>
internal sealed class ProjectRow
{
    public string ProjectId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Emoji { get; init; } = DefaultEmoji;
    public string Subtitle { get; init; } = string.Empty;
    /// <summary>Lower-cased haystack the search box filters against.</summary>
    public string SearchKey { get; init; } = string.Empty;

    public const string DefaultEmoji = "🏗";
}

/// <summary>
/// Turns the API's project list into picker rows: what each row says and what
/// the search box matches on. Kept out of the dialog so it can be tested
/// without a window — the subtitle and the search key are both easy to break in
/// ways that look fine until someone types in the box.
/// </summary>
internal static class ProjectRows
{
    public static List<ProjectRow> Build(
        IReadOnlyList<BimyProject> projects,
        IReadOnlyDictionary<string, PullCache.PullRecord> pulls,
        DateTimeOffset now)
    {
        var rows = new List<ProjectRow>(projects.Count);

        foreach (var p in projects)
        {
            // A project the pull can't address is worse than absent: it offers
            // the user a row that cannot load.
            if (string.IsNullOrWhiteSpace(p.Id)) continue;

            pulls.TryGetValue(p.Id!, out var pulled);

            var parts = new List<string>();
            if (p.Touched is not null)
                parts.Add("Edited " + RelativeTime.Ago(p.Touched, now));
            if (pulled?.PulledAt is not null)
                parts.Add("pulled here " + RelativeTime.Ago(pulled.PulledAt, now));
            parts.Add(p.Id!);

            rows.Add(new ProjectRow
            {
                ProjectId = p.Id!,
                Name = p.DisplayName,
                Emoji = string.IsNullOrWhiteSpace(p.Emoji) ? ProjectRow.DefaultEmoji : p.Emoji!,
                Subtitle = string.Join("  ·  ", parts),
                SearchKey = (p.DisplayName + " " + p.Id).ToLowerInvariant(),
            });
        }

        // The server's newest-first order — every row is equally pullable.
        return rows;
    }

    /// <summary>What the dialog calls: this environment's pull history, now.</summary>
    public static List<ProjectRow> Build(IReadOnlyList<BimyProject> projects, BimyEnvironment env)
        => Build(projects, PullCache.GetAll(env), DateTimeOffset.Now);
}
