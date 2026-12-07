using System.IO;
using BimyRevit.Models;
using BimyRevit.Services;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// The saved API token. Two rules matter more than the round trip: the token is
/// never on disk in the clear, and nothing that goes wrong with the file is
/// allowed to throw — a corrupt session means "not connected", which the user
/// can fix in one dialog, where an exception at start-up means no ribbon at all.
/// </summary>
[Collection(BimyDataCollection.Name)]
public class SessionStoreTests : IDisposable
{
    private const string Token = "bimy_pat_6d1f4c9e8a2b47d5";

    public SessionStoreTests() => SessionStore.Clear();

    public void Dispose() => SessionStore.Clear();

    [Fact]
    public void RemembersTheEnvironmentAndTheToken()
    {
        SessionStore.Save(BimyEnvironment.Sandbox, Token);

        var session = SessionStore.TryLoad()!;
        Assert.Equal(BimyEnvironment.Sandbox, session.Environment);
        Assert.Equal(Token, session.Token);
    }

    [Fact]
    public void NeverWritesTheTokenInTheClear()
    {
        SessionStore.Save(BimyEnvironment.Production, Token);

        var raw = File.ReadAllText(BimyPaths.SessionFile);
        Assert.DoesNotContain(Token, raw);
        Assert.Contains("encryptedToken", raw);
    }

    [Fact]
    public void ForgetsEverythingOnDisconnect()
    {
        SessionStore.Save(BimyEnvironment.Production, Token);
        SessionStore.Clear();

        Assert.False(File.Exists(BimyPaths.SessionFile));
        Assert.Null(SessionStore.TryLoad());
    }

    [Fact]
    public void DisconnectingTwiceIsNotAnError()
    {
        SessionStore.Clear();
        SessionStore.Clear();
        Assert.Null(SessionStore.TryLoad());
    }

    [Fact]
    public void HasNoSessionBeforeTheFirstConnect()
        => Assert.Null(SessionStore.TryLoad());

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("{ not json")]
    [InlineData("""{"environment":1}""")]
    [InlineData("""{"environment":1,"encryptedToken":""}""")]
    [InlineData("""{"environment":1,"encryptedToken":"not base64 at all !!"}""")]
    [InlineData("""{"environment":1,"encryptedToken":"aGVsbG8gd29ybGQ="}""")]   // base64, but not a DPAPI blob
    public void ReadsAnUnusableSessionFileAsNotConnected(string content)
    {
        File.WriteAllText(BimyPaths.SessionFile, content);
        Assert.Null(SessionStore.TryLoad());
    }

    [Fact]
    public void StillSavesAfterAnUnusableFile()
    {
        File.WriteAllText(BimyPaths.SessionFile, "{ not json");
        SessionStore.Save(BimyEnvironment.Demo, Token);

        Assert.Equal(BimyEnvironment.Demo, SessionStore.TryLoad()!.Environment);
    }

    // ── The pre-1.1 location ────────────────────────────────────────────────

    [Fact]
    public void CarriesAPre11SessionAcrossAndStillDecryptsIt()
    {
        // Exactly the upgrade path: the old build left its file next to the DLL,
        // the installer then replaced that folder.
        SessionStore.Save(BimyEnvironment.Staging, Token);
        var legacyDir = TestEnvironment.NewTempDir("legacy");
        File.Move(BimyPaths.SessionFile, Path.Combine(legacyDir, SessionStore.LegacyFileName));

        Assert.True(SessionStore.MigrateLegacy(BimyPaths.SessionFile, legacyDir));

        var session = SessionStore.TryLoad()!;
        Assert.Equal(BimyEnvironment.Staging, session.Environment);
        Assert.Equal(Token, session.Token);
    }

    [Fact]
    public void NeverOverwritesTheCurrentSessionWithAnOldOne()
    {
        SessionStore.Save(BimyEnvironment.Production, Token);
        var legacyDir = TestEnvironment.NewTempDir("legacy");
        File.WriteAllText(Path.Combine(legacyDir, SessionStore.LegacyFileName), "{ stale }");

        Assert.False(SessionStore.MigrateLegacy(BimyPaths.SessionFile, legacyDir));
        Assert.Equal(Token, SessionStore.TryLoad()!.Token);
    }

    [Fact]
    public void HasNothingToMigrateForAFreshInstall()
    {
        Assert.False(SessionStore.MigrateLegacy(BimyPaths.SessionFile, TestEnvironment.NewTempDir("empty")));
        Assert.False(SessionStore.MigrateLegacy(BimyPaths.SessionFile, null));
        Assert.False(SessionStore.MigrateLegacy(BimyPaths.SessionFile, @"Z:\no\such\folder"));
    }
}
