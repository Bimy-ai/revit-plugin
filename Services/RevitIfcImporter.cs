using System.Diagnostics;
using System.IO;
using System.Net;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.IFC;
using Autodesk.Revit.UI;
using BimyRevit.Models;
using BimyRevit.Services.Ifc;
using BimyRevit.Services.Import;
using BimyRevit.UI;

namespace BimyRevit.Services;

/// <summary>Why a pull is going through the IFC route — for the log, and the summary's wording.</summary>
internal enum IfcPullReason
{
    /// <summary>The project's model is an imported IFC: this IS its route into Revit.</summary>
    ImportedModel,
    /// <summary>The deployment predates the native payload route.</summary>
    OlderApi,
    /// <summary>The native payload arrived and could not be read.</summary>
    UnreadablePayload,
    /// <summary>The native build failed and the user chose IFC instead.</summary>
    NativeBuildFailed,
}

/// <summary>
/// The IFC pull: the route into Revit for every project whose model is an
/// IMPORTED IFC, and the fallback for the rest (an older API without the native
/// payload, a native build that failed). The primary pull for drawn projects is
/// <see cref="RevitNativeImporter"/>.
///
/// An imported model is held by BIMy as the IFC it arrived as — there is no
/// parametric description of it to build from — so the honest converter is
/// Revit's own IFC importer, run with parametric intent: walls become Walls,
/// doors and windows become wall-hosted families, spaces become Rooms, storeys
/// become Levels, and every element keeps its GlobalId, its property sets and
/// its materials. What Revit cannot express natively it keeps as fixed geometry
/// in the right category rather than dropping.
///
/// This file owns everything around that conversion: fetching the IFC from the
/// route that actually serves it, refusing a file that is not an IFC before
/// Revit is asked to open it, never clobbering an edited .rvt, and — the part
/// that matters most for a model nobody here drew — checking the finished
/// document against the file element by element, so the summary says what
/// arrived, as what, and what did not.
/// </summary>
internal static class RevitIfcImporter
{
    /// <summary>
    /// Categories worth naming in the summary. Not exhaustive by design: a list
    /// of forty categories with 0 next to thirty of them tells the user less
    /// than a list of the eight things they drew.
    /// </summary>
    private static readonly (BuiltInCategory Category, string Label)[] ReportedCategories =
    {
        (BuiltInCategory.OST_Walls, "Walls"),
        (BuiltInCategory.OST_Floors, "Floors"),
        (BuiltInCategory.OST_Ceilings, "Ceilings"),
        (BuiltInCategory.OST_Roofs, "Roofs"),
        (BuiltInCategory.OST_Doors, "Doors"),
        (BuiltInCategory.OST_Windows, "Windows"),
        (BuiltInCategory.OST_Columns, "Columns"),
        (BuiltInCategory.OST_StructuralColumns, "Structural columns"),
        (BuiltInCategory.OST_StructuralFraming, "Structural framing"),
        (BuiltInCategory.OST_StructuralFoundation, "Structural foundations"),
        (BuiltInCategory.OST_Stairs, "Stairs"),
        (BuiltInCategory.OST_StairsRailing, "Railings"),
        (BuiltInCategory.OST_CurtainWallPanels, "Curtain panels"),
        (BuiltInCategory.OST_Furniture, "Furniture"),
        (BuiltInCategory.OST_Rooms, "Rooms"),
        (BuiltInCategory.OST_MEPSpaces, "Spaces"),
        (BuiltInCategory.OST_GenericModel, "Generic models"),
    };

