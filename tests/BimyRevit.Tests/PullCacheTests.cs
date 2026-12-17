using System.IO;
using BimyRevit.Models;
using BimyRevit.Services;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// The record of what this machine already pulled. Two user-visible behaviours
/// rest on it — a re-pull of an unchanged model costs one round trip instead of
/// a download and a conversion, and the picker opens on the project you pulled
/// last — and both are per environment, because the same project id exists in
/// production and in sandbox.
/// </summary>
[Collection(BimyDataCollection.Name)]
public class PullCacheTests : IDisposable
{
    private const string Id = "507f1f77bcf86cd799439011";
    private const string OtherId = "607f1f77bcf86cd799439022";

    public PullCacheTests() => Forget();

    public void Dispose() => Forget();

    private static void Forget()
    {
        try { File.Delete(BimyPaths.PullCacheFile); } catch { /* not there */ }
    }

    private static PullCache.PullRecord Record(string id = Id, string? name = "Hillside House",
        string? etag = "\"genm-7\"", string? rvt = null) =>
        new() { ProjectId = id, Name = name, ETag = etag, PublishedAt = "2026-12-01T09:30:00.000Z", RvtPath = rvt };

    [Fact]
    public void RemembersWhatAPullKnew()
    {
        PullCache.Save(BimyEnvironment.Production, Record(rvt: @"C:\Models\Hillside House.rvt"));

        var saved = PullCache.Get(BimyEnvironment.Production, Id)!;
        Assert.Equal(Id, saved.ProjectId);
        Assert.Equal("Hillside House", saved.Name);
        Assert.Equal("\"genm-7\"", saved.ETag);
        Assert.Equal("2026-12-01T09:30:00.000Z", saved.PublishedAt);
        Assert.Equal(@"C:\Models\Hillside House.rvt", saved.RvtPath);
    }

    [Fact]
    public void RemembersTheFingerprintOfAnIfcPull()
    {
        // An imported model comes down a route with no ETag; the fingerprint
        // of its bytes is what says "unchanged" next time.
        var record = Record(etag: null, rvt: @"C:\Models\Tower.rvt");
        record.ContentHash = "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08";
        PullCache.Save(BimyEnvironment.Production, record);

        var saved = PullCache.Get(BimyEnvironment.Production, Id)!;
        Assert.Equal(record.ContentHash, saved.ContentHash);
        Assert.Null(saved.ETag);
    }

    [Fact]
    public void ARecordFromBeforeFingerprintsStillReads()
    {
        File.WriteAllText(BimyPaths.PullCacheFile,
            """{"lastProjectId":{},"pulls":{"production:507f1f77bcf86cd799439011":{"projectId":"507f1f77bcf86cd799439011","name":"Old","etag":"\"genm-1\""}}}""");

        var saved = PullCache.Get(BimyEnvironment.Production, Id)!;
        Assert.Equal("Old", saved.Name);
        Assert.Null(saved.ContentHash);
    }

    [Fact]
    public void KnowsNothingAboutAProjectItHasNeverPulled()
        => Assert.Null(PullCache.Get(BimyEnvironment.Production, Id));

    [Fact]
    public void StampsWhenThePullHappened()
    {
        var before = DateTimeOffset.Now.AddSeconds(-1);
        PullCache.Save(BimyEnvironment.Production, Record());

        var pulledAt = PullCache.Get(BimyEnvironment.Production, Id)!.PulledAt;
        Assert.NotNull(pulledAt);
        Assert.InRange(pulledAt!.Value, before, DateTimeOffset.Now.AddSeconds(1));
    }

    [Fact]
    public void KeepsEnvironmentsApart()
    {
        PullCache.Save(BimyEnvironment.Production, Record(name: "Production copy"));
        PullCache.Save(BimyEnvironment.Sandbox, Record(name: "Sandbox copy"));

        Assert.Equal("Production copy", PullCache.Get(BimyEnvironment.Production, Id)!.Name);
        Assert.Equal("Sandbox copy", PullCache.Get(BimyEnvironment.Sandbox, Id)!.Name);
        Assert.Null(PullCache.Get(BimyEnvironment.Staging, Id));
    }

    [Fact]
    public void ReplacesTheRecordRatherThanAccumulatingThem()
    {
        PullCache.Save(BimyEnvironment.Production, Record(etag: "\"genm-7\""));
        PullCache.Save(BimyEnvironment.Production, Record(etag: "\"genm-8\""));

        Assert.Equal("\"genm-8\"", PullCache.Get(BimyEnvironment.Production, Id)!.ETag);
        Assert.Single(PullCache.GetAll(BimyEnvironment.Production));
    }

