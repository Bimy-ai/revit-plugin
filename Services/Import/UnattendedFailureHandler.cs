using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;

namespace BimyRevit.Services.Import;

/// <summary>
/// Answers Revit's failure processing on the user's behalf for the length of
/// one IFC import, so the import can never stop on a modal dialog.
///
/// Why this exists: a converted scan routinely ends Revit's own importer with a
/// few real ERRORS among hundreds of warnings ("Can't keep elements joined",
/// "Line is too short"). Revit's answer is a modal "N errors must be addressed
/// in order to continue" dialog — raised after minutes of conversion, with
/// nothing on screen saying the work is already done and merely waiting. Left
/// alone it waits forever; its Cancel button rolls the whole import back.
///
/// The policy, in order, per failure:
///   • warnings are dismissed — they don't block the commit and the user can
///     review the same conditions later under Manage → Review Warnings;
///   • errors take Revit's own resolution, preferring the non-destructive ones
///     (unjoin, unlock, skip) over the default when both are offered;
///   • an error that survives its resolution loses just its failing elements;
///   • an error with no way out rolls the transaction back AT ONCE, so the
///     caller can retry with gentler options instead of the user discovering a
///     stuck dialog hours later.
///
/// The handler is subscribed to the application-wide FailuresProcessing event
/// (OpenIFCDocument commits its own transactions, out of reach of a
/// per-transaction IFailuresPreprocessor) and MUST be unsubscribed when the
/// import ends: left registered it would silently eat the warnings of the
/// user's own later edits.
/// </summary>
internal sealed class UnattendedFailureHandler
{
    // A resolution that "succeeds" but leaves the same failure posted again
    // would otherwise loop forever: ProceedWithCommit restarts failure
    // processing from the top every time.
    private const int ResolveAttempts = 2;
    private const int DeleteAttempts = 2;
    private const int MaxErrorRounds = 100;

    /// <summary>Resolutions that keep the element, tried before Revit's default.</summary>
    private static readonly FailureResolutionType[] GentleResolutions =
    {
        FailureResolutionType.DetachElements,
        FailureResolutionType.UnlockConstraints,
        FailureResolutionType.SkipElements,
    };

    private readonly Dictionary<string, int> _attempts = new();
    private readonly Dictionary<string, int> _warnings = new();
    private readonly Dictionary<(string Description, string Action), int> _errors = new();
    private int _errorRounds;

    public int WarningsDismissed { get; private set; }

    /// <summary>Distinct errors Revit raised (each counted once, however many rounds it took).</summary>
    public int ErrorsSeen { get; private set; }

    /// <summary>Set when an error could not be handled and the transaction was rolled back.</summary>
    public string? RollbackReason { get; private set; }

    public void OnFailuresProcessing(object? sender, FailuresProcessingEventArgs e)
    {
        try
        {
            Handle(e);
        }
        catch (Exception ex)
        {
            // Never let an exception escape into Revit's failure pipeline, and
            // never fall through to the dialog: failing fast is the whole point.
            Log.Warn($"[ifc import] failure handling threw ({ex.Message}) — rolling the transaction back.");
            RollBack(e, null, $"failure handling threw: {ex.Message}");
        }
    }

    private void Handle(FailuresProcessingEventArgs e)
    {
        var fa = e.GetFailuresAccessor();
        var acted = false;

        foreach (var msg in fa.GetFailureMessages())
        {
            var severity = msg.GetSeverity();
            var text = Describe(msg);

            if (severity == FailureSeverity.Warning)
            {
                fa.DeleteWarning(msg);
                WarningsDismissed++;
                Bump(_warnings, text);
                continue;
            }
            if (severity == FailureSeverity.None) continue;
            if (severity == FailureSeverity.DocumentCorruption)
            {
                RollBack(e, fa, text);
                return;
            }

            var key = Key(msg);
            var attempt = _attempts[key] = _attempts.GetValueOrDefault(key) + 1;
            if (attempt == 1) ErrorsSeen++;

            if (attempt <= ResolveAttempts && TryResolve(fa, msg, out var how))
            {
                if (attempt == 1) Bump(_errors, (text, how));
                acted = true;
                continue;
            }
            if (attempt <= ResolveAttempts + DeleteAttempts && TryDelete(fa, msg))
            {
                Bump(_errors, (text, "removed the failing element(s)"));
                acted = true;
                continue;
            }

            RollBack(e, fa, text);
            return;
        }

        if (acted && ++_errorRounds > MaxErrorRounds)
        {
            RollBack(e, fa, $"Revit kept raising new errors after {MaxErrorRounds} rounds of fixes");
            return;
        }

        // ProceedWithCommit re-runs regeneration and failure processing with the
        // fixes applied; Continue lets a now error-free transaction commit.
        e.SetProcessingResult(acted
            ? FailureProcessingResult.ProceedWithCommit
            : FailureProcessingResult.Continue);
    }

