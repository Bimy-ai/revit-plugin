namespace BimyRevit.Services.Import;

/// <summary>What to try next for one failure Revit keeps raising.</summary>
internal enum FailureStep
{
    /// <summary>Take Revit's own resolution if it offers one, else drop the failing elements.</summary>
    ResolveThenDelete,
    /// <summary>Resolution has been tried and didn't stick — drop the elements.</summary>
    DeleteOnly,
    /// <summary>Out of moves: roll the transaction back rather than wait on a dialog.</summary>
    GiveUp,
}

/// <summary>
/// The bookkeeping and escalation rules behind
/// <see cref="UnattendedFailureHandler"/>, with no Revit type in sight so that
/// the part that can loop forever — or give up too early — is testable.
///
/// Revit restarts failure processing from the top after every fix, so the same
/// failure comes back round again and again; what keeps that terminating is
/// counting attempts per failure and escalating: resolve, then delete, then
/// roll back. The tallies exist because the user is owed a sentence about what
/// Revit changed in their model without asking.
/// </summary>
internal sealed class FailurePolicy
{
    /// <summary>Rounds in which Revit's own resolution is offered the failure.</summary>
    public const int ResolveAttempts = 2;
    /// <summary>Further rounds in which the failing elements are dropped instead.</summary>
    public const int DeleteAttempts = 2;
    /// <summary>A fix that produces a new error, forever, has to stop somewhere.</summary>
    public const int MaxErrorRounds = 100;
    /// <summary>Warning kinds spelled out in the user-facing summary.</summary>
    public const int MaxWarningKinds = 8;

    private readonly Dictionary<string, int> _attempts = new(StringComparer.Ordinal);
    private readonly HashSet<string> _tallied = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _warnings = new(StringComparer.Ordinal);
    private readonly Dictionary<(string Description, string Action), int> _errors = new();
    private int _rounds;

    public int WarningsDismissed { get; private set; }

    /// <summary>Distinct errors Revit raised, each counted once however many rounds it took.</summary>
    public int ErrorsSeen { get; private set; }

    /// <summary>
    /// Records one more encounter with the failure identified by
    /// <paramref name="key"/> and says what to try for it now.
    /// </summary>
    public FailureStep Next(string key)
    {
        var attempt = _attempts[key] = _attempts.GetValueOrDefault(key) + 1;
        if (attempt == 1) ErrorsSeen++;
        if (attempt <= ResolveAttempts) return FailureStep.ResolveThenDelete;
        if (attempt <= ResolveAttempts + DeleteAttempts) return FailureStep.DeleteOnly;
        return FailureStep.GiveUp;
    }

    /// <summary>How many times this failure has been seen (0 before the first).</summary>
    public int AttemptsOn(string key) => _attempts.GetValueOrDefault(key);

    public void NoteWarning(string description)
    {
        WarningsDismissed++;
        Bump(_warnings, description);
    }

    /// <summary>
    /// One line per failure in the summary, whichever round finally dealt with
    /// it — tallying per attempt would both double-count a failure fixed twice
    /// and omit one that only yielded on the second try.
    /// </summary>
    public void NoteHandled(string key, string description, string how)
    {
        if (!_tallied.Add(key)) return;
        Bump(_errors, (description, how));
    }

    /// <summary>True once Revit has been given more rounds of fixes than any real model needs.</summary>
    public bool ExhaustedRounds() => ++_rounds > MaxErrorRounds;

    /// <summary>One line for the log.</summary>
    public string LogSummary(string? rollbackReason)
    {
        if (ErrorsSeen == 0 && WarningsDismissed == 0) return "Revit raised no warnings or errors.";
        var parts = new List<string> { $"{WarningsDismissed} warning(s) dismissed", $"{ErrorsSeen} error(s) handled" };
        parts.AddRange(_errors
            .OrderByDescending(kv => kv.Value)
            .Select(kv => $"{kv.Value}× “{kv.Key.Description}” → {kv.Key.Action}"));
        if (rollbackReason is not null) parts.Add($"ROLLED BACK on “{rollbackReason}”");
        return string.Join("; ", parts) + ".";
    }

    /// <summary>
    /// What the user is told afterwards, or null when there is nothing to tell.
    /// Errors are spelled out (something in the model changed because of them);
    /// warnings are summarised by kind, most frequent first.
    /// </summary>
    public string? UserSummary()
    {
        if (_errors.Count == 0 && _warnings.Count == 0) return null;

        var lines = new List<string>();
        if (_errors.Count > 0)
        {
            lines.Add("Revit could not build some elements exactly as modelled and fixed them automatically:");
            lines.AddRange(_errors
                .OrderByDescending(kv => kv.Value)
                .Select(kv => $"    {kv.Value} × {kv.Key.Description} — {kv.Key.Action}"));
        }
        if (_warnings.Count > 0)
        {
            if (lines.Count > 0) lines.Add("");
            lines.Add($"{WarningsDismissed} warning(s) were dismissed (see Manage → Review Warnings):");
            lines.AddRange(_warnings
                .OrderByDescending(kv => kv.Value)
                .Take(MaxWarningKinds)
                .Select(kv => $"    {kv.Value} × {kv.Key}"));
            if (_warnings.Count > MaxWarningKinds)
                lines.Add($"    … and {_warnings.Count - MaxWarningKinds} more kind(s)");
        }
        return string.Join("\n", lines);
    }

    private static void Bump<TKey>(Dictionary<TKey, int> tally, TKey key) where TKey : notnull =>
        tally[key] = tally.GetValueOrDefault(key) + 1;
}
