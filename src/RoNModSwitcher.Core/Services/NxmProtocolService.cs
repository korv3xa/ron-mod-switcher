using Microsoft.Win32;
using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

public interface IRegistryAccessor
{
    bool SubKeyExists(string subKeyPath);
    string? GetValue(string subKeyPath, string? valueName);
    void SetValue(string subKeyPath, string? valueName, string value);
    void DeleteSubKeyTree(string subKeyPath);
}

public sealed class WindowsHkcuRegistryAccessor : IRegistryAccessor
{
    public bool SubKeyExists(string subKeyPath)
    {
        using var key = Registry.CurrentUser.OpenSubKey(subKeyPath, writable: false);
        return key is not null;
    }

    public string? GetValue(string subKeyPath, string? valueName)
    {
        using var key = Registry.CurrentUser.OpenSubKey(subKeyPath, writable: false);
        return key?.GetValue(valueName) as string;
    }

    public void SetValue(string subKeyPath, string? valueName, string value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(subKeyPath, writable: true);
        key.SetValue(valueName, value, RegistryValueKind.String);
    }

    public void DeleteSubKeyTree(string subKeyPath)
    {
        Registry.CurrentUser.DeleteSubKeyTree(subKeyPath, throwOnMissingSubKey: false);
    }
}

public sealed class NxmProtocolService
{
    public const string ProtocolKeyPath = @"Software\Classes\nxm";
    public const string CommandKeyPath = @"Software\Classes\nxm\shell\open\command";
    public const string DefaultIconKeyPath = @"Software\Classes\nxm\DefaultIcon";
    public const string TargetGameDomain = "readyornot";

    private readonly IRegistryAccessor _registry;
    private readonly string _currentExePath;

    public NxmProtocolService(IRegistryAccessor? registry = null, string? currentExePathOverride = null)
    {
        _registry = registry ?? new WindowsHkcuRegistryAccessor();
        _currentExePath = string.IsNullOrWhiteSpace(currentExePathOverride)
            ? (Environment.ProcessPath ?? string.Empty)
            : currentExePathOverride;
    }

    public static (bool Success, string Code, string Message, NxmLinkInfo? Link) ParseNxmUri(string? rawUri)
    {
        if (string.IsNullOrWhiteSpace(rawUri))
        {
            return (false, "NXM_EMPTY", "NXM link cannot be empty.", null);
        }

        var trimmed = rawUri.Trim().Trim('"');
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            !uri.Scheme.Equals("nxm", StringComparison.OrdinalIgnoreCase))
        {
            return (false, "NXM_INVALID_SCHEME", "Not a valid nxm:// URI.", null);
        }