    public static Result Run(
        UIApplication uiApp,
        BimyEnvironment env,
        PickResult pick,
        string token,
        ref string message,
        IfcPullReason reason = IfcPullReason.ImportedModel)
    {
        var projectId = pick.ProjectId;
        var url = BimyEnvironments.ProjectIfcUrl(env, projectId);
        var cached = PullCache.Get(env, projectId);
        var hwnd = uiApp.MainWindowHandle;
        var ifcPath = Path.Combine(BimyPaths.ModelDir(projectId), "model.ifc");

        // ── 1. Download the project's IFC ────────────────────────────────────
        // Unconditionally: the IFC download sends no ETag to revalidate
        // against. "Has it changed?" is answered below from the bytes instead.
        JsonFetcher.DownloadResult download;
        try
        {
            Log.Info($"Pulling IFC for project {projectId} from {url} ({reason}).");
            download = ProgressWindow.Run(hwnd, "Load from BIMy", "Contacting BIMy…", async progress =>
                await JsonFetcher.DownloadToFileAsync(
                    url, token, ifcPath,
                    ifNoneMatch: null,
                    bytesRead: new Progress<long>(bytes =>
                        progress.Report($"Downloading the model… {PullUx.Megabytes(bytes)}")),
                    ct: default));
        }
        catch (BimyFetchException ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            PullUx.ShowNothingToLoad(env, projectId, ex.ServerMessage);
            return Result.Cancelled;
        }
        catch (BimyFetchException ex) when (ex.StatusCode == HttpStatusCode.Unauthorized
                                         || ex.StatusCode == HttpStatusCode.Forbidden)
        {
            PullUx.ShowSessionRejected();
            return Result.Cancelled;
        }
        catch (Exception ex)
        {
            Log.Error("Failed to download the project's IFC.", ex);
            message = PullFailure.Describe(PullStage.Download, ex.Message);
            return Result.Failed;
        }

        var projectName = PullUx.ResolveProjectName(pick, download, cached, projectId);
        Log.Info($"Downloaded {download.Bytes:N0} bytes to {ifcPath} (source: {download.Source ?? "unstated"}, sha256 {download.ContentHash}).");

        // ── 2. The same bytes as last time? Offer the copy already here ──────
        // Re-converting an unchanged model costs minutes of Revit's time and
        // produces a second file the user then has to reconcile with the one
        // they've been working in. Ask instead of assuming.
        if (cached?.HasLocalCopy == true
            && !string.IsNullOrEmpty(download.ContentHash)
            && string.Equals(cached.ContentHash, download.ContentHash, StringComparison.OrdinalIgnoreCase))
        {
            Log.Info($"The IFC is byte-identical to the last pull of {projectId}.");
            var choice = PullUx.AskUpToDate(projectName, cached.RvtPath!, pick.Mode);
            if (choice == PullUx.UpToDateChoice.Cancel) return Result.Cancelled;
            if (choice == PullUx.UpToDateChoice.UseLocal)
                return PullUx.Deliver(uiApp, cached.RvtPath!, projectName, pick.Mode, counts: null, republished: false, ref message);
        }

        // ── 3. Read the file before Revit does ───────────────────────────────
        // An error page, an archive or a header with no model would otherwise
        // reach Revit's importer, and the user would be shown whatever that
        // makes of it. This also records what the file DECLARES, which is what
        // the finished model is audited against.
        IfcFileFacts facts;
        try
        {
            facts = ProgressWindow.Run(hwnd, "Load from BIMy", "Reading the IFC file…",
                _ => Task.Run(() => IfcInspector.Inspect(ifcPath)));
        }
        catch (Exception ex)
        {
            Log.Error("Could not read the downloaded IFC.", ex);
            message = PullFailure.Describe(PullStage.Read, ex.Message);
            return Result.Failed;
        }

        Log.Info($"IFC: {facts.Describe()}; {facts.EntityCount:N0} entities, {facts.Elements.Count:N0} elements, "
                 + $"{facts.Spaces.Count:N0} spaces, {facts.Count("IFCOPENINGELEMENT", "IFCOPENINGSTANDARDCASE"):N0} openings.");
        foreach (var warning in facts.Warnings) Log.Warn("IFC: " + warning);
        if (facts.Blocker is { } blocker)
        {
            Log.Error("The downloaded IFC cannot be imported: " + blocker);
            message = PullFailure.Describe(PullStage.Read, blocker);
            return Result.Failed;
        }

        // ── 4. Choose where the Revit file lands, BEFORE converting ──────────
        // Asking after minutes of import would mean throwing them away if the
        // user cancels — and silently reusing the previous path would overwrite
        // work they did in Revit since the last pull.
        var target = TargetPath.Resolve(projectName, cached?.RvtPath);
        if (target is null)
        {
            Log.Info("User cancelled at the save-location prompt.");
            return Result.Cancelled;
        }

        // ── 5. Convert with Revit's IFC importer, then audit the result ──────
        Conversion converted;
        try
        {
            converted = ConvertToRevit(uiApp.Application, ifcPath, target, facts);
        }
        catch (PullStageException ex)
        {
            Log.Error($"IFC pull failed at the {ex.Stage} step.", ex);
            message = PullFailure.Describe(ex.Stage, ex.Message, ifcPath);
            return Result.Failed;
        }
        catch (Exception ex)
        {
            Log.Error("IFC import failed.", ex);
            message = PullFailure.Describe(PullStage.Convert, ex.Message, ifcPath);
            return Result.Failed;
        }

        var report = new IfcImportReport(facts, converted.Arrival);
        var reportPath = WriteReport(projectId, projectName, download, facts, report, converted);

        PullCache.Save(env, new PullCache.PullRecord
        {
            ProjectId = projectId,
            Name = projectName,
            // No ETag: this route has none, and the native route's would be
            // stale by the time it mattered.
            ETag = null,
            ContentHash = download.ContentHash,
            PublishedAt = download.PublishedAt ?? cached?.PublishedAt,
            RvtPath = target,
        });

        var detail = report.Detail(converted.Detail)
                     + IfcImportReport.SourceNote(download.Source)
                     + (reportPath is null ? "" : "\n\nFull import report:\n" + reportPath);
        return PullUx.Deliver(uiApp, target, projectName, pick.Mode, converted.Counts, republished: true, ref message,
            detail: detail, note: report.Headline());
    }

