using System.IO;
using BimyRevit.Services;
using Xunit;

namespace BimyRevit.Tests;

[Collection(BimyDataCollection.Name)]
public class BimyPathsTests
{
    [Fact]
    public void KeepsEverythingItWritesInOneFolder()
    {
        // And, right now, in the test folder — proof the override the suite
        // depends on is actually in force.
        Assert.Equal(TestEnvironment.DataDir, BimyPaths.Root);
        Assert.True(Directory.Exists(BimyPaths.Root));

        foreach (var path in new[] { BimyPaths.SessionFile, BimyPaths.PullCacheFile, BimyPaths.LogFile, BimyPaths.ModelsRoot })
            Assert.StartsWith(BimyPaths.Root + Path.DirectorySeparatorChar, path);
    }

    [Fact]
    public void GivesEachProjectItsOwnScratchFolder()
    {
        var dir = BimyPaths.ModelDir("507f1f77bcf86cd799439011");

        Assert.True(Directory.Exists(dir));
        Assert.Equal("507f1f77bcf86cd799439011", Path.GetFileName(dir));
        Assert.StartsWith(BimyPaths.ModelsRoot, dir);
    }

    [Fact]
    public void NeverLetsAPastedIdEscapeTheModelsFolder()
    {
        var dir = BimyPaths.ModelDir("../../Windows/System32");

        Assert.StartsWith(BimyPaths.ModelsRoot + Path.DirectorySeparatorChar, dir);
        Assert.Equal(BimyPaths.ModelsRoot, Path.GetDirectoryName(dir));
    }

    // ── Sanitize ────────────────────────────────────────────────────────────

    [Theory]
    [InlineData("Hillside House", "Hillside House")]
    [InlineData("  Hillside House  ", "Hillside House")]
    [InlineData("Tower A/B", "Tower A_B")]
    [InlineData("What? Why: now*", "What_ Why_ now_")]
    [InlineData("C:\\Projects\\Tower", "C__Projects_Tower")]
    [InlineData("Проект «Дом»", "Проект «Дом»")]
    [InlineData("Haus 🏡", "Haus 🏡")]
    public void TurnsAProjectNameIntoAFileName(string name, string expected)
        => Assert.Equal(expected, BimyPaths.Sanitize(name));

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("...")]
    [InlineData(". . .")]
    public void HasSomethingToCallANamelessProject(string name)
        => Assert.Equal("untitled", BimyPaths.Sanitize(name));

    [Fact]
    public void DropsTrailingDotsAndSpacesWindowsWouldSwallow()
    {
        Assert.Equal("Tower", BimyPaths.Sanitize("Tower..."));
        Assert.Equal("Tower", BimyPaths.Sanitize("Tower "));
    }

    [Fact]
    public void KeepsALongNameShortEnoughToSave()
    {
        var name = new string('x', 400);
        var sanitized = BimyPaths.Sanitize(name);

        Assert.True(sanitized.Length <= 120, $"got {sanitized.Length} characters");
        // Documents\BIMy Models\<name> (2).rvt has to clear MAX_PATH.
        Assert.True(Path.Combine(BimyPaths.DefaultSaveRoot, sanitized + " (2).rvt").Length < 260);
    }

    [Theory]
    [InlineData("CON", "_CON")]
    [InlineData("nul", "_nul")]
    [InlineData("LPT1", "_LPT1")]
    [InlineData("con.rvt", "_con.rvt")]
    public void EscapesTheNamesWindowsReservesForDevices(string name, string expected)
        => Assert.Equal(expected, BimyPaths.Sanitize(name));

    [Theory]
    [InlineData("Control room")]
    [InlineData("Connex")]
    [InlineData("NULL island")]
    public void LeavesInnocentNamesThatMerelyStartLikeDevicesAlone(string name)
        => Assert.Equal(name, BimyPaths.Sanitize(name));
}
