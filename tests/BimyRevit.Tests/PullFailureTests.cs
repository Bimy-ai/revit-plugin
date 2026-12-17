using System.IO;
using BimyRevit.Services;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// What a failed pull tells the user. Four different things can go wrong and
/// each has a different remedy, so the message has to say which one it was:
/// "could not load the model" sends someone with a full disk to check their
/// network cable.
/// </summary>
public class PullFailureTests
{
    [Fact]
    public void ADownloadFailureBlamesTheConnectionAndSaysNothingChanged()
    {
        var text = PullFailure.Describe(PullStage.Download, "No such host is known. (bimy.app:443)");

        Assert.StartsWith("Could not download the model from BIMy: No such host is known.", text);
        Assert.Contains("Nothing was changed on this machine", text);
    }

    [Fact]
    public void AnUnreadableFileIsNotCalledADownloadFailure()
    {
        var text = PullFailure.Describe(PullStage.Read, "The IFC file is empty — it has a header and no model.");

        Assert.StartsWith("BIMy returned the model, but it cannot be imported:", text);
        Assert.DoesNotContain("connection", text);
    }

    [Fact]
    public void AConversionFailureSaysTheDownloadIsFineAndWhereItIs()
    {
        var text = PullFailure.Describe(PullStage.Convert, "Revit reported an error it could not recover from",
            @"C:\Users\a\AppData\Local\BIMy\models\507f\model.ifc");

        Assert.StartsWith("Revit could not convert the model:", text);
        Assert.Contains(@"models\507f\model.ifc", text);
        Assert.Contains("Status & log", text);
    }

    [Fact]
    public void ASaveFailurePointsAtTheDisk()
    {
        var text = PullFailure.Describe(PullStage.Save, "There is not enough space on the disk.");

        Assert.StartsWith("The model was converted, but saving it failed:", text);
        Assert.Contains("free space", text);
    }

    [Theory]
    [InlineData("Download")]
    [InlineData("Read")]
    [InlineData("Convert")]
    [InlineData("Save")]
    public void ACauseNobodyGaveStillReadsAsASentence(string stage)
        => Assert.Contains("no further detail was given", PullFailure.Describe(Enum.Parse<PullStage>(stage), "  "));

    [Fact]
    public void TheStageTravelsWithTheException()
    {
        var inner = new IOException("disk full");
        var ex = new PullStageException(PullStage.Save, "disk full", inner);

        Assert.Equal(PullStage.Save, ex.Stage);
        Assert.Same(inner, ex.InnerException);
    }
}
