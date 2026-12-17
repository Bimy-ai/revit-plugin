namespace BimyRevit.Models;

public enum BimyEnvironment
{
    Production = 0,
    Sandbox = 1,
    Staging = 2,
    Demo = 3,
}

public static class BimyEnvironments
{
    public static readonly IReadOnlyList<BimyEnvironment> All = new[]
    {
        BimyEnvironment.Production,
        BimyEnvironment.Sandbox,
        BimyEnvironment.Staging,
        BimyEnvironment.Demo,
    };

    public const BimyEnvironment Default = BimyEnvironment.Production;

    public static string BaseUrl(BimyEnvironment env) => env switch
    {
        BimyEnvironment.Production => "https://bimy.app",
        BimyEnvironment.Sandbox    => "https://sandbox.bimy.dev",
        BimyEnvironment.Staging    => "https://staging.bimy.dev",
        BimyEnvironment.Demo       => "https://demo.bimy.app",
        _ => throw new ArgumentOutOfRangeException(nameof(env), env, null),
    };

    public static string DisplayName(BimyEnvironment env) => env switch
    {
        BimyEnvironment.Production => "Production",
        BimyEnvironment.Sandbox    => "Sandbox",
        BimyEnvironment.Staging    => "Staging",
        BimyEnvironment.Demo       => "Demo",
        _ => env.ToString(),
    };

    public static string AuthUrl(BimyEnvironment env) => BaseUrl(env) + "/api/auth";

    /// <summary>
    /// The PRIMARY pull: the project's parametric `bimy-revit-model/1` JSON,
    /// generated on demand from its drawings — the plugin turns it into native
    /// Revit elements. A project whose model is an imported IFC answers 409
    /// <c>revit_native_unavailable</c> (older deployments: a fallback marker,
    /// or a 404 for the route itself) and the pull continues at
    /// <see cref="ProjectIfcUrl"/>.
    /// </summary>
    public static string RevitModelUrl(BimyEnvironment env, string projectId)
        => $"{BaseUrl(env)}/api/export/revit-model/{projectId}";

    /// <summary>
    /// The project's model as an IFC file, for ANY project: an imported model
    /// is streamed back (the editor's own export of it while that is current,
    /// else the file as it was uploaded), a drawn one is generated on demand.
    /// This is BIMy's general IFC download — the route the web app's
    /// "Download IFC" uses — so it exists on every deployment, which the
    /// retired <c>/revit-ifc</c> publish route this add-in used to pull no
    /// longer does. Converted by Revit's own IFC importer.
    /// </summary>
    public static string ProjectIfcUrl(BimyEnvironment env, string projectId)
        => $"{BaseUrl(env)}/api/export/ifc-building/{projectId}";

    /// <summary>
    /// The workspace's projects, newest first, through the generic CRUD list
    /// every deployment serves. Used to fill the picker with real names instead
    /// of asking the user to paste a 24-character id.
    /// </summary>
    public static string ProjectsUrl(BimyEnvironment env, int limit = 200)
        => $"{BaseUrl(env)}/api/data?model=Project&sort=-_id&limit={limit}";

    /// <summary>The project's page in the BIMy web app — for "Open in BIMy".</summary>
    public static string ProjectWebUrl(BimyEnvironment env, string projectId)
        => $"{BaseUrl(env)}/projects/{projectId}";
}