    private static bool TryResolve(FailuresAccessor fa, FailureMessageAccessor msg, out string how)
    {
        how = "";
        try
        {
            if (!msg.HasResolutions()) return false;

            foreach (var gentle in GentleResolutions)
            {
                if (msg.HasResolutionOfType(gentle) && fa.IsFailureResolutionPermitted(msg, gentle))
                {
                    msg.SetCurrentResolutionType(gentle);
                    break;
                }
            }

            if (!fa.IsFailureResolutionPermitted(msg)) return false;
            how = HowResolved(msg);
            fa.ResolveFailure(msg);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"[ifc import] could not resolve “{Describe(msg)}”: {ex.Message}");
            return false;
        }
    }

    private static bool TryDelete(FailuresAccessor fa, FailureMessageAccessor msg)
    {
        try
        {
            var ids = msg.GetFailingElementIds().ToList();
            if (ids.Count == 0 || !fa.IsElementsDeletionPermitted(ids)) return false;
            fa.DeleteElements(ids);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"[ifc import] could not remove the elements behind “{Describe(msg)}”: {ex.Message}");
            return false;
        }
    }

    private void RollBack(FailuresProcessingEventArgs e, FailuresAccessor? fa, string reason)
    {
        RollbackReason = reason;
        try
        {
            if (fa is not null)
            {
                // Without this Revit still shows the errors of the rolled-back
                // transaction in a dialog — the very thing being avoided.
                var options = fa.GetFailureHandlingOptions();
                options.SetClearAfterRollback(true);
                fa.SetFailureHandlingOptions(options);
            }
        }
        catch { /* best effort — the rollback below is what matters */ }

        e.SetProcessingResult(FailureProcessingResult.ProceedWithRollBack);
    }

    // ── Reporting ───────────────────────────────────────────────────────────

    /// <summary>One line for the log.</summary>
    public string LogSummary()
    {
        if (ErrorsSeen == 0 && WarningsDismissed == 0) return "Revit raised no warnings or errors.";
        var parts = new List<string> { $"{WarningsDismissed} warning(s) dismissed", $"{ErrorsSeen} error(s) handled" };
        parts.AddRange(_errors
            .OrderByDescending(kv => kv.Value)
            .Select(kv => $"{kv.Value}× “{kv.Key.Description}” → {kv.Key.Action}"));
        if (RollbackReason is not null) parts.Add($"ROLLED BACK on “{RollbackReason}”");
        return string.Join("; ", parts) + ".";
    }

    /// <summary>
    /// What the user is told afterwards, or null when there is nothing to tell.
    /// Errors are spelled out (something in the model changed because of them);
    /// warnings are summarised by kind, most frequent first.
    /// </summary>
    public string? UserSummary()
    {
        if (ErrorsSeen == 0 && WarningsDismissed == 0) return null;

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
                .Take(8)
                .Select(kv => $"    {kv.Value} × {kv.Key}"));
            if (_warnings.Count > 8) lines.Add($"    … and {_warnings.Count - 8} more kind(s)");
        }
        return string.Join("\n", lines);
    }

    // ── Helpers ─────────────────────────────────────────────────────────────

    private static string Describe(FailureMessageAccessor msg)
    {
        try
        {
            var text = msg.GetDescriptionText()?.Trim();
            return string.IsNullOrEmpty(text) ? "(unnamed failure)" : text;
        }
        catch
        {
            return "(unnamed failure)";
        }
    }

    private static string HowResolved(FailureMessageAccessor msg)
    {
        try
        {
            return msg.GetCurrentResolutionType() switch
            {
                FailureResolutionType.DetachElements => "unjoined the elements",
                FailureResolutionType.UnlockConstraints => "unlocked the constraint",
                FailureResolutionType.SkipElements => "skipped the element(s)",
                FailureResolutionType.DeleteElements => "removed the failing element(s)",
                _ => "applied Revit's fix",
            };
        }
        catch
        {
            return "applied Revit's fix";
        }
    }

    /// <summary>Identity of one failure across processing rounds: its definition plus the elements it names.</summary>
    private static string Key(FailureMessageAccessor msg)
    {
        var ids = msg.GetFailingElementIds().Select(id => id.Value).OrderBy(v => v);
        return msg.GetFailureDefinitionId().Guid + ":" + string.Join(",", ids);
    }

    private static void Bump<TKey>(Dictionary<TKey, int> tally, TKey key) where TKey : notnull =>
        tally[key] = tally.GetValueOrDefault(key) + 1;
}
