#if BIMY_SELFTEST
using System.Diagnostics;
using System.IO;
using System.Text;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using BimyRevit.Models;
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
            var converted = RevitIfcImporter.ConvertToRevit(app, ifc, rvt);
            File.WriteAllText(report,
                "PASS\n"
                + $"elapsed: {clock.Elapsed.TotalSeconds:0}s\n"
                + $"rvt bytes: {new FileInfo(rvt).Length}\n"
                + "counts: " + string.Join(", ", converted.Counts.Select(kv => $"{kv.Value} {kv.Key}")) + "\n\n"
                + (converted.Detail ?? "(no failures raised)") + "\n");
            Log.Info($"SELF-TEST PASS in {clock.Elapsed.TotalSeconds:0}s.");
        }
        catch (Exception ex)
        {
            Log.Error("SELF-TEST FAIL.", ex);
            File.WriteAllText(report, $"FAIL\nelapsed: {clock.Elapsed.TotalSeconds:0}s\n{ex}\n");
        }

        Leave();
    }

    // Nothing is open and nothing is unsaved: leave without the shutdown
    // prompts an unattended run has nobody to answer.
    private static void Leave() => Process.GetCurrentProcess().Kill();
}
#endif
