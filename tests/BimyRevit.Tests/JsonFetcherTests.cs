using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using BimyRevit.Models;
using BimyRevit.Services;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// The add-in's whole HTTP surface, over a real socket to a local server.
///
/// The cases here are the ones that have cost users a pull: a conditional
/// request whose 304 has to mean "nothing new" rather than "empty file", a
/// server error whose own message is the only useful thing to show, and a
/// transfer that dies halfway through a forty-megabyte model and must not leave
/// a truncated file the next run happily converts.
/// </summary>
public class JsonFetcherTests
{
    private sealed class RecordingProgress : IProgress<long>
    {
        private readonly List<long> _seen = new();
        public void Report(long value) { lock (_seen) _seen.Add(value); }
        public long[] Seen { get { lock (_seen) return _seen.ToArray(); } }
    }

    private static string NewFilePath(string name = "model.json")
        => Path.Combine(TestEnvironment.NewTempDir("download"), name);

    // ── Fetching JSON ───────────────────────────────────────────────────────

    [Fact]
    public async Task ReadsAJsonListAndSendsTheToken()
    {
        await using var server = FakeHttpServer.Always(FakeReply.Json(
            """[{"_id":"507f1f77bcf86cd799439011","name":"Hillside House"}]"""));

        var projects = await JsonFetcher.FetchAsync<List<BimyProject>>(
            server.Url("/api/data?model=Project"), "tok-1");

        Assert.Equal("Hillside House", Assert.Single(projects).Name);
        Assert.Equal("Bearer tok-1", server.LastRequest.Header("Authorization"));
        Assert.Equal("/api/data?model=Project", server.LastRequest.Target);
    }

    [Fact]
    public async Task SendsNoAuthorizationWhenThereIsNoToken()
    {
        await using var server = FakeHttpServer.Always(FakeReply.Json("[]"));

        await JsonFetcher.FetchAsync<List<BimyProject>>(server.Url("/api/data"));

        Assert.Null(server.LastRequest.Header("Authorization"));
    }

    [Fact]
    public async Task CarriesTheStatusOutOfAFailedJsonCall()
    {
        await using var server = FakeHttpServer.Always(
            FakeReply.Json("""{"error":"nope"}""", 401, "Unauthorized"));

        var error = await Assert.ThrowsAsync<HttpRequestException>(
            () => JsonFetcher.FetchAsync<List<BimyProject>>(server.Url("/api/auth"), "tok-1"));

        // BimyApi filters on exactly this to tell a rejected token from a
        // network problem.
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }

