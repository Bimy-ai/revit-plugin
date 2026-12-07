using BimyRevit.Services;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// The expandable block that admits what a native build lost. The counts come
/// from two different vocabularies — the payload's lower-case `stats` and the
/// builder's display labels — so a renamed key on either side silently turns
/// this into "nothing to report", which is the one thing it must never say
/// falsely.
/// </summary>
public class PullSummaryTests
{
    private static Dictionary<string, int> Stats(int walls = 0, int floors = 0, int ceilings = 0, int roofs = 0)
        => new() { ["walls"] = walls, ["floors"] = floors, ["ceilings"] = ceilings, ["roofs"] = roofs };

    [Fact]
    public void SaysNothingWhenEverythingDeclaredWasBuilt()
        => Assert.Null(PullSummary.Detail(
            new Dictionary<string, int> { ["Walls"] = 12, ["Floors"] = 3 },
            Array.Empty<string>(),
            Stats(walls: 12, floors: 3)));

    [Fact]
    public void CountsWhatDidNotMakeIt()
    {
        var detail = PullSummary.Detail(
            new Dictionary<string, int> { ["Walls"] = 10 },
            Array.Empty<string>(),
            Stats(walls: 12));
        Assert.Equal("2 element(s) could not be built — see the log.", detail);
    }

    [Fact]
    public void AddsUpEveryComparableKind()
    {
        var detail = PullSummary.Detail(
            new Dictionary<string, int> { ["Walls"] = 1, ["Floors"] = 1, ["Ceilings"] = 1, ["Roofs"] = 1 },
            Array.Empty<string>(),
            Stats(walls: 2, floors: 2, ceilings: 2, roofs: 2));
        Assert.StartsWith("4 element(s)", detail);
    }

    [Fact]
    public void DoesNotCrowWhenMoreWasBuiltThanDeclared()
    {
        // Can happen honestly: one payload roof can arrive as several elements.
        Assert.Null(PullSummary.Detail(
            new Dictionary<string, int> { ["Roofs"] = 3 },
            Array.Empty<string>(),
            Stats(roofs: 1)));
    }

    [Fact]
    public void ListsTheWarnings()
    {
        var detail = PullSummary.Detail(
            new Dictionary<string, int>(),
            new[] { "Wall w1: degenerate curve — skipped.", "Room r2: Revit declined to place it." },
            Stats());
        Assert.Equal(
            "Warnings:\n · Wall w1: degenerate curve — skipped.\n · Room r2: Revit declined to place it.",
            detail);
    }

    [Fact]
    public void FoldsALongWarningListIntoACount()
    {
        var warnings = Enumerable.Range(1, PullSummary.MaxWarningLines + 5).Select(i => $"warning {i}").ToArray();
        var detail = PullSummary.Detail(new Dictionary<string, int>(), warnings, Stats())!;

        Assert.Contains($" · warning {PullSummary.MaxWarningLines}", detail);
        Assert.DoesNotContain($" · warning {PullSummary.MaxWarningLines + 1}\n", detail);
        Assert.Contains(" · …and 5 more (see the log).", detail);
    }

    [Fact]
    public void ReportsBothTheShortfallAndTheWarnings()
    {
        var detail = PullSummary.Detail(
            new Dictionary<string, int> { ["Walls"] = 1 },
            new[] { "Wall w2: degenerate curve — skipped." },
            Stats(walls: 2))!;
        var lines = detail.Split('\n');
        Assert.Equal("1 element(s) could not be built — see the log.", lines[0]);
        Assert.Equal("Warnings:", lines[1]);
    }

    [Fact]
    public void SurvivesAPayloadWithNoStatsAtAll()
        => Assert.Null(PullSummary.Detail(null, null, null));
}
