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
            var converted = RevitIfcImporter.ConvertToRevit(app, ifc, rvt, facts, doc =>
            {
                DescribeClasses(doc, classes); DescribeGuids(doc, facts, classes);
                try { DumpElements(doc, rvt + ".elements.tsv"); }
                catch (Exception ex) { classes.AppendLine($"\n== element dump failed: {ex.Message}"); }
                try { DescribeLooks(doc, classes); }
                catch (Exception ex) { classes.AppendLine($"\n== looks failed: {ex.Message}"); }
                try { Pictures(doc, rvt, classes); }
                catch (Exception ex) { classes.AppendLine($"\n== pictures failed: {ex.Message}"); }
            });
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

    /// <summary>
    /// One line per model element — IfcGUID, category, class, family/type, the
    /// materials its geometry wears, its bounding box — for joining with the
    /// IFC file outside Revit.
    /// </summary>
    private static void DumpElements(Document doc, string path)
    {
        var sb = new StringBuilder("guid\tcategory\tclass\tfamily\ttype\tmaterials\tbbox_m\tid\n");
        foreach (var e in new FilteredElementCollector(doc).WhereElementIsNotElementType())
        {
            if (e.Category is null || e.Category.CategoryType != CategoryType.Model) continue;
            var guid = e.get_Parameter(BuiltInParameter.IFC_GUID)?.AsString() ?? "";
            string mats;
            try { mats = string.Join("|", e.GetMaterialIds(false).Select(id => (doc.GetElement(id) as Material)?.Name ?? "?")); }
            catch { mats = "!"; }
            // A room's "family" column: its number and name, to check against the IfcSpace.
            var fam = e is FamilyInstance fi ? fi.Symbol?.Family?.Name ?? ""
                : e is SpatialElement ? $"{e.get_Parameter(BuiltInParameter.ROOM_NUMBER)?.AsString()}|{e.get_Parameter(BuiltInParameter.ROOM_NAME)?.AsString()}"
                : "";
            var type = doc.GetElement(e.GetTypeId())?.Name ?? "";
            var b = e.get_BoundingBox(null);
            var bb = b is null ? "" : $"{b.Min.X * .3048:0.##},{b.Min.Y * .3048:0.##},{b.Min.Z * .3048:0.##},{b.Max.X * .3048:0.##},{b.Max.Y * .3048:0.##},{b.Max.Z * .3048:0.##}";
            sb.Append(guid).Append('\t').Append(e.Category.Name).Append('\t').Append(e.GetType().Name).Append('\t')
              .Append(fam.Replace('\t', ' ')).Append('\t').Append(type.Replace('\t', ' ')).Append('\t').Append(mats).Append('\t').Append(bb).Append('\t').Append(e.Id).Append('\n');
        }
        File.WriteAllText(path, sb.ToString());
    }

    /// <summary>
    /// What the model will look like, in words: the materials each category
    /// ended up wearing (and their shading colours), and the biggest elements —
    /// a stray line far away is what makes "zoom to fit" show a dot.
    /// </summary>
    private static void DescribeLooks(Document doc, StringBuilder sb)
    {
        string Rgb(Material? m) => m is null ? "?" : m.Color.IsValid ? $"rgb({m.Color.Red},{m.Color.Green},{m.Color.Blue})" : "rgb(invalid)";
        var els = new FilteredElementCollector(doc).WhereElementIsNotElementType()
            .Where(e => e is not View && e.Category is not null && e.Category.CategoryType == CategoryType.Model
                        && e.Category.BuiltInCategory != BuiltInCategory.OST_Materials)
            .ToList();
        sb.AppendLine("\n== looks: materials by category");
        foreach (var g in els.GroupBy(e => e.Category!.Name).OrderBy(g => g.Key))
        {
            var seen = new Dictionary<string, int>();
            foreach (var e in g)
            {
                string key;
                try
                {
                    var ids = e.GetMaterialIds(false);
                    key = ids.Count == 0 ? "(no material)"
                        : string.Join(" + ", ids.Select(id => doc.GetElement(id) as Material).Where(m => m is not null).Take(3).Select(m => $"{m!.Name} {Rgb(m)}"));
                }
                catch { key = "(unreadable)"; }
                seen[key] = seen.GetValueOrDefault(key) + 1;
            }
            var style = g.First().Category!.Material;
            sb.AppendLine($"  {g.Key} — category material: {(style is null ? "none" : style.Name + " " + Rgb(style))}");
            foreach (var kv in seen.OrderByDescending(k => k.Value).Take(4))
                sb.AppendLine($"      {kv.Value,5} × {kv.Key}");
        }
        sb.AppendLine("\n== looks: largest elements (bounding-box diagonal, m)");
        var sized = els.Select(e => (E: e, B: e.get_BoundingBox(null))).Where(x => x.B is not null)
            .Select(x => (x.E, x.B, D: x.B!.Max.DistanceTo(x.B.Min) * 0.3048)).OrderByDescending(x => x.D).ToList();
        foreach (var x in sized.Take(8))
            sb.AppendLine($"  {x.D,9:0.0}  {x.E.Category!.Name} / {x.E.GetType().Name} “{x.E.Name}” id {x.E.Id} min({x.B!.Min.X * 0.3048:0},{x.B.Min.Y * 0.3048:0},{x.B.Min.Z * 0.3048:0})");
        if (sized.Count > 2) sb.AppendLine($"  median diagonal: {sized[sized.Count / 2].D:0.0}");
    }

    /// <summary>
    /// Two shaded isometric pictures of what Revit made (from the south-east and
    /// the north-west), written next to the .rvt — the counts say what arrived,
    /// these say whether it looks like the building.
    /// </summary>
    private static void Pictures(Document doc, string rvt, StringBuilder sb)
    {
        var vft = new FilteredElementCollector(doc).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
            .First(v => v.ViewFamily == ViewFamily.ThreeDimensional);
        var box = new FilteredElementCollector(doc).WhereElementIsNotElementType()
            .Where(e => e is FamilyInstance or HostObject or DirectShape && e.Category is { CategoryType: CategoryType.Model })
            .Select(e => e.get_BoundingBox(null)).Where(b => b is not null).ToList();
        if (box.Count == 0) { sb.AppendLine("\n== pictures: nothing to draw"); return; }
        var min = new XYZ(box.Min(b => b!.Min.X), box.Min(b => b!.Min.Y), box.Min(b => b!.Min.Z));
        var max = new XYZ(box.Max(b => b!.Max.X), box.Max(b => b!.Max.Y), box.Max(b => b!.Max.Z));
        var center = (min + max) / 2;
        var views = new List<(View3D View, string Name)>();
        using (var t = new Transaction(doc, "self-test pictures"))
        {
            t.Start();
            foreach (var (name, fwd) in new[] { ("se", new XYZ(-1, 1, -0.8)), ("nw", new XYZ(1, -1, -0.8)) })
            {
                var v = View3D.CreateIsometric(doc, vft.Id);
                v.Name = "selftest " + name;
                var f = fwd.Normalize();
                var up = (XYZ.BasisZ - f * f.DotProduct(XYZ.BasisZ)).Normalize();
                v.SetOrientation(new ViewOrientation3D(center - f * 500, up, f));
                v.DisplayStyle = DisplayStyle.ShadingWithEdges;
                v.DetailLevel = ViewDetailLevel.Fine;
                foreach (Category c in doc.Settings.Categories)
                {
                    var hide = c.Name.Contains("Opening", StringComparison.OrdinalIgnoreCase)
                               || c.BuiltInCategory is BuiltInCategory.OST_Levels or BuiltInCategory.OST_Grids or BuiltInCategory.OST_Lines
                                   or BuiltInCategory.OST_RoomSeparationLines;
                    if (hide && v.CanCategoryBeHidden(c.Id)) v.SetCategoryHidden(c.Id, true);
                }
                views.Add((v, name));
            }
            t.Commit();
        }
        var dir = Path.GetDirectoryName(rvt)!;
        var stem = Path.GetFileNameWithoutExtension(rvt);
        foreach (var (v, name) in views)
        {
            var options = new ImageExportOptions
            {
                ExportRange = ExportRange.SetOfViews,
                FilePath = Path.Combine(dir, $"{stem}.{name}"),
                HLRandWFViewsFileType = ImageFileType.PNG,
                ShadowViewsFileType = ImageFileType.PNG,
                ImageResolution = ImageResolution.DPI_150,
                ZoomType = ZoomFitType.FitToPage,
                PixelSize = 1400,
            };
            options.SetViewsAndSheets(new List<ElementId> { v.Id });
            doc.ExportImage(options);
        }
        sb.AppendLine($"\n== pictures: {views.Count} written to {dir}");
    }

    // Nothing is open and nothing is unsaved: leave without the shutdown
    // prompts an unattended run has nobody to answer.
    private static void Leave() => Process.GetCurrentProcess().Kill();
}
#endif