    /// <summary>
    /// The whole reckoning as a text file beside the downloaded IFC — every
    /// type, every element that did not arrive — and the same in the log.
    /// Best-effort: a report that cannot be written must not fail a pull that worked.
    /// </summary>
    private static string? WriteReport(
        string projectId, string projectName, JsonFetcher.DownloadResult download,
        IfcFileFacts facts, IfcImportReport report, Conversion converted)
    {
        var text = $"BIMy → Revit import report\n"
                   + $"Project: {projectName} ({projectId})\n"
                   + $"When: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}\n"
                   + $"IFC: {download.Bytes:N0} bytes, source {download.Source ?? "unstated"}, sha256 {download.ContentHash}\n"
                   + $"Entities in the file: {facts.EntityCount:N0}\n"
                   + "Revit model: " + string.Join(", ", converted.Counts.Select(kv => $"{kv.Value:N0} {kv.Key.ToLowerInvariant()}")) + "\n\n"
                   + report.Full(converted.Detail) + "\n";
        Log.Info("IFC import report:\n" + text);
        try
        {
            var path = Path.Combine(BimyPaths.ModelDir(projectId), "import-report.txt");
            File.WriteAllText(path, text.Replace("\n", Environment.NewLine));
            return path;
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not write the import report: {ex.Message}");
            return null;
        }
    }

    /// <summary>What a conversion produced: element counts, and what Revit had to be talked out of.</summary>
    internal sealed record Conversion(Dictionary<string, int> Counts, string? Detail, IfcArrival Arrival);

