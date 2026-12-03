#if BIMY_SELFTEST
using System.Diagnostics;
using System.IO;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB.Events;

namespace BimyRevit.Services;

/// <summary>
/// Developer-only, and compiled OUT of every shipped build: this file exists
/// only when the project is built with <c>-p:SelfTest=true</c>.
///
/// The IFC fallback can only be exercised inside a running Revit, and the
/// failures that matter (a real model that ends in Revit's error dialog) take
/// minutes to reach by hand — through sign-in, the picker and a save prompt.
/// This runs just the conversion, unattended, on a file already on disk:
///
///   $env:BIMY_SELFTEST_IFC = 'C:\path\model.ifc'
///   $env:BIMY_SELFTEST_RVT = 'C:\path\out.rvt'
///   &amp; 'C:\Program Files\Autodesk\Revit 2027\Revit.exe'
///
/// Revit starts, converts, writes <c>out.rvt.selftest.txt</c> (first line PASS
/// or FAIL) and exits. With the variables unset a self-test build behaves like
/// a normal one.
/// </summary>
internal static class SelfTest
{
    public static void Arm(Autodesk.Revit.UI.UIControlledApplication application)
    {
        var ifc = Environment.GetEnvironmentVariable("BIMY_SELFTEST_IFC");
        var rvt = Environment.GetEnvironmentVariable("BIMY_SELFTEST_RVT");
        if (string.IsNullOrWhiteSpace(ifc) || string.IsNullOrWhiteSpace(rvt)) return;

        Log.Info($"SELF-TEST armed: {ifc} → {rvt}");
        application.ControlledApplication.ApplicationInitialized += (sender, _) => Run((Application)sender!, ifc, rvt);
    }

    private static void Run(Application app, string ifc, string rvt)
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

        // Nothing is open and nothing is unsaved: leave without the shutdown
        // prompts an unattended run has nobody to answer.
        Process.GetCurrentProcess().Kill();
    }
}
#endif
