using System.Text.Json;
using BimyRevit.Models;
using BimyRevit.Services;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// What <c>GET /api/auth</c> is allowed to look like. The route answers two
/// shapes — a nested <c>{ user: … }</c> from the session flow and a flat user
/// document from the API-token flow — and the add-in reads "no recognisable
/// user" as a rejected token, which deletes the saved session. Both halves of
/// that deserve pinning.
/// </summary>
public class AuthResponseTests
{
    private static BimyUser? Extract(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return BimyApi.ExtractUser(doc.RootElement);
    }

    [Fact]
    public void ReadsANestedUser()
    {
        var user = Extract("""
            {"user":{"_id":"507f1f77bcf86cd799439011","email":"a@bimy.app","workspaceName":"Studio"}}
            """);

        Assert.Equal("507f1f77bcf86cd799439011", user!.Id);
        Assert.Equal("a@bimy.app", user.DisplayLabel);
        Assert.Equal("Studio", user.WorkspaceName);
    }

    [Fact]
    public void ReadsAFlatUser()
        => Assert.Equal("507f1f77bcf86cd799439011",
            Extract("""{"_id":"507f1f77bcf86cd799439011","email":"a@bimy.app"}""")!.Id);

    [Fact]
    public void ReadsTheApiTokenFlowsUserIdField()
        => Assert.Equal("u-9", Extract("""{"userId":"u-9","role":"owner"}""")!.Id);

    [Fact]
    public void ReadsAUserKnownOnlyByEmail()
    {
        var user = Extract("""{"email":"a@bimy.app"}""");
        Assert.Null(user!.Id);
        Assert.Equal("a@bimy.app", user.DisplayLabel);
    }

    [Fact]
    public void PrefersTheTokenFlowsIdWhenAResponseCarriesSeveral()
        => Assert.Equal("u-9", Extract("""{"userId":"u-9","_id":"mongo","id":"plain"}""")!.Id);

    [Fact]
    public void FallsBackThroughTheIdFieldsInOrder()
    {
        Assert.Equal("mongo", Extract("""{"_id":"mongo","id":"plain"}""")!.Id);
        Assert.Equal("plain", Extract("""{"id":"plain"}""")!.Id);
    }

    [Theory]
    [InlineData("""{"ok":true}""")]
    [InlineData("""{"user":null}""")]
    [InlineData("""{"user":"a@bimy.app"}""")]
    [InlineData("[]")]
    [InlineData("\"signed in\"")]
    [InlineData("null")]
    public void FindsNoUserInSomethingThatIsNotOne(string json)
        => Assert.Null(Extract(json));

    [Fact]
    public void NamesTheUserByEmailFirstThenNameThenId()
    {
        Assert.Equal("a@bimy.app", new BimyUser { Email = "a@bimy.app", Name = "Alex" }.DisplayLabel);
        Assert.Equal("Alex", new BimyUser { Name = "Alex", UserId = "u-9" }.DisplayLabel);
        Assert.Equal("u-9", new BimyUser { UserId = "u-9" }.DisplayLabel);
        Assert.Equal("unknown", new BimyUser().DisplayLabel);
    }

    [Fact]
    public void DoesNotTakeABlankEmailAsALabel()
        => Assert.Equal("Alex", new BimyUser { Email = "   ", Name = "Alex" }.DisplayLabel);

    // ── The project list ────────────────────────────────────────────────────

    [Fact]
    public void ReadsAProjectRow()
    {
        var project = JsonSerializer.Deserialize<BimyProject>("""
            {"_id":"507f1f77bcf86cd799439011","name":"Hillside House","emoji":"🏡",
             "updatedAt":"2026-12-01T09:30:00.000Z","createdAt":"2026-01-01T09:30:00.000Z"}
            """)!;

        Assert.Equal("507f1f77bcf86cd799439011", project.Id);
        Assert.Equal("Hillside House", project.DisplayName);
        Assert.Equal("🏡", project.Emoji);
        Assert.Equal(project.UpdatedAt, project.Touched);
    }

    [Fact]
    public void FallsBackToTheCreationTimeWhenAProjectWasNeverEdited()
    {
        var project = JsonSerializer.Deserialize<BimyProject>(
            """{"_id":"abc","createdAt":"2026-01-01T09:30:00.000Z"}""")!;

        Assert.Equal(project.CreatedAt, project.Touched);
        Assert.Equal("(untitled project)", project.DisplayName);
    }

    [Fact]
    public void HasNoTimestampToShowForAProjectWithNeither()
        => Assert.Null(JsonSerializer.Deserialize<BimyProject>("""{"_id":"abc"}""")!.Touched);
}
