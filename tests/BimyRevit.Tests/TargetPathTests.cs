using System.IO;
using BimyRevit.Services;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// Where a pull lands. The failure this code exists to prevent is silent and
/// expensive: overwriting a .rvt the user has been editing in Revit since the
/// last pull. The dialog itself needs Revit, but every decision around it — the
/// path a pull wants, the free name beside it, whether the file can be replaced
/// at all — is testable, and is what actually protects the work.
/// </summary>
public class TargetPathTests
{
    [Fact]
    public void PutsAFirstPullInTheDefaultFolderUnderTheProjectsName()
    {
        var root = TestEnvironment.NewTempDir("save-root");

        Assert.Equal(Path.Combine(root, "Hillside House.rvt"),
            TargetPath.Preferred("Hillside House", previousPath: null, saveRoot: root));
    }

    [Fact]
    public void SanitizesTheProjectNameOnTheWayToAFileName()
    {
        var root = TestEnvironment.NewTempDir("save-root");

        Assert.Equal(Path.Combine(root, "Tower A_B.rvt"),
            TargetPath.Preferred("Tower A/B", previousPath: null, saveRoot: root));
    }

    [Fact]
    public void KeepsPuttingARePulledProjectWhereTheUserFiledIt()
    {
        var elsewhere = TestEnvironment.NewTempDir("elsewhere");
        var previous = Path.Combine(elsewhere, "My name for it.rvt");

        Assert.Equal(previous,
            TargetPath.Preferred("Hillside House", previous, TestEnvironment.NewTempDir("save-root")));
    }

    [Fact]
    public void FallsBackToTheDefaultFolderWhenTheOldOneIsGone()
    {
        // A detached drive, a deleted folder, a path from another machine.
        var root = TestEnvironment.NewTempDir("save-root");
        var previous = Path.Combine(TestEnvironment.DataDir, "cases", "no-such-folder", "Old.rvt");

        Assert.Equal(Path.Combine(root, "Hillside House.rvt"),
            TargetPath.Preferred("Hillside House", previous, root));
    }

    [Theory]
    [InlineData("Old.rvt")]                 // no directory at all
    [InlineData("")]
    public void FallsBackForAPreviousPathThatIsNotUsable(string previous)
    {
        var root = TestEnvironment.NewTempDir("save-root");

        Assert.Equal(Path.Combine(root, "Hillside House.rvt"),
            TargetPath.Preferred("Hillside House", previous, root));
    }

    // ── Saving alongside ────────────────────────────────────────────────────

    [Fact]
    public void OffersTheFirstFreeNameBesideTheExistingFile()
    {
        var dir = TestEnvironment.NewTempDir("beside");
        TestEnvironment.WriteFile(Path.Combine(dir, "Tower.rvt"));

        Assert.Equal(Path.Combine(dir, "Tower (2).rvt"), TargetPath.NextFreePath(Path.Combine(dir, "Tower.rvt")));
    }

    [Fact]
    public void SkipsTheCopiesThatAreAlreadyThere()
    {
        var dir = TestEnvironment.NewTempDir("beside");
        foreach (var name in new[] { "Tower.rvt", "Tower (2).rvt", "Tower (3).rvt" })
            TestEnvironment.WriteFile(Path.Combine(dir, name));

        Assert.Equal(Path.Combine(dir, "Tower (4).rvt"), TargetPath.NextFreePath(Path.Combine(dir, "Tower.rvt")));
    }

    [Fact]
    public void DoesNotCompoundTheSuffix()
    {
        // From "Tower (2).rvt" the next copy is "Tower (3).rvt", never
        // "Tower (2) (2).rvt".
        var dir = TestEnvironment.NewTempDir("beside");
        TestEnvironment.WriteFile(Path.Combine(dir, "Tower.rvt"));
        TestEnvironment.WriteFile(Path.Combine(dir, "Tower (2).rvt"));

        Assert.Equal(Path.Combine(dir, "Tower (3).rvt"), TargetPath.NextFreePath(Path.Combine(dir, "Tower (2).rvt")));
    }

    [Fact]
    public void KeepsTheFolderTheExtensionAndANameWithItsOwnBrackets()
    {
        var dir = TestEnvironment.NewTempDir("beside");
        var path = Path.Combine(dir, "Tower (east wing).rvt");
        TestEnvironment.WriteFile(path);

        Assert.Equal(Path.Combine(dir, "Tower (east wing) (2).rvt"), TargetPath.NextFreePath(path));
    }

    [Fact]
    public void NamesAFreePathEvenWhenNothingIsThereYet()
    {
        var dir = TestEnvironment.NewTempDir("beside");
        Assert.Equal(Path.Combine(dir, "Tower (2).rvt"), TargetPath.NextFreePath(Path.Combine(dir, "Tower.rvt")));
    }

    // ── Can it be replaced at all? ──────────────────────────────────────────

    [Fact]
    public void SeesAFreeFileAsReplaceable()
    {
        var path = TestEnvironment.WriteFile(Path.Combine(TestEnvironment.NewTempDir("lock"), "Tower.rvt"));
        Assert.False(TargetPath.IsLocked(path));
    }

    [Fact]
    public void SeesAFileOpenInAnotherProcessAsUnreplaceable()
    {
        // What Revit does to the .rvt the user still has open.
        var path = TestEnvironment.WriteFile(Path.Combine(TestEnvironment.NewTempDir("lock"), "Tower.rvt"));
        using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        Assert.True(TargetPath.IsLocked(path));
    }

    [Fact]
    public void SeesAFileSharedForReadingOnlyAsUnreplaceable()
    {
        var path = TestEnvironment.WriteFile(Path.Combine(TestEnvironment.NewTempDir("lock"), "Tower.rvt"));
        using var held = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);

        Assert.True(TargetPath.IsLocked(path));
    }

    [Fact]
    public void SeesAReadOnlyFileAsUnreplaceable()
    {
        var path = TestEnvironment.WriteFile(Path.Combine(TestEnvironment.NewTempDir("lock"), "Tower.rvt"));
        File.SetAttributes(path, FileAttributes.ReadOnly);
        try
        {
            Assert.True(TargetPath.IsLocked(path));
        }
        finally
        {
            File.SetAttributes(path, FileAttributes.Normal);
        }
    }

    [Fact]
    public void TheNameOfferedBesideALockedFileIsItselfFree()
    {
        var dir = TestEnvironment.NewTempDir("lock");
        var path = TestEnvironment.WriteFile(Path.Combine(dir, "Tower.rvt"));
        using var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);

        var beside = TargetPath.NextFreePath(path);
        Assert.False(File.Exists(beside));
        Assert.NotEqual(path, beside);
    }
}
