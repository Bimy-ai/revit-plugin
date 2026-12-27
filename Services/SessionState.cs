using BimyRevit.Models;

namespace BimyRevit.Services;

internal static class SessionState
{
    private static readonly object _gate = new();
    private static Session? _session;
    private static BimyUser? _user;
    private static bool _saved;

    public static bool IsConnected
    {
        get { lock (_gate) return _session is not null && _user is not null; }
    }

    /// <summary>
    /// A session is saved on this machine and BIMy has not rejected it, though it
    /// may not be verified yet: BIMy could not be reached when Revit started. That
    /// is enough to offer "Load from BIMy", which verifies again before it pulls;
    /// greying the button out until Revit restarts would turn a brief outage into
    /// a broken add-in.
    /// </summary>
    public static bool HasSession
    {
        get { lock (_gate) return _saved; }
    }

    public static BimyUser? Current
    {
        get { lock (_gate) return _user; }
    }

    public static BimyEnvironment? Environment
    {
        get { lock (_gate) return _session?.Environment; }
    }

    public static string? Token
    {
        get { lock (_gate) return _session?.Token; }
    }

    public static void SetConnected(Session session, BimyUser user)
    {
        lock (_gate)
        {
            _session = session;
            _user = user;
            _saved = true;
        }
    }

    public static void Clear()
    {
        lock (_gate)
        {
            _session = null;
            _user = null;
            _saved = false;
        }
    }

    // Saved, but not verified this time: in memory nothing is connected yet.
    private static void Unverified()
    {
        lock (_gate)
        {
            _session = null;
            _user = null;
            _saved = true;
        }
    }

    /// <summary>
    /// Loads the persisted session (if any) and re-verifies it against the API.
    /// On success, populates in-memory state. When BIMy rejects the token, clears persisted +
    /// memory state; when BIMy cannot be reached or fails, keeps the session saved (HasSession).
    /// Returns true when the session is valid.
    /// </summary>
    public static async Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        var persisted = SessionStore.TryLoad();
        if (persisted is null)
        {
            Clear();
            return false;
        }

        try
        {
            var user = await BimyApi.VerifyAsync(persisted.Environment, persisted.Token, ct).ConfigureAwait(false);
            if (user is null)
            {
                SessionStore.Clear();
                Clear();
                return false;
            }

            SetConnected(persisted, user);
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn($"Session refresh failed: {ex.GetType().Name}: {ex.Message}");
            // Network error: keep the saved session and keep offering it; not connected for now.
            Unverified();
            return false;
        }
    }
}