        var domain = (uri.Host ?? string.Empty).Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(domain))
        {
            return (false, "NXM_INVALID_DOMAIN", "Missing game domain in nxm:// URI.", null);
        }

        if (!domain.Equals(TargetGameDomain, StringComparison.OrdinalIgnoreCase))
        {
            return (false, "NXM_UNSUPPORTED_GAME", $"This nxm:// link is for '{domain}', not Ready or Not ('{TargetGameDomain}').", null);
        }

        // Expected path: /mods/{modId}/files/{fileId}
        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length < 4 ||
            !segments[0].Equals("mods", StringComparison.OrdinalIgnoreCase) ||
            !segments[2].Equals("files", StringComparison.OrdinalIgnoreCase) ||
            !int.TryParse(segments[1], out int modId) || modId <= 0 ||
            !int.TryParse(segments[3], out int fileId) || fileId <= 0)
        {
            return (false, "NXM_INVALID_PATH", "Invalid nxm:// path. Expected /mods/{modId}/files/{fileId}.", null);
        }

        string? key = null;
        long? expires = null;
        int? userId = null;

        var query = uri.Query.TrimStart('?');
        if (!string.IsNullOrEmpty(query))
        {
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var eq = part.IndexOf('=');
                if (eq <= 0) continue;
                var qk = Uri.UnescapeDataString(part[..eq]).Trim();
                var qv = Uri.UnescapeDataString(part[(eq + 1)..]).Trim();

                if (qk.Equals("key", StringComparison.OrdinalIgnoreCase))
                {
                    key = qv;
                }
                else if (qk.Equals("expires", StringComparison.OrdinalIgnoreCase) && long.TryParse(qv, out var exp))
                {
                    expires = exp;
                }
                else if (qk.Equals("user_id", StringComparison.OrdinalIgnoreCase) && int.TryParse(qv, out var uid))
                {
                    userId = uid;
                }
            }
        }

        return (true, "NXM_PARSED", $"Queued Nexus mod #{modId} (file #{fileId}).", new NxmLinkInfo
        {
            RawUri = trimmed,
            GameDomain = domain,
            ModId = modId,
            FileId = fileId,
            Key = key,
            Expires = expires,
            UserId = userId,
            ReceivedAtUtc = DateTime.UtcNow
        });
    }

    public NxmRegistrationStatus GetRegistrationStatus()
    {
        try
        {
            bool exists = _registry.SubKeyExists(ProtocolKeyPath);
            string? cmd = exists ? _registry.GetValue(CommandKeyPath, null) : null;
            bool isOurs = false;

            if (!string.IsNullOrWhiteSpace(cmd) && !string.IsNullOrWhiteSpace(_currentExePath))
            {
                var registeredExe = ExtractExeFromCommand(cmd);
                isOurs = !string.IsNullOrWhiteSpace(registeredExe) &&
                         string.Equals(Path.GetFullPath(registeredExe), Path.GetFullPath(_currentExePath), StringComparison.OrdinalIgnoreCase);
            }

            return new NxmRegistrationStatus
            {
                IsRegistered = exists && !string.IsNullOrWhiteSpace(cmd),
                IsRegisteredToCurrentApp = isOurs,
                RegisteredCommand = cmd,
                CurrentExecutablePath = _currentExePath
            };
        }
        catch
        {
            return new NxmRegistrationStatus
            {
                IsRegistered = false,
                IsRegisteredToCurrentApp = false,
                CurrentExecutablePath = _currentExePath
            };
        }
    }

    public OperationResult Register()
    {
        if (string.IsNullOrWhiteSpace(_currentExePath))
        {
            return OperationResult.Fail("NXM_NO_EXE", "Could not determine current executable path.");
        }

        try
        {
            _registry.SetValue(ProtocolKeyPath, null, "URL:Nexus Mod Manager Protocol");
            _registry.SetValue(ProtocolKeyPath, "URL Protocol", string.Empty);
            _registry.SetValue(DefaultIconKeyPath, null, $"\"{_currentExePath}\",0");
            _registry.SetValue(CommandKeyPath, null, $"\"{_currentExePath}\" \"%1\"");

            return OperationResult.Ok("NXM_REGISTERED", "Registered Vosien Mod Manager as the nxm:// protocol handler.");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("NXM_REGISTER_FAILED", ex.Message);
        }
    }

    public OperationResult Unregister(bool force = false)
    {
        var status = GetRegistrationStatus();
        if (!status.IsRegistered)
        {
            return OperationResult.Ok("NXM_NOT_REGISTERED", "nxm:// protocol handler is not registered.");
        }

        if (!status.IsRegisteredToCurrentApp && !force)
        {
            return OperationResult.Fail(
                "NXM_OWNED_BY_OTHER",
                "nxm:// is currently registered to another application (e.g. Vortex). Use force to override.");
        }

        try
        {
            _registry.DeleteSubKeyTree(ProtocolKeyPath);
            return OperationResult.Ok("NXM_UNREGISTERED", "Removed nxm:// protocol handler registration.");
        }
        catch (Exception ex)
        {
            return OperationResult.Fail("NXM_UNREGISTER_FAILED", ex.Message);
        }
    }

    private static string? ExtractExeFromCommand(string command)
    {
        var trimmed = command.Trim();
        if (trimmed.StartsWith('"'))
        {
            int endQuote = trimmed.IndexOf('"', 1);
            if (endQuote > 1)
            {
                return trimmed[1..endQuote];
            }
        }

        var space = trimmed.IndexOf(' ');
        return space > 0 ? trimmed[..space] : trimmed;
    }
}
