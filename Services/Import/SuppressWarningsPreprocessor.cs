using Autodesk.Revit.DB;

namespace BimyRevit.Services.Import;

/// <summary>
/// Silently deletes non-blocking warnings during a build transaction so Revit
/// does not pop a modal dialog on the user while bulk-creating elements
/// (duplicate marks, slightly-off-axis lines, rooms not enclosed, …).
///
/// Silent for the user, not for the log: a warning such as "can't cut instance
/// out of its host" means the model is wrong, and deleting it unseen is how
/// windows ended up standing in solid walls with nothing anywhere saying so.
/// </summary>
internal sealed class SuppressWarningsPreprocessor : IFailuresPreprocessor
{
    public FailureProcessingResult PreprocessFailures(FailuresAccessor a)
    {
        var dropped = new Dictionary<string, int>();
        foreach (var msg in a.GetFailureMessages())
        {
            if (msg.GetSeverity() != FailureSeverity.Warning) continue;
            var text = msg.GetDescriptionText() ?? "(no description)";
            dropped[text] = dropped.TryGetValue(text, out var n) ? n + 1 : 1;
            a.DeleteWarning(msg);
        }
        foreach (var kv in dropped)
            Log.Info($"Revit warned{(kv.Value > 1 ? $" {kv.Value}×" : "")}: {kv.Key}");
        return FailureProcessingResult.Continue;
    }
}
