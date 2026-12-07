using BimyRevit.Services;
using BimyRevit.UI;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// What a pulled model ends up being called. Four sources can answer, and the
/// name they settle on becomes the .rvt's file name, so the precedence is worth
/// stating: the name the user just read off the picker wins, and the last
/// resort still has to be a usable file name.
/// </summary>
public class PullUxTests
{
    private static PickResult Pick(string? name = null, string id = "507f1f77bcf86cd799439011")
        => new() { ProjectId = id, ProjectName = name };

    private static JsonFetcher.DownloadResult Download(string? suggested)
        => new() { SuggestedName = suggested };

    private static PullCache.PullRecord Cached(string? name)
        => new() { ProjectId = "507f1f77bcf86cd799439011", Name = name };

    [Fact]
    public void ThePickersNameWins()
        => Assert.Equal("Hillside House", PullUx.ResolveProjectName(
            Pick("Hillside House"), Download("Other.ifc"), Cached("Older"), "507f1f77bcf86cd799439011", "Payload"));

    [Fact]
    public void ThePickersNameIsTrimmed()
        => Assert.Equal("Hillside House", PullUx.ResolveProjectName(
            Pick("  Hillside House  "), null, null, "507f1f77bcf86cd799439011"));

    [Fact]
    public void TheServersSuggestedNameComesNextWithoutItsExtension()
        => Assert.Equal("Hillside House", PullUx.ResolveProjectName(
            Pick(), Download("Hillside House.ifc"), Cached("Older"), "507f1f77bcf86cd799439011", "Payload"));

    [Fact]
    public void ThePayloadsOwnNameComesAfterThat()
        => Assert.Equal("Payload name", PullUx.ResolveProjectName(
            Pick(), Download(null), Cached("Older"), "507f1f77bcf86cd799439011", "  Payload name  "));

    [Fact]
    public void TheLastPullsNameIsBetterThanNothing()
        => Assert.Equal("Older", PullUx.ResolveProjectName(
            Pick(), null, Cached("Older"), "507f1f77bcf86cd799439011"));

    [Fact]
    public void AndFailingEverythingTheIdIdentifiesIt()
        => Assert.Equal("BIMy model 507f1f77", PullUx.ResolveProjectName(
            Pick(), null, null, "507f1f77bcf86cd799439011"));

    [Fact]
    public void ASuspiciouslyShortIdStillProducesAName()
    {
        // Nothing stops a pasted id being short; a crash here would be a crash
        // in the middle of a pull.
        Assert.Equal("BIMy model abc", PullUx.ResolveProjectName(Pick(id: "abc"), null, null, "abc"));
        Assert.Equal("BIMy model ", PullUx.ResolveProjectName(Pick(id: ""), null, null, ""));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void BlankNamesDoNotCountAsAnswers(string? blank)
        => Assert.Equal("BIMy model 507f1f77", PullUx.ResolveProjectName(
            Pick(blank), Download(blank), Cached(blank), "507f1f77bcf86cd799439011", blank));

    // ── Progress text ───────────────────────────────────────────────────────

    [Theory]
    [InlineData(0, "0.0 MB")]
    [InlineData(500, "0.0 MB")]
    [InlineData(1024 * 1024, "1.0 MB")]
    [InlineData(1024 * 1024 * 3 / 2, "1.5 MB")]
    [InlineData(42L * 1024 * 1024, "42.0 MB")]
    public void ReportsProgressInMegabytes(long bytes, string expected)
    {
        using var culture = CultureScope.Invariant();
        Assert.Equal(expected, PullUx.Megabytes(bytes));
    }

    [Fact]
    public void ReportsProgressInTheUsersOwnNumberFormat()
    {
        using var culture = new CultureScope("de-DE");
        Assert.Equal("1,5 MB", PullUx.Megabytes(1024 * 1024 * 3 / 2));
    }
}