    /// <summary>
    /// Runs the IFC through Revit's importer and saves the result as a native
    /// .rvt at <paramref name="rvtPath"/>. Returns per-category element counts,
    /// read from the converted document before it is closed, and a note on any
    /// failures Revit raised along the way.
    ///
    /// This never waits on the user. Revit's failure dialog is answered by
    /// <see cref="UnattendedFailureHandler"/>; if an error cannot be resolved
    /// the attempt is rolled back immediately and the import is retried without
    /// wall auto-join — the option behind nearly every hard error a converted
    /// scan produces ("Can't keep elements joined", "Insert conflicts with
    /// joined Wall").
    /// </summary>
    internal static Conversion ConvertToRevit(
        Autodesk.Revit.ApplicationServices.Application app, string ifcPath, string rvtPath,
        IfcFileFacts facts, Action<Document>? examine = null)
    {
        Document? ifcDoc = null;
        string? styledPath = null;
        SpaceSplitter.Outcome? split = null;
        try
        {
            // Rooms are added once the building is complete, not while it is
            // being built around them (see SpaceSplitter). Never fatal — the
            // file as it is, rooms and all, is the fallback.
            var modelPath = ifcPath;
            if (facts.Spaces.Count > 0)
            {
                try
                {
                    var clock0 = Stopwatch.StartNew();
                    split = SpaceSplitter.Prepare(ifcPath);
                    if (split.ModelPath is not null)
                    {
                        modelPath = split.ModelPath;
                        Log.Info($"Set {split.Spaces:N0} space(s) aside, to be added as rooms after the model, in {clock0.Elapsed.TotalSeconds:0.0}s.");
                    }
                }
                catch (Exception ex)
                {
                    Log.Warn($"Spaces not set aside, opening them with the model: {ex.Message}");
                    split = null;
                }
            }

            // Geometry that only its element's material colours would come out
            // in the category's default colour (a marble dome in "Default Roof"
            // green): open a copy that styles it with that material instead.
            // Never fatal — the unstyled file is the fallback.
            var openPath = modelPath;
            try
            {
                var clock0 = Stopwatch.StartNew();
                var styled = IfcStyler.Prepare(modelPath);
                if (styled.Path is not null)
                {
                    openPath = styledPath = styled.Path;
                    Log.Info($"Styled {styled.StyledItems:N0} piece(s) of geometry of {styled.Elements:N0} element(s) "
                             + $"with their materials' colours in {clock0.Elapsed.TotalSeconds:0.0}s.");
                }
            }
            catch (Exception ex)
            {
                Log.Warn($"Material colours not prepared, opening the IFC as it is: {ex.Message}");
                openPath = modelPath;
            }

            ifcDoc = OpenUnattended(app, openPath, out var detail);

            // Slabs the importer left as one-off families become real floors
            // where they are plain plates. Never fatal: a slab that cannot be
            // rebuilt stays exactly what the importer made.
            var model = ifcDoc;
            try { Unattended(app, "Floor rebuild", () => FloorNativizer.Run(model), ref detail); }
            catch (Exception ex) { Log.Warn($"Floor rebuild skipped: {ex.Message}"); }

            // The rooms, now that their walls, floors and roofs are all there.
            if (split?.SpacesPath is { } spacesPath)
            {
                Document? spaces = null;
                try
                {
                    spaces = OpenOnce(app, spacesPath, autoJoin: false, new UnattendedFailureHandler());
                    var source = spaces;
                    var rooms = Unattended(app, "Rooms", () => RoomTransfer.Run(
                        model, source,
                        keepVolumes: split.Faceted == 0,
                        unbounded: split.Unbounded ?? new HashSet<string>()), ref detail);
                    Log.Info($"Added {rooms.Added} of {rooms.Made} room(s) to the model ({rooms.Enclosed} enclosed; "
                             + $"{rooms.Separators} separation line(s)) in {rooms.Seconds:0}s"
                             + (rooms.Renumbered + rooms.Renamed > 0 ? $"; set back {rooms.Renumbered} number(s), {rooms.Renamed} name(s) Revit changed on the copy" : "")
                             + (rooms.VolumesOff ? "; room volumes off (faceted shapes)." : "."));
                    if (rooms.VolumesOff)
                        detail = (detail is null ? "" : detail + "\n\n")
                                 + "Room volumes are off (Areas only): this model has faceted shapes — domes, vaults — "
                                 + "and Revit's room volume computation can stall on them. Areas are computed as usual. "
                                 + "To have volumes, turn them on in Architecture → Room & Area → Area and Volume Computations.";
                }
                catch (Exception ex)
                {
                    Log.Warn($"Rooms not added: {ex.Message}");
                }
                finally
                {
                    try { spaces?.Close(false); } catch { /* already closing */ }
                }
            }

            // One material per IFC material, where the importer made two
            // (one for wall layers, one for styled geometry). Never fatal.
            if (styledPath is not null)
            {
                try { Unattended(app, "Material tidy-up", () => MaterialTidy.Run(model), ref detail); }
                catch (Exception ex) { Log.Warn($"Material tidy-up skipped: {ex.Message}"); }
            }

            var counts = CountElements(ifcDoc);
            // Read while the document is still open: which GlobalIds arrived,
            // and as what. The report is built from this, not from the totals.
            var declared = facts.Elements.Concat(facts.Spaces).Select(e => e.GlobalId).ToHashSet(StringComparer.Ordinal);
            var arrival = IfcImportAudit.Read(ifcDoc, declared);
            examine?.Invoke(ifcDoc);

            // OpenIFCDocument yields a DB document that is NOT the active one;
            // saving it and re-opening the .rvt through the UI is the reliable
            // way to surface it, and leaves the user a real project file rather
            // than an unsaved in-memory conversion.
            var clock = Stopwatch.StartNew();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(rvtPath)!);
                ifcDoc.SaveAs(rvtPath, new SaveAsOptions { OverwriteExistingFile = true });
            }
            catch (Exception ex)
            {
                // A different failure from a conversion that did not work, with
                // a different remedy — the model exists, the disk refused it.
                throw new PullStageException(PullStage.Save, ex.Message, ex);
            }
            Log.Info($"Saved converted model to {rvtPath} in {clock.Elapsed.TotalSeconds:0}s.");
            return new Conversion(counts, detail, arrival);
        }
        finally
        {
            // Close the importer's copy whether or not SaveAs threw, so a failed
            // save doesn't leave an orphan document open in the session.
            try { ifcDoc?.Close(false); } catch { /* already closing */ }
            foreach (var copy in new[] { styledPath, split?.ModelPath, split?.SpacesPath })
            {
                if (copy is null) continue;
                try { File.Delete(copy); } catch { /* a leftover copy in the model folder is harmless */ }
            }
        }
    }

    /// <summary>
    /// Opens the IFC as a Revit document, with auto-join first (cleaner wall
    /// corners) and without it if that attempt hits an error Revit can't fix.
    /// </summary>
    private static Document OpenUnattended(
        Autodesk.Revit.ApplicationServices.Application app, string ifcPath, out string? detail)
    {
        var first = new UnattendedFailureHandler();
        try
        {
            var doc = OpenOnce(app, ifcPath, autoJoin: true, first);
            detail = first.UserSummary();
            return doc;
        }
        catch (Exception ex) when (first.ErrorsSeen > 0 || first.RollbackReason is not null)
        {
            // Only retry when Revit's own failures sank the attempt. A file
            // that can't be read at all would fail identically a second time,
            // and the user would wait twice as long to be told so.
            Log.Warn($"IFC import with auto-join failed ({ex.Message}"
                     + (first.RollbackReason is null ? "" : $"; unresolved: {first.RollbackReason}")
                     + ") — retrying without auto-join.");
        }

        var second = new UnattendedFailureHandler();
        try
        {
            var doc = OpenOnce(app, ifcPath, autoJoin: false, second);
            var summary = second.UserSummary();
            detail = "Walls were imported without automatic joins, because joining them made Revit reject the model."
                     + (summary is null ? "" : "\n\n" + summary);
            return doc;
        }
        catch (Exception ex) when (second.RollbackReason is not null)
        {
            throw new InvalidOperationException(
                $"Revit reported an error it could not recover from: {second.RollbackReason}", ex);
        }
    }

    /// <summary>
    /// Runs one of our own steps on the converted model with Revit's failures
    /// answered as during the import (see <see cref="UnattendedFailureHandler"/>):
    /// our transactions regenerate the importer's walls, and an error it raised
    /// then ("Can't keep elements joined") is raised again — a modal dialog that,
    /// in the middle of a pull, nobody is expecting. What was done is logged and
    /// added to the report.
    /// </summary>
    private static T Unattended<T>(Autodesk.Revit.ApplicationServices.Application app, string step, Func<T> work, ref string? detail)
    {
        var failures = new UnattendedFailureHandler();
        app.FailuresProcessing += failures.OnFailuresProcessing;
        try
        {
            return work();
        }
        finally
        {
            app.FailuresProcessing -= failures.OnFailuresProcessing;
            if (failures.ErrorsSeen > 0 || failures.RollbackReason is not null)
            {
                Log.Info($"{step}: {failures.LogSummary()}");
                if (failures.UserSummary() is { } summary)
                    detail = (detail is null ? "" : detail + "\n\n") + $"{step}: {summary}";
            }
        }
    }

    private static void Unattended(Autodesk.Revit.ApplicationServices.Application app, string step, Action work, ref string? detail)
        => Unattended(app, step, () => { work(); return 0; }, ref detail);

    private static Document OpenOnce(
        Autodesk.Revit.ApplicationServices.Application app,
        string ifcPath,
        bool autoJoin,
        UnattendedFailureHandler failures)
    {
        // Parametric intent creates real Revit categories (Walls, Doors, Floors,
        // …) rather than a reference mesh, so the pulled model behaves like one
        // authored in Revit.
        var options = new IFCImportOptions
        {
            Action = IFCImportAction.Open,
            Intent = IFCImportIntent.Parametric,
            AutoJoin = autoJoin,
            AutocorrectOffAxisLines = true,
        };

        Log.Info($"Opening IFC document (auto-join {(autoJoin ? "on" : "off")}): {ifcPath}");
        var clock = Stopwatch.StartNew();
        app.FailuresProcessing += failures.OnFailuresProcessing;
        try
        {
            var doc = app.OpenIFCDocument(ifcPath, options)
                ?? throw new InvalidOperationException("Revit's IFC importer returned no document.");
            Log.Info($"Revit converted the IFC in {clock.Elapsed.TotalSeconds:0}s. {failures.LogSummary()}");
            return doc;
        }
        catch
        {
            Log.Warn($"Revit gave up on the IFC after {clock.Elapsed.TotalSeconds:0}s. {failures.LogSummary()}");
            throw;
        }
        finally
        {
            // Import-scoped by necessity — see UnattendedFailureHandler.
            app.FailuresProcessing -= failures.OnFailuresProcessing;
        }
    }

    private static Dictionary<string, int> CountElements(Document doc)
    {
        var counts = new Dictionary<string, int>();
        foreach (var (category, label) in ReportedCategories)
        {
            try
            {
                var n = new FilteredElementCollector(doc)
                    .OfCategory(category)
                    .WhereElementIsNotElementType()
                    .GetElementCount();
                if (n > 0) counts[label] = n;
            }
            catch (Exception ex)
            {
                // A category absent from this document's discipline throws
                // rather than returning zero; that is not worth failing a pull.
                Log.Warn($"Could not count {label}: {ex.Message}");
            }
        }

        try
        {
            var materials = new FilteredElementCollector(doc).OfClass(typeof(Material)).GetElementCount();
            if (materials > 0) counts["Materials"] = materials;
        }
        catch { /* same */ }

        Log.Info("Imported: " + (counts.Count == 0
            ? "(no elements in the reported categories)"
            : string.Join(", ", counts.Select(kv => $"{kv.Value} {kv.Key.ToLowerInvariant()}"))));
        return counts;
    }
}
