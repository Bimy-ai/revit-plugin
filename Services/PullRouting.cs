using System.Net;
using BimyRevit.Models;

namespace BimyRevit.Services;

/// <summary>Where a failed `/revit-model` pull has to go next.</summary>
internal enum PayloadFetchRoute
{
    /// <summary>The project has nothing drawn or imported yet — explain, don't fail.</summary>
    NothingToLoad,
    /// <summary>An older deployment without the native route: the IFC pull still works.</summary>
    FallBackToIfc,
    /// <summary>
    /// The project's model is an imported IFC. The server cannot state it as a
    /// native payload, and says so; the model itself is one request away as IFC.
    /// </summary>
    ImportedModel,
    /// <summary>The token was refused.</summary>
    SessionRejected,
    /// <summary>Nothing clever to do — report the server's own message.</summary>
    Fail,
}

/// <summary>What the parsed payload says should happen.</summary>
internal enum PayloadRoute
{
    Build,
    FallBackToIfc,
}

/// <summary>
/// The pull's routing decisions, kept apart from the dialogs they trigger.
///
/// These few branches decide whether a user's pull works at all — most of them
/// exist because two different situations share one HTTP status (a 404 is
/// either "this project is empty" or "this API predates the native route"; a
/// 409 is "this model is an imported IFC, pull it as IFC" or a real failure) —
/// and inside the importer, wrapped in Revit dialogs, none of them could be
/// tested. They are pure functions here.
/// </summary>
internal static class PullRouting
{
    /// <summary>
    /// The marker a current API puts in the body of the 404 it answers for a
    /// project with nothing to load. Its absence is what distinguishes an older
    /// deployment's framework 404 — which still serves IFC.
    /// </summary>
    public const string NothingToLoadMarker = "nothing_to_load";

    /// <summary>
    /// The error code of the 409 a current API answers for a project whose
    /// model is an imported IFC. The response's human message tells the user to
    /// download the IFC and open it by hand — which is exactly the errand this
    /// add-in exists to run for them, so the code is routed and the message is
    /// never shown.
    /// </summary>
    public const string ImportedModelMarker = "revit_native_unavailable";

    public static PayloadFetchRoute ForFetchFailure(BimyFetchException ex) => ex.StatusCode switch
    {
        HttpStatusCode.NotFound =>
            ex.RawBody.Contains(NothingToLoadMarker, StringComparison.OrdinalIgnoreCase)
                ? PayloadFetchRoute.NothingToLoad
                : PayloadFetchRoute.FallBackToIfc,
        HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => PayloadFetchRoute.SessionRejected,
        // Only the 409 that names the reason. Any other conflict is a failure
        // this add-in knows nothing about, and guessing "try IFC" at it would
        // turn a server-side problem into a slow, confusing second request.
        HttpStatusCode.Conflict when ex.RawBody.Contains(ImportedModelMarker, StringComparison.OrdinalIgnoreCase)
            => PayloadFetchRoute.ImportedModel,
        _ => PayloadFetchRoute.Fail,
    };

    /// <summary>
    /// Build natively, or hand this project to the IFC importer — with the
    /// reason to log when it is the latter.
    /// </summary>
    public static PayloadRoute ForPayload(RevitModel? model, out string? reason)
    {
        if (model is null)
        {
            reason = "the payload parsed to nothing";
            return PayloadRoute.FallBackToIfc;
        }
        if (!string.IsNullOrEmpty(model.Fallback))
        {
            reason = $"the server set fallback: {model.Fallback}";
            return PayloadRoute.FallBackToIfc;
        }
        if (!IsExpectedSchema(model.Schema))
        {
            reason = $"unknown payload schema '{model.Schema}'";
            return PayloadRoute.FallBackToIfc;
        }
        reason = null;
        return PayloadRoute.Build;
    }

    // Trimmed and case-insensitive on purpose: a stray space or a capitalised
    // spelling from some future serializer would otherwise send every drawn
    // project down the IFC path for no reason anyone could see.
    private static bool IsExpectedSchema(string? schema)
        => schema is not null
           && string.Equals(schema.Trim(), RevitModel.ExpectedSchema, StringComparison.OrdinalIgnoreCase);
}