    [Fact]
    public void HandsThePickerOneLookupForTheWholeList()
    {
        PullCache.Save(BimyEnvironment.Production, Record(id: Id));
        PullCache.Save(BimyEnvironment.Production, Record(id: OtherId, name: "Tower"));
        PullCache.Save(BimyEnvironment.Sandbox, Record(id: Id, name: "Sandbox copy"));

        var all = PullCache.GetAll(BimyEnvironment.Production);

        Assert.Equal(2, all.Count);
        Assert.Equal("Tower", all[OtherId].Name);
        Assert.True(all.ContainsKey(Id));
    }

    [Fact]
    public void RemembersTheProjectPulledLastPerEnvironment()
    {
        PullCache.Save(BimyEnvironment.Production, Record(id: Id));
        PullCache.Save(BimyEnvironment.Production, Record(id: OtherId));
        PullCache.RememberProjectId(BimyEnvironment.Sandbox, Id);

        Assert.Equal(OtherId, PullCache.LastProjectId(BimyEnvironment.Production));
        Assert.Equal(Id, PullCache.LastProjectId(BimyEnvironment.Sandbox));
        Assert.Null(PullCache.LastProjectId(BimyEnvironment.Demo));
    }

    [Fact]
    public void RemembersAPastedIdEvenWhenThePullNeverFinished()
    {
        // The picker writes this before the pull starts, so the next run opens
        // on the same project whatever happened to the download.
        PullCache.RememberProjectId(BimyEnvironment.Production, Id);

        Assert.Equal(Id, PullCache.LastProjectId(BimyEnvironment.Production));
        Assert.Null(PullCache.Get(BimyEnvironment.Production, Id));
    }

    // ── The local copy ──────────────────────────────────────────────────────

    [Fact]
    public void KnowsWhetherTheSavedRevitFileIsStillThere()
    {
        var dir = TestEnvironment.NewTempDir("rvt");
        var rvt = TestEnvironment.WriteFile(Path.Combine(dir, "Hillside House.rvt"), "not really a model");

        Assert.True(new PullCache.PullRecord { RvtPath = rvt }.HasLocalCopy);
        Assert.False(new PullCache.PullRecord { RvtPath = Path.Combine(dir, "deleted.rvt") }.HasLocalCopy);
        Assert.False(new PullCache.PullRecord { RvtPath = null }.HasLocalCopy);
        Assert.False(new PullCache.PullRecord { RvtPath = "   " }.HasLocalCopy);
    }

    // ── Degrading, not failing ──────────────────────────────────────────────

    [Fact]
    public void StartsFreshFromACorruptCacheInsteadOfFailingThePull()
    {
        File.WriteAllText(BimyPaths.PullCacheFile, "{ this is not json");

        Assert.Null(PullCache.Get(BimyEnvironment.Production, Id));
        Assert.Empty(PullCache.GetAll(BimyEnvironment.Production));
        Assert.Null(PullCache.LastProjectId(BimyEnvironment.Production));

        // And writing over it works, so one bad write isn't permanent.
        PullCache.Save(BimyEnvironment.Production, Record());
        Assert.NotNull(PullCache.Get(BimyEnvironment.Production, Id));
    }

    [Fact]
    public void StartsFreshFromAnEmptyCacheFile()
    {
        File.WriteAllText(BimyPaths.PullCacheFile, "");
        Assert.Null(PullCache.Get(BimyEnvironment.Production, Id));
    }

    [Fact]
    public void ReadsACacheWrittenByAnOlderBuild()
    {
        // No "name", no "pulledAt", an unknown field, and a record whose own
        // projectId is missing: the key still identifies the project.
        File.WriteAllText(BimyPaths.PullCacheFile, """
            {
              "lastProjectId": { "production": "507f1f77bcf86cd799439011" },
              "pulls": {
                "production:507f1f77bcf86cd799439011": {
                  "etag": "\"ifc-3\"", "rvtPath": "C:\\Models\\Old.rvt", "somethingNew": 7
                }
              }
            }
            """);

        var record = PullCache.Get(BimyEnvironment.Production, Id)!;
        Assert.Equal("\"ifc-3\"", record.ETag);
        Assert.Equal(@"C:\Models\Old.rvt", record.RvtPath);
        Assert.Null(record.Name);

        // GetAll has to recover the id from the key when the record omits it.
        Assert.Equal(new[] { Id }, PullCache.GetAll(BimyEnvironment.Production).Keys);
        Assert.Equal(Id, PullCache.LastProjectId(BimyEnvironment.Production));
    }
}
