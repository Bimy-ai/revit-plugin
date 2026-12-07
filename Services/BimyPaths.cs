using System.IO;

namespace BimyRevit.Services;

/// <summary>
/// Where the add-in keeps everything it writes.
///
/// NOT next to the DLL. The installer can deploy machine-wide into
/// <c>%ProgramData%\Autodesk\Revit\Addins\&lt;year&gt;\BIMy\</c>, which a normal
/// user cannot write to — so a log, a saved session or a pull cache placed
/// beside the assembly silently vanishes for exactly the users who most need it
/// to work. Everything lives under <c>%LOCALAPPDATA%\BIMy</c> instead: writable
/// without elevation, per-Windows-user (which the DPAPI-encrypted token already
/// requires), and shared by every installed Revit year so connecting once in
/// Revit 2025 also connects Revit 2026.
/// </summary>
internal static class BimyPaths
{
    /// <summary>
    /// The environment variable that relocates everything below. Set by the
    /// unit tests so they never touch a developer's real session, pull cache or
    /// log; equally the escape hatch for a locked-down machine whose
    /// %LOCALAPPDATA% is redirected somewhere unusable.
    /// </summary>
    public const string RootOverrideVariable = "BIMY_DATA_DIR";

    /// <summary>%LOCALAPPDATA%\BIMy — created on first use.</summary>
    public static string Root { get; } = EnsureDir(ResolveRoot());

    /// <summary>Downloaded IFC + the converted .rvt, one folder per project.</summary>
    public static string ModelsRoot { get; } = EnsureDir(Path.Combine(Root, "models"));

    /// <summary>
    /// Where a pulled model lands by default: Documents\BIMy Models. A user's
    /// building belongs somewhere they can find it again, not in AppData.
    /// </summary>
    public static string DefaultSaveRoot { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "BIMy Models");

    public static string SessionFile => Path.Combine(Root, "session.json");
    public static string PullCacheFile => Path.Combine(Root, "pulls.json");
    public static string LogFile => Path.Combine(Root, "bimy.log");

    /// <summary>Scratch folder for one project's download (IFC + intermediate .rvt).</summary>
    public static string ModelDir(string projectId) => EnsureDir(Path.Combine(ModelsRoot, Sanitize(projectId)));

    /// <summary>
    /// A project name turned into something Windows will actually accept as a
    /// file name: forbidden characters replaced with '_', trailing dots and
    /// spaces trimmed (Windows drops them silently and then can't find the
    /// file), a length cap so a long name plus the save folder stays inside
    /// MAX_PATH, and the DOS device names escaped — "CON" or "NUL" as a project
    /// name would otherwise make SaveAs fail with a message about nothing.
    /// </summary>
    public static string Sanitize(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "untitled";
        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().ToCharArray();
        for (var i = 0; i < chars.Length; i++)
            if (Array.IndexOf(invalid, chars[i]) >= 0) chars[i] = '_';

        var cleaned = new string(chars).Trim('.', ' ');
        if (cleaned.Length > MaxNameLength) cleaned = cleaned[..MaxNameLength].TrimEnd('.', ' ');
        if (cleaned.Length == 0) return "untitled";

        // Reserved whatever follows: CON.rvt is as unusable as CON.
        var stem = cleaned.Split('.')[0];
        if (Array.Exists(ReservedNames, r => string.Equals(r, stem, StringComparison.OrdinalIgnoreCase)))
            cleaned = "_" + cleaned;
        return cleaned;
    }

    /// <summary>Long enough for any real project name, short enough that
    /// "Documents\BIMy Models\&lt;name&gt; (2).rvt" clears MAX_PATH.</summary>
    private const int MaxNameLength = 120;

    private static readonly string[] ReservedNames =
    {
        "CON", "PRN", "AUX", "NUL",
        "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9",
        "LPT1", "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
    };

    private static string ResolveRoot()
    {
        var overridden = Environment.GetEnvironmentVariable(RootOverrideVariable);
        if (!string.IsNullOrWhiteSpace(overridden))
        {
            try { return Path.GetFullPath(overridden); }
            catch { /* an unusable value must not break the add-in — use the real location */ }
        }
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BIMy");
    }

    private static string EnsureDir(string path)
    {
        try { Directory.CreateDirectory(path); } catch { /* best effort — callers all tolerate failure */ }
        return path;
    }
}
