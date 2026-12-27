using System.IO;
using System.Net;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using BimyRevit.Models;
using BimyRevit.Services.Import;
using BimyRevit.UI;

namespace BimyRevit.Services;

/// <summary>
/// The NATIVE pull: fetch the project's parametric `bimy-revit-model/1` JSON
/// and build a fresh Revit document of real elements — `Wall.Create` with the
/// drawn location line, hosted door/window instances, floor and ceiling loops,
/// footprint roofs, rooms, grids, layered types and materials. The app stays
/// the single authority on what the building IS (the payload is written by the
/// same generator as the IFC export); this side owns how it ARRIVES.
///
/// A project whose model is an IMPORTED IFC has no such payload — the server
/// answers 409 `revit_native_unavailable` — and is handed to
/// <see cref="RevitIfcImporter"/>, which pulls the model as IFC and converts it
/// with Revit's own importer. The same route catches an older deployment
/// without the native payload (a framework 404, or the retired
/// `{ fallback: "revit-ifc" }` marker) and a native build that failed, so no
/// project that can be opened in BIMy is refused here because of how its model
/// came to be.
/// </summary>
internal static class RevitNativeImporter
{
    public static Result Run(
        UIApplication uiApp,
        BimyEnvironment env,
        PickResult pick,
        string token,
        ref string message)
    {
        var projectId = pick.ProjectId;
        var url = BimyEnvironments.RevitModelUrl(env, projectId);
        var cached = PullCache.Get(env, projectId);
        var hwnd = uiApp.MainWindowHandle;
        var jsonPath = Path.Combine(BimyPaths.ModelDir(projectId), "model.json");

        // ── 1. Pull the payload (conditionally) ──────────────────────────────
        JsonFetcher.DownloadResult download;
        try
        {
            Log.Info($"Pulling native model for project {projectId} from {url}"
                     + (cached?.ETag is null ? "" : $" (If-None-Match: {cached.ETag})"));

            download = ProgressWindow.Run(hwnd, "Load from BIMy", "Contacting BIMy…", async progress =>
                await JsonFetcher.DownloadToFileAsync(
                    url, token, jsonPath,
                    ifNoneMatch: cached?.ETag,
                    bytesRead: new Progress<long>(bytes =>
                        progress.Report($"Downloading the model… {PullUx.Megabytes(bytes)}")),
                    ct: default));
        }
        // Statuses that mean something other than failure. A 404 is either a
        // current API saying the project is empty (its body names
        // `nothing_to_load`) or an older deployment without the route at all (a
        // framework 404); a 409 `revit_native_unavailable` is a project whose
        // model is an imported IFC. The last two both continue as an IFC pull.
        // PullRouting owns the call; anything it can't place fails below.
        catch (BimyFetchException ex) when (PullRouting.ForFetchFailure(ex) != PayloadFetchRoute.Fail)
        {
            switch (PullRouting.ForFetchFailure(ex))
            {
                case PayloadFetchRoute.NothingToLoad:
                    PullUx.ShowNothingToLoad(env, projectId, ex.ServerMessage);
                    return Result.Cancelled;
                case PayloadFetchRoute.SessionRejected:
                    PullUx.ShowSessionRejected();
                    return Result.Cancelled;
                case PayloadFetchRoute.ImportedModel:
                    Log.Info("This project's model is an imported IFC — pulling it as IFC for Revit's importer.");
                    return RevitIfcImporter.Run(uiApp, env, pick, token, ref message, IfcPullReason.ImportedModel);
                default:
                    Log.Info("revit-model answered 404 without the nothing_to_load marker — likely an older API. Pulling IFC instead.");
                    return RevitIfcImporter.Run(uiApp, env, pick, token, ref message, IfcPullReason.OlderApi);
            }
        }
        catch (Exception ex)
        {
            Log.Error("Failed to download the native model payload.", ex);
            message = PullFailure.Describe(PullStage.Download, ex.Message);
            return Result.Failed;
        }

        // ── 2. Nothing new? Offer the copy already on this machine ───────────
        if (download.NotModified)
        {
            Log.Info($"Server reports no change since the last pull of {projectId}.");
            if (cached?.HasLocalCopy == true)
            {
                var projectNameCached = PullUx.ResolveProjectName(pick, download, cached, projectId);
                var choice = PullUx.AskUpToDate(projectNameCached, cached.RvtPath!, pick.Mode);
                if (choice == PullUx.UpToDateChoice.Cancel) return Result.Cancelled;
                if (choice == PullUx.UpToDateChoice.UseLocal)
                    return PullUx.Deliver(uiApp, cached.RvtPath!, projectNameCached, pick.Mode,
                        counts: null, republished: false, ref message);
            }
            // Re-import (or the cache lied about a local copy): the conditional
            // request wrote nothing — fetch unconditionally so there IS a
            // payload on disk.
            try
            {
                download = ProgressWindow.Run(hwnd, "Load from BIMy", "Re-downloading the model…", async progress =>
                    await JsonFetcher.DownloadToFileAsync(
                        url, token, jsonPath, ifNoneMatch: null,
                        bytesRead: new Progress<long>(bytes =>
                            progress.Report($"Re-downloading the model… {PullUx.Megabytes(bytes)}")),
                        ct: default));
            }
            catch (Exception ex)
            {
                Log.Error("Re-download after 304 failed.", ex);
                message = PullFailure.Describe(PullStage.Download, ex.Message);
                return Result.Failed;
            }
        }

        // ── 3. Parse; the server may say "this one is an IFC project" ────────
        RevitModel? model;
        try
        {
            model = RevitModel.Parse(File.ReadAllText(jsonPath));
        }
        catch (Exception ex)
        {
            Log.Error("Could not parse the native model payload — falling back to IFC.", ex);
            return RevitIfcImporter.Run(uiApp, env, pick, token, ref message, IfcPullReason.UnreadablePayload);
        }
        if (PullRouting.ForPayload(model, out var detour) == PayloadRoute.FallBackToIfc)
        {
            Log.Info($"Handing this project to the IFC path: {detour}.");
            return RevitIfcImporter.Run(uiApp, env, pick, token, ref message,
                string.IsNullOrEmpty(model?.Fallback) ? IfcPullReason.UnreadablePayload : IfcPullReason.ImportedModel);
        }
        var payload = model!; // ForPayload only says Build for a real payload.

        var projectName = PullUx.ResolveProjectName(pick, download, cached, projectId, payload.Project.Name);

        // ── 4. Choose where the .rvt lands, BEFORE building ──────────────────
        var target = TargetPath.Resolve(projectName, cached?.RvtPath);
        if (target is null)
        {
            Log.Info("User cancelled at the save-location prompt.");
            return Result.Cancelled;
        }

        // ── 5. Build natively; a failed build offers the IFC importer ────────
        // Up from here until the summary: Revit's thread is ours throughout.
        using var status = BuildStatus.Show(hwnd, "Load from BIMy", $"Building “{projectName}” in Revit…");
        NativeModelBuilder.Result built;
        try
        {
            Log.Info($"Building native model: {payload.Stats.GetValueOrDefault("walls")} walls, "
                     + $"{payload.Stats.GetValueOrDefault("floors")} floors, "
                     + $"{payload.Stats.GetValueOrDefault("rooms")} rooms declared.");
            built = NativeModelBuilder.Build(uiApp.Application, payload, projectId, status.Report);
        }
        catch (Exception ex)
        {
            Log.Error("Native build failed.", ex);
            status.Dispose();
            if (AskIfcFallback(ex.Message))
                return RevitIfcImporter.Run(uiApp, env, pick, token, ref message, IfcPullReason.NativeBuildFailed);
            message = PullFailure.Describe(PullStage.Convert, ex.Message);
            return Result.Failed;
        }

        // ── 6. Save, remember, deliver ───────────────────────────────────────
        try
        {
            status.Report($"Saving {Path.GetFileName(target)}…");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            built.Document.SaveAs(target, new SaveAsOptions { OverwriteExistingFile = true });
            Log.Info($"Saved native model to {target}.");
        }
        catch (Exception ex)
        {
            Log.Error("Could not save the built model.", ex);
            message = PullFailure.Describe(PullStage.Save, ex.Message);
            try { built.Document.Close(false); } catch { /* already closing */ }
            return Result.Failed;
        }
        finally
        {
            try { built.Document.Close(false); } catch { /* opened below from disk */ }
        }

        PullCache.Save(env, new PullCache.PullRecord
        {
            ProjectId = projectId,
            Name = projectName,
            ETag = download.ETag ?? cached?.ETag,
            PublishedAt = download.PublishedAt ?? cached?.PublishedAt,
            RvtPath = target,
        });

        var detail = PullSummary.Detail(built.Counts, built.Warnings, payload.Stats);
        return PullUx.Deliver(uiApp, target, projectName, pick.Mode, built.Counts, republished: true, ref message, detail,
            status: status);
    }

    private static bool AskIfcFallback(string error)
    {
        var dialog = new TaskDialog("Load from BIMy")
        {
            MainIcon = TaskDialogIcon.TaskDialogIconWarning,
            MainInstruction = "Native import failed",
            MainContent = error,
            CommonButtons = TaskDialogCommonButtons.Cancel,
        };
        dialog.AddCommandLink(TaskDialogCommandLinkId.CommandLink1,
            "Import via IFC instead",
            "Slower and less native, but robust — the pipeline this add-in used before.");
        // After the link exists — see PullUx.AskUpToDate.
        dialog.DefaultButton = TaskDialogResult.CommandLink1;
        return dialog.Show() == TaskDialogResult.CommandLink1;
    }
}
