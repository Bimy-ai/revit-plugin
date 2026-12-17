using System.Net;
using BimyRevit.Models;
using BimyRevit.Services;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// The branches that decide whether a pull works. Two of them share an HTTP
/// status on purpose — a 404 from a current API means "this project is empty",
/// the same 404 from an older deployment means "this route doesn't exist yet,
/// use IFC" — and getting that backwards either breaks every pull against an
/// old server or tells a user with an empty project to wait for a conversion
/// that cannot happen.
/// </summary>
public class PullRoutingTests
{
    private static BimyFetchException Fetch(HttpStatusCode status, string body)
        => new(status, null, body);

    [Fact]
    public void AnEmptyProjectIsExplained()
        => Assert.Equal(PayloadFetchRoute.NothingToLoad,
            PullRouting.ForFetchFailure(Fetch(HttpStatusCode.NotFound,
                """{"error":"nothing_to_load","message":"Draw something first"}""")));

    [Fact]
    public void TheMarkerIsRecognisedWhateverItsCase()
        => Assert.Equal(PayloadFetchRoute.NothingToLoad,
            PullRouting.ForFetchFailure(Fetch(HttpStatusCode.NotFound, """{"error":"NOTHING_TO_LOAD"}""")));

    [Fact]
    public void AnOlderApiWithoutTheRouteFallsBackToIfc()
        => Assert.Equal(PayloadFetchRoute.FallBackToIfc,
            PullRouting.ForFetchFailure(Fetch(HttpStatusCode.NotFound, "Cannot GET /api/export/revit-model/abc")));

    [Fact]
    public void AnEmptyBodied404AlsoFallsBackRatherThanBlamingTheProject()
        => Assert.Equal(PayloadFetchRoute.FallBackToIfc,
            PullRouting.ForFetchFailure(Fetch(HttpStatusCode.NotFound, "")));

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public void ARefusedTokenSaysSo(HttpStatusCode status)
        => Assert.Equal(PayloadFetchRoute.SessionRejected, PullRouting.ForFetchFailure(Fetch(status, "{}")));

    // ── A project whose model is an imported IFC ────────────────────────────

    /// <summary>The 409 production answers, verbatim (api/src/export/routes/revitModel.ts).</summary>
    private const string ImportedModelBody =
        """{"error":"revit_native_unavailable","reason":"imported-model","message":"This project\u2019s model is an imported IFC, and BIMy cannot build an imported model natively in Revit yet. Projects drawn in BIMy or read from a floor plan can be loaded. To take this one into Revit, download its IFC from BIMy (Project menu \u2192 Download IFC) and open that file in Revit."}""";

    [Fact]
    public void AnImportedModelIsPulledAsIfcInsteadOfBeingRefused()
        // The regression this whole route exists for: the server's message
        // tells the user to download the IFC and open it by hand. The add-in
        // must do that errand itself, never show the message.
        => Assert.Equal(PayloadFetchRoute.ImportedModel,
            PullRouting.ForFetchFailure(Fetch(HttpStatusCode.Conflict, ImportedModelBody)));

    [Fact]
    public void TheImportedModelMarkerIsRecognisedWhateverItsCase()
        => Assert.Equal(PayloadFetchRoute.ImportedModel,
            PullRouting.ForFetchFailure(Fetch(HttpStatusCode.Conflict, """{"error":"REVIT_NATIVE_UNAVAILABLE"}""")));

    [Theory]
    [InlineData("""{"error":"ifc_generation_unavailable","message":"The bundled generator is missing"}""")]
    [InlineData("{}")]
    [InlineData("")]
    public void AnyOtherConflictIsStillAFailure(string body)
        => Assert.Equal(PayloadFetchRoute.Fail, PullRouting.ForFetchFailure(Fetch(HttpStatusCode.Conflict, body)));

    [Fact]
    public void TheMarkerOnAnotherStatusMeansNothing()
        => Assert.Equal(PayloadFetchRoute.Fail,
            PullRouting.ForFetchFailure(Fetch(HttpStatusCode.InternalServerError, ImportedModelBody)));

    [Theory]
    [InlineData(HttpStatusCode.InternalServerError)]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.BadRequest)]
    public void AnythingElseIsReportedAsAFailure(HttpStatusCode status)
        => Assert.Equal(PayloadFetchRoute.Fail, PullRouting.ForFetchFailure(Fetch(status, "{}")));

    // ── The payload's own verdict ───────────────────────────────────────────

    [Fact]
    public void ADrawnProjectIsBuiltNatively()
    {
        Assert.Equal(PayloadRoute.Build,
            PullRouting.ForPayload(new RevitModel { Schema = RevitModel.ExpectedSchema }, out var reason));
        Assert.Null(reason);
    }

    [Fact]
    public void AnImportedIfcProjectIsHandedToTheIfcImporter()
    {
        Assert.Equal(PayloadRoute.FallBackToIfc,
            PullRouting.ForPayload(new RevitModel { Fallback = "revit-ifc" }, out var reason));
        Assert.Contains("revit-ifc", reason);
    }

    [Fact]
    public void APayloadThatParsedToNothingFallsBack()
    {
        Assert.Equal(PayloadRoute.FallBackToIfc, PullRouting.ForPayload(null, out var reason));
        Assert.False(string.IsNullOrWhiteSpace(reason));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("bimy-revit-model/2")]
    [InlineData("something-else/1")]
    public void AnUnknownSchemaFallsBackRatherThanGuessing(string? schema)
    {
        Assert.Equal(PayloadRoute.FallBackToIfc,
            PullRouting.ForPayload(new RevitModel { Schema = schema }, out var reason));
        Assert.Contains("schema", reason);
    }

    [Theory]
    [InlineData(" bimy-revit-model/1 ")]
    [InlineData("BIMY-Revit-Model/1")]
    public void SpellingWobbleInTheSchemaDoesNotCostTheNativePath(string schema)
        => Assert.Equal(PayloadRoute.Build, PullRouting.ForPayload(new RevitModel { Schema = schema }, out _));

    [Fact]
    public void AnEmptyFallbackFieldIsNotAFallback()
        => Assert.Equal(PayloadRoute.Build,
            PullRouting.ForPayload(new RevitModel { Schema = RevitModel.ExpectedSchema, Fallback = "" }, out _));
}
