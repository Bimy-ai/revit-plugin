using BimyRevit.Models;
using BimyRevit.Services;
using BimyRevit.UI;
using Xunit;

namespace BimyRevit.Tests;

public class ProjectRowsTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly Dictionary<string, PullCache.PullRecord> NoPulls = new();

    private static BimyProject Project(string? id, string? name = null, string? emoji = null, DateTimeOffset? updated = null)
        => new() { Id = id, Name = name, Emoji = emoji, UpdatedAt = updated };

    [Fact]
    public void DescribesAProject()
    {
        var rows = ProjectRows.Build(
            new[] { Project("507f1f77bcf86cd799439011", "Hillside House", "🏡", Now.AddHours(-3)) },
            NoPulls, Now);

        var row = Assert.Single(rows);
        Assert.Equal("507f1f77bcf86cd799439011", row.ProjectId);
        Assert.Equal("Hillside House", row.Name);
        Assert.Equal("🏡", row.Emoji);
        Assert.Equal("Edited 3 h ago  ·  507f1f77bcf86cd799439011", row.Subtitle);
    }

    [Fact]
    public void SaysWhenThisMachineLastPulledIt()
    {
        var pulls = new Dictionary<string, PullCache.PullRecord>
        {
            ["p1"] = new() { ProjectId = "p1", PulledAt = Now.AddDays(-3) },
        };

        var row = Assert.Single(ProjectRows.Build(new[] { Project("p1", "Tower", updated: Now.AddMinutes(-5)) }, pulls, Now));
        Assert.Equal("Edited 5 min ago  ·  pulled here 3 days ago  ·  p1", row.Subtitle);
    }

    [Fact]
    public void LeavesOutWhatItDoesNotKnow()
    {
        var row = Assert.Single(ProjectRows.Build(new[] { Project("p1", "Tower") }, NoPulls, Now));
        Assert.Equal("p1", row.Subtitle);
    }

    [Fact]
    public void FallsBackToAGenericEmojiAndName()
    {
        var row = Assert.Single(ProjectRows.Build(new[] { Project("p1", "  ", "  ") }, NoPulls, Now));
        Assert.Equal(ProjectRow.DefaultEmoji, row.Emoji);
        Assert.Equal("(untitled project)", row.Name);
    }

    [Fact]
    public void DropsProjectsThePullCouldNotAddress()
    {
        var rows = ProjectRows.Build(
            new[] { Project(null, "No id"), Project("   ", "Blank id"), Project("p1", "Fine") },
            NoPulls, Now);

        Assert.Equal(new[] { "p1" }, rows.Select(r => r.ProjectId));
    }

    [Fact]
    public void MakesTheSearchBoxCaseInsensitive()
    {
        var row = Assert.Single(ProjectRows.Build(new[] { Project("ABC123", "Hillside HOUSE") }, NoPulls, Now));

        Assert.Equal("hillside house abc123", row.SearchKey);
        Assert.Contains("house", row.SearchKey);     // what the box searches for
        Assert.Contains("abc123", row.SearchKey);
    }

    [Fact]
    public void KeepsTheServersNewestFirstOrder()
    {
        var rows = ProjectRows.Build(
            new[] { Project("p1", "First"), Project("p2", "Second"), Project("p3", "Third") },
            NoPulls, Now);

        Assert.Equal(new[] { "p1", "p2", "p3" }, rows.Select(r => r.ProjectId));
    }

    [Fact]
    public void HandlesAnEmptyWorkspace()
        => Assert.Empty(ProjectRows.Build(Array.Empty<BimyProject>(), NoPulls, Now));
}
