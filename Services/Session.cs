using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using BimyRevit.Models;

namespace BimyRevit.Services;

internal sealed class Session
{
    public BimyEnvironment Environment { get; init; }
    public string Token { get; init; } = string.Empty;
}

internal static class SessionStore
{
    private static readonly string _path = ResolvePath();
    // DPAPI entropy. This string is part of the on-disk format, not the assembly
    // name: change it and every already-saved token becomes undecryptable, which
    // silently signs everyone out on upgrade. It keeps its pre-rename value.
    private static readonly byte[] _entropy = Encoding.UTF8.GetBytes("RevitWallsPlugin.session.v1");

    private static readonly JsonSerializerOptions _json = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
    };

    public static Session? TryLoad()
    {
        try
        {
            if (!File.Exists(_path)) return null;

            var raw = File.ReadAllText(_path);
            if (string.IsNullOrWhiteSpace(raw)) return null;

            var record = JsonSerializer.Deserialize<PersistedSession>(raw, _json);
            if (record is null || string.IsNullOrWhiteSpace(record.EncryptedTokenBase64))
                return null;

            var protectedBytes = Convert.FromBase64String(record.EncryptedTokenBase64);
            var plain = ProtectedData.Unprotect(protectedBytes, _entropy, DataProtectionScope.CurrentUser);
            var token = Encoding.UTF8.GetString(plain);
            if (string.IsNullOrWhiteSpace(token)) return null;

            return new Session
            {
                Environment = record.Environment,
                Token = token,
            };
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not load session file: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    public static void Save(BimyEnvironment env, string token)
    {
        try
        {
            var protectedBytes = ProtectedData.Protect(
                Encoding.UTF8.GetBytes(token), _entropy, DataProtectionScope.CurrentUser);
            var record = new PersistedSession
            {
                Environment = env,
                EncryptedTokenBase64 = Convert.ToBase64String(protectedBytes),
            };
            File.WriteAllText(_path, JsonSerializer.Serialize(record, _json));
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not save session file: {ex.GetType().Name}: {ex.Message}");
        }
    }

    public static void Clear()
    {
        try
        {
            if (File.Exists(_path)) File.Delete(_path);
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not delete session file: {ex.GetType().Name}: {ex.Message}");
        }
    }

    // Historical name, from when the session lived next to the DLL and the
    // assembly was still called RevitWallsPlugin. On-disk format, not an
    // identifier: kept verbatim so upgrades from those builds still find it.
    internal const string LegacyFileName = "RevitWallsPlugin.session.json";

    // %LOCALAPPDATA%\BIMy\session.json. Older builds kept this next to the DLL,
    // which meant a plugin UPDATE (the installer replaces that folder) signed the
    // user out.
    private static string ResolvePath()
    {
        var path = BimyPaths.SessionFile;
        MigrateLegacy(path, Path.GetDirectoryName(Assembly.GetExecutingAssembly().Location));
        return path;
    }

    /// <summary>
    /// Carries a pre-1.1 session file from beside the DLL into
    /// <paramref name="path"/>, once, if there is one and nothing is there yet
    /// — the DPAPI blob is bound to the Windows user rather than the path, so it
    /// still decrypts. Returns true when a file was actually moved across.
    /// Never throws: failing to migrate costs one re-connect, failing loudly
    /// would cost the add-in its startup.
    /// </summary>
    internal static bool MigrateLegacy(string path, string? legacyDir)
    {
        try
        {
            if (File.Exists(path) || legacyDir is null) return false;
            var legacy = Path.Combine(legacyDir, LegacyFileName);
            if (!File.Exists(legacy)) return false;

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.Copy(legacy, path, overwrite: false);
            Log.Info($"Migrated saved session from {legacy}.");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Session migration skipped: {ex.GetType().Name}: {ex.Message}");
            return false;
        }
    }

    private sealed class PersistedSession
    {
        [JsonPropertyName("environment")]
        public BimyEnvironment Environment { get; set; }

        [JsonPropertyName("encryptedToken")]
        public string EncryptedTokenBase64 { get; set; } = string.Empty;
    }
}
