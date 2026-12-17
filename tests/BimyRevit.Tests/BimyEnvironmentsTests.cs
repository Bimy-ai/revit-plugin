using BimyRevit.Models;
using Xunit;

namespace BimyRevit.Tests;

/// <summary>
/// Every URL the add-in calls. The one that matters most is the enumeration
/// sweep: adding an environment without teaching <c>BaseUrl</c> about it throws
/// at the moment a user picks it in the token dialog.
/// </summary>
public class BimyEnvironmentsTests
{
    public static TheoryData<BimyEnvironment> EveryEnvironment()
    {
        var data = new TheoryData<BimyEnvironment>();
        foreach (var env in Enum.GetValues<BimyEnvironment>()) data.Add(env);
        return data;
    }

    [Theory]
    [MemberData(nameof(EveryEnvironment))]
    public void EveryEnvironmentIsFullyDescribed(BimyEnvironment env)
    {
        var baseUrl = BimyEnvironments.BaseUrl(env);
        Assert.StartsWith("https://", baseUrl);
        Assert.DoesNotContain(" ", baseUrl);
        // No trailing slash: every route below concatenates "/api/…" onto it.
        Assert.False(baseUrl.EndsWith('/'));
        Assert.False(string.IsNullOrWhiteSpace(BimyEnvironments.DisplayName(env)));
        Assert.Contains(env, BimyEnvironments.All);
    }

    [Fact]
    public void ListsEveryEnvironmentForThePicker()
        => Assert.Equal(Enum.GetValues<BimyEnvironment>().Length, BimyEnvironments.All.Count);

    [Fact]
    public void DefaultsToProduction()
        => Assert.Equal(BimyEnvironment.Production, BimyEnvironments.Default);

    [Fact]
    public void BuildsTheRoutesTheReadmeDocuments()
    {
        const string id = "507f1f77bcf86cd799439011";
        Assert.Equal("https://bimy.app/api/auth", BimyEnvironments.AuthUrl(BimyEnvironment.Production));
        Assert.Equal($"https://bimy.app/api/export/revit-model/{id}",
            BimyEnvironments.RevitModelUrl(BimyEnvironment.Production, id));
        // BIMy's general IFC download — the route that serves an imported
        // model. `/revit-ifc`, which this used to be, no longer exists.
        Assert.Equal($"https://sandbox.bimy.dev/api/export/ifc-building/{id}",
            BimyEnvironments.ProjectIfcUrl(BimyEnvironment.Sandbox, id));
        Assert.Equal("https://staging.bimy.dev/api/data?model=Project&sort=-_id&limit=200",
            BimyEnvironments.ProjectsUrl(BimyEnvironment.Staging));
        Assert.Equal($"https://demo.bimy.app/projects/{id}",
            BimyEnvironments.ProjectWebUrl(BimyEnvironment.Demo, id));
    }
}
