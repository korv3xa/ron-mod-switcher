using DiscordRPC;
using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

public sealed record DiscordPresenceState(
    bool ShouldDisplay,
    string Details,
    string State);

public interface IDiscordPresenceService : IDisposable
{
    void UpdateFromSnapshot(WorkspaceSnapshot snapshot);
    void ClearPresence();
    void EnsureConnectedAndSynced();
}

public sealed class NullDiscordPresenceService : IDiscordPresenceService
{
    public void UpdateFromSnapshot(WorkspaceSnapshot snapshot) { }
    public void ClearPresence() { }
    public void EnsureConnectedAndSynced() { }
    public void Dispose() { }
}

public sealed class DiscordRichPresenceService : IDiscordPresenceService
{
    public const string DiscordClientId = "1578862730180563036";

    private readonly object _lock = new();
    private readonly Timestamps _startTimestamp = Timestamps.Now;
    private readonly string _logPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "VosienStudio",
        "RoNModSwitcher",
        "discord-rpc.log");

    private DiscordRpcClient? _client;
    private RichPresence? _pendingPresence;
    private string? _lastSignature;
    private DateTime _lastReconnectAttemptUtc = DateTime.MinValue;
    private bool _isReady;
    private bool _disposed;

    public static DiscordPresenceState BuildPresenceState(WorkspaceSnapshot snapshot)
    {
        if (snapshot is null || !snapshot.Settings.EnableDiscordRpc)
        {
            return new DiscordPresenceState(false, string.Empty, string.Empty);
        }

        bool isVanilla = snapshot.ModSummary?.WorkspaceMode is WorkspaceMode.Vanilla or WorkspaceMode.Clean;
        var activeProfile = snapshot.Profiles?.FirstOrDefault(p =>
            string.Equals(p.Id, snapshot.Settings.ActiveProfileId, StringComparison.OrdinalIgnoreCase));
        var profileName = !string.IsNullOrWhiteSpace(activeProfile?.Name) ? activeProfile.Name : "Solo";
        int activeModCount = snapshot.ModSummary?.ActivePakCount ?? 0;

        if (snapshot.GameRunning)
        {
            string playingState = isVanilla
                ? "Vanilla Mode (Clean)"
                : $"{profileName} · {activeModCount} Active Mods";
            return new DiscordPresenceState(true, "Playing Ready or Not (VMM)", playingState);
        }

        bool isDownloading = snapshot.DownloadProgress?.State is DownloadState.Downloading or DownloadState.Installing;
        string details = isDownloading ? "Downloading from Nexus Mods..." : "Managing Ready or Not";
        string state = isVanilla
            ? "Vanilla Mode (Clean)"
            : $"Profile: {profileName} · {activeModCount} Mods";

        return new DiscordPresenceState(true, details, state);
    }

    public void UpdateFromSnapshot(WorkspaceSnapshot snapshot)
    {
        var desired = BuildPresenceState(snapshot);
        lock (_lock)
        {
            if (_disposed) return;

            if (!desired.ShouldDisplay)
            {
                if (_lastSignature != "CLEARED")
                {
                    _lastSignature = "CLEARED";
                    var reason = !snapshot.Settings.EnableDiscordRpc ? "DisabledInSettings" : "GameRunning";
                    TryClearClient(reason);
                }
                return;
            }

            var sig = $"{desired.Details}|{desired.State}";
            if (string.Equals(_lastSignature, sig, StringComparison.Ordinal))
                return;

            _lastSignature = sig;
            TrySetPresence(desired.Details, desired.State);
        }
    }

    public void ClearPresence()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _lastSignature = "CLEARED";
            TryClearClient();
        }
    }

    private void LogRpc(string message)
    {
        try
        {
            var dir = Path.GetDirectoryName(_logPath);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);
            File.AppendAllText(_logPath, $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss}] {message}{Environment.NewLine}");
        }
        catch
        {
            // Never crash app on log write failure
        }
    }

    private void EnsureClient()
    {
        if (_client is not null) return;
        _isReady = false;
        _client = new DiscordRpcClient(DiscordClientId, autoEvents: true);
        _client.OnReady += (_, e) =>
        {
            lock (_lock)
            {
                _isReady = true;
                LogRpc($"OnReady: User={e.User?.Username ?? "unknown"}");
                if (_pendingPresence is not null && !_disposed)
                {
                    try
                    {
                        _client?.SetPresence(_pendingPresence);
                        LogRpc($"SetPresence (from OnReady): Details='{_pendingPresence.Details}', State='{_pendingPresence.State}'");
                    }
                    catch (Exception ex)
                    {
                        LogRpc($"SetPresence (OnReady) exception: {ex.Message}");
                    }
                }
            }
        };
        _client.OnConnectionFailed += (_, e) =>
        {
            lock (_lock) { _isReady = false; }
            LogRpc($"OnConnectionFailed: Pipe={e.FailedPipe}");
        };
        _client.OnClose += (_, e) =>
        {
            lock (_lock) { _isReady = false; }
            LogRpc($"OnClose: Code={e.Code}, Reason={e.Reason}");
        };
        _client.OnError += (_, e) => LogRpc($"OnError: {e.Code} - {e.Message}");
        bool initOk = _client.Initialize();
        LogRpc($"Initialize() called (ClientId={DiscordClientId}, result={initOk})");
    }

    public void EnsureConnectedAndSynced()
    {
        lock (_lock)
        {
            if (_disposed || _isReady || _pendingPresence is null)
                return;

            var now = DateTime.UtcNow;
            if ((now - _lastReconnectAttemptUtc).TotalSeconds < 5)
                return;

            _lastReconnectAttemptUtc = now;
            try
            {
                _client?.Dispose();
            }
            catch
            {
                // Ignore
            }
            _client = null;
            EnsureClient();
            _client?.SetPresence(_pendingPresence);
            LogRpc("Reconnect attempt triggered for pending presence");
        }
    }

    private static string ClampRpcField(string? value, int minLen = 2, int maxLen = 128)
    {
        var v = (value ?? string.Empty).Trim();
        if (v.Length < minLen) v = v.PadRight(minLen, ' ');
        if (v.Length > maxLen) v = v[..maxLen];
        return v;
    }

    private void TrySetPresence(string details, string state)
    {
        try
        {
            EnsureClient();
            var presence = new RichPresence
            {
                Details = ClampRpcField(details),
                State = ClampRpcField(state),
                Timestamps = _startTimestamp,
                Assets = new Assets
                {
                    LargeImageKey = "app_logo",
                    LargeImageText = "Vosien Mod Manager"
                },
                Buttons =
                [
                    new Button { Label = "Vosien Discord", Url = "https://discord.gg/F9dSFqwCxV" },
                    new Button { Label = "Nexus Mods", Url = "https://www.nexusmods.com/readyornot" }
                ]
            };
            _pendingPresence = presence;
            _client?.SetPresence(presence);
            LogRpc(_isReady
                ? $"SetPresence: Details='{presence.Details}', State='{presence.State}'"
                : $"SetPresence (queued pre-OnReady): Details='{presence.Details}', State='{presence.State}'");
        }
        catch (Exception ex)
        {
            LogRpc($"TrySetPresence exception: {ex.Message}");
        }
    }

    private void TryClearClient(string reason = "Manual")
    {
        try
        {
            _pendingPresence = null;
            _client?.ClearPresence();
            LogRpc($"ClearPresence() called (Reason={reason})");
        }
        catch (Exception ex)
        {
            LogRpc($"TryClearClient exception: {ex.Message}");
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            if (_disposed) return;
            _disposed = true;
            try
            {
                _client?.ClearPresence();
                _client?.Dispose();
                LogRpc("Disposed DiscordRpcClient");
            }
            catch
            {
                // Ignore
            }
            _client = null;
        }
    }
}
