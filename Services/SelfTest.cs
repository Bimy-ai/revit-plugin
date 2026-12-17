#if BIMY_SELFTEST
using System.Diagnostics;
using System.IO;
using System.Text;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using BimyRevit.Models;
using BimyRevit.Services.Ifc;
using BimyRevit.Services.Import;

namespace BimyRevit.Services;

/// <summary>
/// Developer-only, and compiled OUT of every shipped build: this file exists
/// only when the project is built with <c>-p:SelfTest=true</c>.
///
/// Neither pull can be exercised outside Revit, and the failures that matter —
/// a door hosted by nothing, a payload that converts into an error dialog —
/// take minutes to reach by hand through sign-in, the picker and a save prompt.
/// This runs just the conversion, unattended, on a file already on disk, and
/// writes down what Revit actually produced rather than what the code intended.
///
///   # the native build, from a payload saved with the API's own response
///   $env:BIMY_SELFTEST_MODEL = 'C:\path\payload.json'
///   $env:BIMY_SELFTEST_RVT   = 'C:\path\out.rvt'
///   &amp; 'C:\Program Files\Autodesk\Revit 2026\Revit.exe'
///
///   # the IFC fallback
///   $env:BIMY_SELFTEST_IFC = 'C:\path\model.ifc'
///   $env:BIMY_SELFTEST_RVT = 'C:\path\out.rvt'
///
/// Revit starts, converts, writes <c>out.rvt.selftest.txt</c> (first line PASS
/// or FAIL) and exits. With the variables unset a self-test build behaves like
/// a normal one.
/// </summary>
internal static class SelfTest
{
    public static void Arm(Autodesk.Revit.UI.UIControlledApplication application)
    {
        var ifc = Variable("BIMY_SELFTEST_IFC");
        var payload = Variable("BIMY_SELFTEST_MODEL");
        var rvt = Variable("BIMY_SELFTEST_RVT");
        if (rvt is null || (ifc is null && payload is null)) return;
        // A failed earlier run must not read as this run's result.
        try { File.Delete(rvt + ".selftest.txt"); } catch { /* best effort */ }

        Log.Info($"SELF-TEST armed: {payload ?? ifc} → {rvt}");
        application.ControlledApplication.ApplicationInitialized += (sender, _) =>
        {
            var app = (Application)sender!;
            if (payload is not null) RunNative(app, payload, rvt);
            else RunIfc(app, ifc!, rvt);
        };
    }

    private static string? Variable(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }

    // ── The native build ────────────────────────────────────────────────────

    private static void RunNative(Application app, string payloadPath, string rvt)
    {
        var report = rvt + ".selftest.txt";
        var clock = Stopwatch.StartNew();
        try
        {
            var model = RevitModel.Parse(File.ReadAllText(payloadPath))
                        ?? throw new InvalidOperationException("The payload parsed to nothing.");
            // Parse a second copy: Build centres the plan in place, and the
            // checks need the coordinates the server actually sent.
            var asSent = RevitModel.Parse(File.ReadAllText(payloadPath))!;

            var built = NativeModelBuilder.Build(app, model, "selftest");
            var checks = NativeChecks.Run(built, model, asSent);

            Directory.CreateDirectory(Path.GetDirectoryName(rvt)!);
            built.Document.SaveAs(rvt, new SaveAsOptions { OverwriteExistingFile = true });
            try { built.Document.Close(false); } catch { /* saved already */ }

            File.WriteAllText(report,
                (checks.Failed == 0 ? "PASS\n" : $"FAIL ({checks.Failed} check(s))\n")
                + $"elapsed: {clock.Elapsed.TotalSeconds:0}s\n"
                + $"payload: {payloadPath}\n"
                + $"rvt: {rvt} ({new FileInfo(rvt).Length:N0} bytes)\n\n"
                + checks.Text);
            Log.Info($"SELF-TEST native {(checks.Failed == 0 ? "PASS" : "FAIL")} in {clock.Elapsed.TotalSeconds:0}s.");
        }
        catch (Exception ex)
        {
            Log.Error("SELF-TEST FAIL.", ex);
            File.WriteAllText(report, $"FAIL\nelapsed: {clock.Elapsed.TotalSeconds:0}s\n{ex}\n");
        }

        Leave();
    }

    // ── The IFC fallback ────────────────────────────────────────────────────

    private static void RunIfc(Application app, string ifc, string rvt)
    {
        var report = rvt + ".selftest.txt";
        var clock = Stopwatch.StartNew();
        try
        {
            var facts = IfcInspector.Inspect(ifc);
            if (facts.Blocker is { } blocker) throw new InvalidOperationException("Inspection refused the file: " + blocker);

            var classes = new StringBuilder();
            var converted = RevitIfcImporter.ConvertToRevit(app, ifc, rvt, facts, doc => { DescribeClasses(doc, classes); DescribeGuids(doc, facts, classes); });
            var audit = new IfcImportReport(facts, converted.Arrival);
            File.WriteAllText(report,
                "PASS\n"
                + $"elapsed: {clock.Elapsed.TotalSeconds:0}s\n"
                + $"rvt bytes: {new FileInfo(rvt).Length}\n"
                + "counts: " + string.Join(", ", converted.Counts.Select(kv => $"{kv.Value} {kv.Key}")) + "\n\n"
                + audit.Full(converted.Detail) + "\n\n"
                + "== what Revit made (category / class)\n" + classes + "\n");
            Log.Info($"SELF-TEST PASS in {clock.Elapsed.TotalSeconds:0}s.");
        }
        catch (Exception ex)
        {
            Log.Error("SELF-TEST FAIL.", ex);
            File.WriteAllText(report, $"FAIL\nelapsed: {clock.Elapsed.TotalSeconds:0}s\n{ex}\n");
        }

        Leave();
    }

