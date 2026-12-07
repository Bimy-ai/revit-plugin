using BimyRevit.Services.Import;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// The rules that keep an unattended IFC import from either hanging on Revit's
/// "N errors must be addressed" dialog or giving up on a model it could have
/// saved. Revit restarts failure processing from the top after every fix, so
/// the same failure arrives again and again; what has to hold is that each one
/// escalates — resolve, then delete, then roll back — and that nothing loops
/// for ever.
/// </summary>
public class FailurePolicyTests
{
    private const string Key = "def-guid:101,102";

    [Fact]
    public void EscalatesOneFailureUntilItRunsOutOfMoves()
    {
        var policy = new FailurePolicy();

        Assert.Equal(FailureStep.ResolveThenDelete, policy.Next(Key));
        Assert.Equal(FailureStep.ResolveThenDelete, policy.Next(Key));
        Assert.Equal(FailureStep.DeleteOnly, policy.Next(Key));
        Assert.Equal(FailureStep.DeleteOnly, policy.Next(Key));
        Assert.Equal(FailureStep.GiveUp, policy.Next(Key));
        Assert.Equal(FailureStep.GiveUp, policy.Next(Key));
    }

    [Fact]
    public void CountsOneStubbornFailureOnce()
    {
        var policy = new FailurePolicy();
        for (var i = 0; i < 5; i++) policy.Next(Key);

        Assert.Equal(1, policy.ErrorsSeen);
        Assert.Equal(5, policy.AttemptsOn(Key));
    }

    [Fact]
    public void TracksEachFailureSeparately()
    {
        var policy = new FailurePolicy();
        policy.Next("a");
        policy.Next("a");
        policy.Next("a");

        // A different failure starts at the gentle end, however far gone 'a' is.
        Assert.Equal(FailureStep.ResolveThenDelete, policy.Next("b"));
        Assert.Equal(2, policy.ErrorsSeen);
    }

    [Fact]
    public void StopsAfterTooManyRoundsOfFixes()
    {
        var policy = new FailurePolicy();
        for (var i = 0; i < FailurePolicy.MaxErrorRounds; i++)
            Assert.False(policy.ExhaustedRounds());
        Assert.True(policy.ExhaustedRounds());
    }

    // ── What the user and the log are told ──────────────────────────────────

    [Fact]
    public void HasNothingToSayAboutACleanImport()
    {
        var policy = new FailurePolicy();
        Assert.Null(policy.UserSummary());
        Assert.Equal("Revit raised no warnings or errors.", policy.LogSummary(null));
    }

    [Fact]
    public void TalliesWarningsByKind()
    {
        var policy = new FailurePolicy();
        policy.NoteWarning("Line is too short");
        policy.NoteWarning("Line is too short");
        policy.NoteWarning("Room not enclosed");

        Assert.Equal(3, policy.WarningsDismissed);
        var summary = policy.UserSummary()!;
        Assert.Contains("3 warning(s) were dismissed", summary);
        // Most frequent kind first — the useful one to read.
        Assert.True(summary.IndexOf("2 × Line is too short", StringComparison.Ordinal)
                    < summary.IndexOf("1 × Room not enclosed", StringComparison.Ordinal));
    }

    [Fact]
    public void FoldsALongTailOfWarningKindsIntoACount()
    {
        var policy = new FailurePolicy();
        for (var i = 0; i < FailurePolicy.MaxWarningKinds + 3; i++) policy.NoteWarning($"kind {i}");

        var summary = policy.UserSummary()!;
        Assert.Equal(FailurePolicy.MaxWarningKinds, Occurrences(summary, " × kind "));
        Assert.Contains("… and 3 more kind(s)", summary);
    }

    [Fact]
    public void SpellsOutWhatRevitChangedInTheModel()
    {
        var policy = new FailurePolicy();
        policy.Next(Key);
        policy.NoteHandled(Key, "Can't keep elements joined", "unjoined the elements");

        var summary = policy.UserSummary()!;
        Assert.Contains("fixed them automatically", summary);
        Assert.Contains("1 × Can't keep elements joined — unjoined the elements", summary);
    }

    [Fact]
    public void ReportsAFailureThatOnlyYieldedOnALaterRound()
    {
        // The first round's resolution didn't stick; the second one deleted the
        // elements. Tallying per attempt used to drop this line entirely, and
        // the summary then claimed an error it never described.
        var policy = new FailurePolicy();
        policy.Next(Key);
        policy.Next(Key);
        policy.NoteHandled(Key, "Insert conflicts with joined Wall", "removed the failing element(s)");

        Assert.Contains("1 × Insert conflicts with joined Wall", policy.UserSummary());
    }

    [Fact]
    public void DoesNotCountTheSameFailureTwiceWhenItTakesTwoFixes()
    {
        var policy = new FailurePolicy();
        policy.Next(Key);
        policy.NoteHandled(Key, "Line is slightly off axis", "applied Revit's fix");
        policy.Next(Key);
        policy.NoteHandled(Key, "Line is slightly off axis", "removed the failing element(s)");

        var summary = policy.UserSummary()!;
        Assert.Contains("1 × Line is slightly off axis — applied Revit's fix", summary);
        Assert.DoesNotContain("removed the failing element(s)", summary);
        Assert.Equal(1, policy.ErrorsSeen);
    }

    [Fact]
    public void CountsTwoDistinctFailuresOfTheSameKindSeparately()
    {
        var policy = new FailurePolicy();
        policy.Next("guid:1");
        policy.NoteHandled("guid:1", "Can't keep elements joined", "unjoined the elements");
        policy.Next("guid:2");
        policy.NoteHandled("guid:2", "Can't keep elements joined", "unjoined the elements");

        Assert.Contains("2 × Can't keep elements joined", policy.UserSummary());
        Assert.Equal(2, policy.ErrorsSeen);
    }

    [Fact]
    public void PutsTheRollbackReasonInTheLogLine()
    {
        var policy = new FailurePolicy();
        policy.NoteWarning("Line is too short");
        policy.Next(Key);

        var line = policy.LogSummary("Elements have duplicate \"Number\" values");
        Assert.Contains("1 warning(s) dismissed", line);
        Assert.Contains("1 error(s) handled", line);
        Assert.Contains("ROLLED BACK on", line);
        Assert.EndsWith(".", line);
    }

    [Fact]
    public void SaysNothingToTheUserAboutAnErrorItNeverHadToFix()
    {
        // Seen, then rolled back without any fix applied: the retry's own
        // summary is what the user reads, not an empty "we fixed things" block.
        var policy = new FailurePolicy();
        policy.Next(Key);
        Assert.Null(policy.UserSummary());
    }

    private static int Occurrences(string haystack, string needle)
    {
        var count = 0;
        for (var at = haystack.IndexOf(needle, StringComparison.Ordinal); at >= 0;
             at = haystack.IndexOf(needle, at + needle.Length, StringComparison.Ordinal))
            count++;
        return count;
    }
}