    [Fact]
    public async Task RefusesAnEmptyBodyRatherThanReturningNull()
    {
        await using var server = FakeHttpServer.Always(FakeReply.Json("null"));

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => JsonFetcher.FetchAsync<List<BimyProject>>(server.Url("/api/data"), "tok-1"));
    }

    [Fact]
    public async Task ReadsAnyShapeWhenTheCallerWantsTheDocument()
    {
        await using var server = FakeHttpServer.Always(FakeReply.Json("""{"user":{"email":"a@bimy.app"}}"""));

        using var doc = await JsonFetcher.FetchDocumentAsync(server.Url("/api/auth"), "tok-1");

        Assert.Equal("a@bimy.app", doc.RootElement.GetProperty("user").GetProperty("email").GetString());
    }

    // ── Downloading a model ─────────────────────────────────────────────────

    [Fact]
    public async Task DownloadsTheModelAndEverythingTheServerSaidAboutIt()
    {
        var body = new string('x', 5000);
        await using var server = FakeHttpServer.Always(FakeReply.Text(body)
            .With("ETag", "\"genm-7\"")
            .With("x-ifc-name", "Hillside%20House.ifc")
            .With("x-ifc-updated", "2026-12-01T09:30:00.000Z"));
        var dest = NewFilePath("model.ifc");
        var progress = new RecordingProgress();

        var result = await JsonFetcher.DownloadToFileAsync(
            server.Url("/api/export/revit-ifc/507f"), "tok-1", dest, bytesRead: progress);

        Assert.False(result.NotModified);
        Assert.Equal("\"genm-7\"", result.ETag);
        Assert.Equal("Hillside House.ifc", result.SuggestedName);   // percent-decoded
        Assert.Equal("2026-12-01T09:30:00.000Z", result.PublishedAt);
        Assert.Equal(5000, result.Bytes);
        Assert.Equal(body, File.ReadAllText(dest));
        Assert.False(File.Exists(dest + ".part"));
        Assert.Equal(5000, progress.Seen.Last());
    }

    [Fact]
    public async Task FingerprintsTheBytesSoAnUnchangedIfcIsRecognisedWithoutAnETag()
    {
        // The IFC download sends no ETag. The same bytes twice must produce the
        // same fingerprint, and one changed byte a different one.
        await using var same = FakeHttpServer.Always(FakeReply.Text("ISO-10303-21;").With("x-ifc-source", "stored"));
        await using var changed = FakeHttpServer.Always(FakeReply.Text("ISO-10303-21; "));

        var first = await JsonFetcher.DownloadToFileAsync(same.Url("/api/export/ifc-building/507f"), "tok-1", NewFilePath());
        var second = await JsonFetcher.DownloadToFileAsync(same.Url("/api/export/ifc-building/507f"), "tok-1", NewFilePath());
        var third = await JsonFetcher.DownloadToFileAsync(changed.Url("/api/export/ifc-building/507f"), "tok-1", NewFilePath());

        Assert.Equal(64, first.ContentHash!.Length);
        Assert.Equal(first.ContentHash, second.ContentHash);
        Assert.NotEqual(first.ContentHash, third.ContentHash);
        Assert.Equal(
            Convert.ToHexString(System.Security.Cryptography.SHA256.HashData("ISO-10303-21;"u8)).ToLowerInvariant(),
            first.ContentHash);
        Assert.Equal("stored", first.Source);   // which artifact answered
        Assert.Null(third.Source);
    }

    [Fact]
    public async Task SurvivesAServerThatSaysNothingAboutTheModel()
    {
        await using var server = FakeHttpServer.Always(FakeReply.Text("data"));
        var dest = NewFilePath();

        var result = await JsonFetcher.DownloadToFileAsync(server.Url("/x"), "tok-1", dest);

        Assert.Null(result.ETag);
        Assert.Null(result.SuggestedName);
        Assert.Null(result.PublishedAt);
        Assert.Equal(4, result.Bytes);
    }

    [Fact]
    public async Task AnUnquotedETagCostsTheOptimisationButNotThePull()
    {
        // ETag: genm-7 (no quotes) is not a valid entity tag, so nothing is
        // cached and the next pull is simply unconditional.
        await using var server = FakeHttpServer.Always(FakeReply.Text("data").With("ETag", "genm-7"));

        var result = await JsonFetcher.DownloadToFileAsync(server.Url("/x"), "tok-1", NewFilePath());

        Assert.Null(result.ETag);
        Assert.Equal(4, result.Bytes);
    }

    [Fact]
    public async Task ReplacesAnEarlierDownloadInOneMove()
    {
        await using var server = FakeHttpServer.Always(FakeReply.Text("the new model"));
        var dest = TestEnvironment.WriteFile(NewFilePath(), "the old model");

        await JsonFetcher.DownloadToFileAsync(server.Url("/x"), "tok-1", dest);

        Assert.Equal("the new model", File.ReadAllText(dest));
    }

    // ── Conditional pulls ───────────────────────────────────────────────────

    [Fact]
    public async Task AsksForNothingItAlreadyHas()
    {
        await using var server = new FakeHttpServer(request =>
            request.Header("If-None-Match") == "\"genm-7\""
                ? FakeReply.NotModified().With("ETag", "\"genm-7\"")
                : FakeReply.Text("fresh bytes"));
        var dest = TestEnvironment.WriteFile(NewFilePath(), "the copy we already converted");

        var result = await JsonFetcher.DownloadToFileAsync(
            server.Url("/api/export/revit-model/507f"), "tok-1", dest, ifNoneMatch: "\"genm-7\"");

        Assert.True(result.NotModified);
        Assert.Equal(0, result.Bytes);
        Assert.Equal("\"genm-7\"", result.ETag);
        Assert.Equal("the copy we already converted", File.ReadAllText(dest));
    }

    [Fact]
    public async Task RemembersTheETagItSentWhenA304RepeatsNothing()
    {
        await using var server = FakeHttpServer.Always(FakeReply.NotModified());

        var result = await JsonFetcher.DownloadToFileAsync(
            server.Url("/x"), "tok-1", NewFilePath(), ifNoneMatch: "\"genm-7\"");

        Assert.True(result.NotModified);
        Assert.Equal("\"genm-7\"", result.ETag);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task AsksUnconditionallyWhenThereIsNothingCached(string? etag)
    {
        await using var server = FakeHttpServer.Always(FakeReply.Text("fresh bytes"));

        await JsonFetcher.DownloadToFileAsync(server.Url("/x"), "tok-1", NewFilePath(), ifNoneMatch: etag);

        Assert.Null(server.LastRequest.Header("If-None-Match"));
    }

    [Fact]
    public async Task ARePullSendsTheCachedETagBackVerbatim()
    {
        await using var server = FakeHttpServer.Always(FakeReply.Text("fresh bytes"));

        await JsonFetcher.DownloadToFileAsync(
            server.Url("/x"), "tok-1", NewFilePath(), ifNoneMatch: "W/\"genm-7\"");

        Assert.Equal("W/\"genm-7\"", server.LastRequest.Header("If-None-Match"));
    }

    // ── What the user is told when it goes wrong ─────────────────────────────

    [Fact]
    public async Task ShowsTheServersOwnExplanation()
    {
        await using var server = FakeHttpServer.Always(FakeReply.Json(
            """{"error":"nothing_to_load","message":"Draw or import a building first."}""", 404, "Not Found"));

        var error = await Assert.ThrowsAsync<BimyFetchException>(
            () => JsonFetcher.DownloadToFileAsync(server.Url("/x"), "tok-1", NewFilePath()));

        Assert.Equal(HttpStatusCode.NotFound, error.StatusCode);
        Assert.Equal("Draw or import a building first.", error.ServerMessage);
        Assert.Equal("Draw or import a building first.", error.Message);
        // The raw body is what tells an empty project from an older API.
        Assert.Contains("nothing_to_load", error.RawBody);
    }

    [Fact]
    public async Task FallsBackToTheErrorCodeWhenThereIsNoMessage()
    {
        await using var server = FakeHttpServer.Always(
            FakeReply.Json("""{"error":"forbidden"}""", 403, "Forbidden"));

        var error = await Assert.ThrowsAsync<BimyFetchException>(
            () => JsonFetcher.DownloadToFileAsync(server.Url("/x"), "tok-1", NewFilePath()));

        Assert.Equal("forbidden", error.ServerMessage);
    }

    [Fact]
    public async Task DescribesTheStatusItselfWhenTheBodyIsNotJson()
    {
        await using var server = FakeHttpServer.Always(new FakeReply
        {
            Status = 502,
            Reason = "Bad Gateway",
            ContentType = "text/html",
            Body = Encoding.UTF8.GetBytes("<html><body>502 Bad Gateway</body></html>"),
        });

        var error = await Assert.ThrowsAsync<BimyFetchException>(
            () => JsonFetcher.DownloadToFileAsync(server.Url("/x"), "tok-1", NewFilePath()));

        Assert.Null(error.ServerMessage);
        Assert.Contains("502", error.Message);
        Assert.Contains("Bad Gateway", error.RawBody);
    }

    [Fact]
    public async Task LeavesNothingBehindWhenTheTransferDies()
    {
        await using var server = FakeHttpServer.Always(new FakeReply
        {
            ContentType = "application/octet-stream",
            Body = Encoding.UTF8.GetBytes(new string('x', 2048)),
            TruncateBody = true,
        });
        var dest = TestEnvironment.WriteFile(NewFilePath("model.ifc"), "the copy we already had");

        await Assert.ThrowsAnyAsync<Exception>(
            () => JsonFetcher.DownloadToFileAsync(server.Url("/x"), "tok-1", dest));

        // The half-downloaded model is gone, and the copy that worked is intact.
        Assert.False(File.Exists(dest + ".part"));
        Assert.Equal("the copy we already had", File.ReadAllText(dest));
    }

    [Fact]
    public async Task DoesNotWriteTheErrorBodyToTheModelFile()
    {
        await using var server = FakeHttpServer.Always(
            FakeReply.Json("""{"error":"nothing_to_load"}""", 404, "Not Found"));
        var dest = NewFilePath("model.ifc");

        await Assert.ThrowsAsync<BimyFetchException>(
            () => JsonFetcher.DownloadToFileAsync(server.Url("/x"), "tok-1", dest));

        Assert.False(File.Exists(dest));
        Assert.False(File.Exists(dest + ".part"));
    }
}