    /// <summary>
    /// Every model element by Revit category and API class — the plain answer
    /// to "is that a Wall, or a DirectShape in the Walls category?".
    /// </summary>
    private static void DescribeClasses(Document doc, StringBuilder sb)
    {
        var groups = new FilteredElementCollector(doc)
            .WhereElementIsNotElementType()
            .Where(e => e.Category is not null && e.Category.CategoryType == CategoryType.Model)
            .GroupBy(e => (Category: e.Category.Name, Class: e.GetType().Name))
            .OrderBy(g => g.Key.Category).ThenBy(g => g.Key.Class);
        foreach (var g in groups)
        {
            var withGuid = g.Count(e => !string.IsNullOrEmpty(e.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString()));
            sb.AppendLine($"  {g.Key.Category,-28} {g.Key.Class,-18} {g.Count(),6}   ({withGuid} with IfcGUID)");
        }
        var hosted = new FilteredElementCollector(doc).OfClass(typeof(FamilyInstance)).Cast<FamilyInstance>()
            .Where(i => i.Category is not null && (i.Category.BuiltInCategory is BuiltInCategory.OST_Doors or BuiltInCategory.OST_Windows))
            .ToList();
        sb.AppendLine($"  doors/windows as family instances: {hosted.Count}, hosted by a wall: {hosted.Count(i => i.Host is Wall)}");
        var sample = new FilteredElementCollector(doc).WhereElementIsNotElementType()
            .FirstOrDefault(e => e.Category?.BuiltInCategory == BuiltInCategory.OST_Walls);
        if (sample is not null)
        {
            sb.AppendLine($"  sample wall parameters ({sample.GetType().Name}):");
            foreach (Parameter p in sample.Parameters)
            {
                var name = p.Definition?.Name ?? "";
                if (name.StartsWith("Ifc", StringComparison.OrdinalIgnoreCase) || name.Contains("Pset", StringComparison.OrdinalIgnoreCase)
                    || name.Contains('.') || name.Contains("Material", StringComparison.OrdinalIgnoreCase))
                    sb.AppendLine($"    {name} = {p.AsValueString() ?? p.AsString()}");
            }
        }
    }

    /// <summary>
    /// How Revit's IfcGUID values relate to the file's GlobalIds — the audit
    /// rests on that relation, so the self-test states it instead of assuming.
    /// </summary>
    private static void DescribeGuids(Document doc, IfcFileFacts facts, StringBuilder sb)
    {
        var declared = facts.Elements.Concat(facts.Spaces).Select(e => e.GlobalId).ToHashSet(StringComparer.Ordinal);
        var model = new FilteredElementCollector(doc).WhereElementIsNotElementType()
            .Where(e => e.Category is not null && e.Category.CategoryType == CategoryType.Model
                        && e.Category.BuiltInCategory != BuiltInCategory.OST_Materials)
            .Select(e => (Element: e, Guid: e.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString() ?? ""))
            .Where(x => x.Guid.Length > 0)
            .ToList();
        var distinct = model.Select(x => x.Guid).Distinct().Count();
        var strangers = model.Where(x => !declared.Contains(x.Guid)).ToList();
        sb.AppendLine($"\n== GlobalIds\n  model elements with IfcGUID: {model.Count}, distinct: {distinct}, not among the file's elements: {strangers.Count}");
        var physical = strangers.Where(x => x.Element is FamilyInstance or HostObject or DirectShape).ToList();
        sb.AppendLine($"  of those, physical elements (copies that lost their GlobalId): {physical.Count}");
        foreach (var x in physical.Take(3).Concat(model.Where(m => declared.Contains(m.Guid) && m.Element is Floor).Take(1)))
        {
            sb.AppendLine($"    {(declared.Contains(x.Guid) ? "MATCHED " : "STRANGER")} {x.Guid}  {x.Element.Category?.Name} / {x.Element.GetType().Name} “{x.Element.Name}”");
            foreach (Parameter p in x.Element.Parameters)
            {
                var name = p.Definition?.Name ?? "";
                if (name.StartsWith("Ifc", StringComparison.OrdinalIgnoreCase) || name.Contains('.') || name is "Mark" or "Comments")
                    sb.AppendLine($"        {name} = {p.AsValueString() ?? p.AsString()}  (hasValue {p.HasValue})");
            }
        }
    }

    // Nothing is open and nothing is unsaved: leave without the shutdown
    // prompts an unattended run has nobody to answer.
    private static void Leave() => Process.GetCurrentProcess().Kill();
}
#endif
