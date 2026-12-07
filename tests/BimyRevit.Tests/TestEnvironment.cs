using System.IO;
using System.Runtime.CompilerServices;
using BimyRevit.Services;

namespace BimyRevit.Tests;

/// <summary>
/// The add-in keeps its session, pull cache and log in one folder, resolved
/// once per process from %LOCALAPPDATA% (see <see cref="BimyPaths"/>). A test
/// run that used the real one would read — and overwrite — a developer's own
/// saved token and pull history, so this points the add-in at a scratch folder
/// before any of its code is touched, and takes the folder away again on exit.
///
/// A module initializer is the only hook early enough: BimyPaths latches its
/// root in a static initializer the first time anything asks for a path.
/// </summary>
internal static class TestEnvironment
{
    /// <summary>The scratch stand-in for %LOCALAPPDATA%\BIMy.</summary>
    public static string DataDir { get; private set; } = string.Empty;

    [ModuleInitializer]
    internal static void Init()
    {
        DataDir = Path.Combine(Path.GetTempPath(), "bimy-revit-tests", $"p{Environment.ProcessId}");
        Directory.CreateDirectory(DataDir);
        Environment.SetEnvironmentVariable(BimyPaths.RootOverrideVariable, DataDir);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => Discard(DataDir);
    }

    /// <summary>A fresh empty directory of its own for one test.</summary>
    public static string NewTempDir(string hint)
    {
        var path = Path.Combine(DataDir, "cases", $"{hint}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    /// <summary>Writes a file, creating its directory — the usual "arrange" step.</summary>
    public static string WriteFile(string path, string content = "")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    private static void Discard(string path)
    {
        try { Directory.Delete(path, recursive: true); }
        catch { /* a leftover temp folder is not worth failing a test run over */ }
    }
}
