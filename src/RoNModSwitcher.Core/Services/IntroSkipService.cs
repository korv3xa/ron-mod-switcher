using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

/// <summary>
/// Safely hides and restores Ready or Not startup intro videos in Content\Movies
/// without touching menu, weather, DLC, briefing, or in-game screen videos.
/// </summary>
public sealed class IntroSkipService
{
    public const string BackupSuffix = ".vosien_bak";

    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".mp4", ".bk2", ".webm", ".bik", ".avi", ".mov"
    };

    private static readonly HashSet<string> ExactStartupStems = new(StringComparer.OrdinalIgnoreCase)
    {
        "ReadyOrNot_StartupMovie",
        "RoNLogo"
    };

    private static readonly string[] StartupPrefixTokens =
    [
        "VOID",
        "Unreal",
        "UE4",
        "UE5",
        "Nvidia",
        "AMD",
        "Startup",
        "Splash",
        "Epilepsy",
        "Legal",
        "LoadingIntro",
        "Intro"
    ];

    private static readonly string[] ProtectedTokens =
    [
        "weather",
        "boat",
        "rig",
        "dlc",
        "moviescreen",
        "menu",
        "hq",
        "briefing",
        "cut"
    ];

    public static string GetMoviesDirectory(string gameRootPath)
    {
        var trimmed = gameRootPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var leaf = Path.GetFileName(trimmed);
        if (string.Equals(leaf, "ReadyOrNot", StringComparison.OrdinalIgnoreCase))
        {
            var nested = Path.Combine(trimmed, "ReadyOrNot", "Content", "Movies");
            if (Directory.Exists(nested))
            {
                return nested;
            }
            return Path.Combine(trimmed, "Content", "Movies");
        }
        return Path.Combine(trimmed, "ReadyOrNot", "Content", "Movies");
    }

    public static bool IsTargetIntroVideoName(string fileName)
    {
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return false;
        }

        var normalized = fileName.EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase)
            ? fileName[..^BackupSuffix.Length]
            : fileName;

        var ext = Path.GetExtension(normalized);
        if (string.IsNullOrEmpty(ext) || !VideoExtensions.Contains(ext))
        {
            return false;
        }

        var stem = Path.GetFileNameWithoutExtension(normalized);
        if (string.IsNullOrWhiteSpace(stem))
        {
            return false;
        }

        foreach (var protectedToken in ProtectedTokens)
        {
            if (stem.Contains(protectedToken, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (ExactStartupStems.Contains(stem))
        {
            return true;
        }

        foreach (var token in StartupPrefixTokens)
        {
            if (stem.StartsWith(token, StringComparison.OrdinalIgnoreCase)
                || stem.Contains("_" + token, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public IntroSkipStatus GetStatus(string? gameRootPath)
    {
        if (string.IsNullOrWhiteSpace(gameRootPath))
        {
            return new IntroSkipStatus();
        }

        var moviesDir = GetMoviesDirectory(gameRootPath);
        if (!Directory.Exists(moviesDir))
        {
            return new IntroSkipStatus();
        }

        var activeTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var skippedTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var allTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var filePath in Directory.EnumerateFiles(moviesDir, "*", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(filePath);
            if (!IsTargetIntroVideoName(name))
            {
                continue;
            }

            if (name.EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase))
            {
                var baseName = name[..^BackupSuffix.Length];
                skippedTargets.Add(baseName);
                allTargets.Add(baseName);
            }
            else
            {
                activeTargets.Add(name);
                allTargets.Add(name);
            }
        }

        var isSupported = allTargets.Count > 0;
        var activeCount = activeTargets.Count;
        var skippedOnlyCount = skippedTargets.Count(s => !activeTargets.Contains(s));
        var isEnabled = isSupported && activeCount == 0 && skippedOnlyCount > 0;

        return new IntroSkipStatus
        {
            IsSupported = isSupported,
            IsEnabled = isEnabled,
            ActiveIntroCount = activeCount,
            SkippedIntroCount = skippedOnlyCount,
            TargetedFiles = allTargets.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToArray()
        };
    }

    public OperationResult SetEnabled(string? gameRootPath, bool enabled)
    {
        if (string.IsNullOrWhiteSpace(gameRootPath))
        {
            return OperationResult.Fail("NO_INSTALLATION", "Ready or Not installation folder is not configured.");
        }

        var moviesDir = GetMoviesDirectory(gameRootPath);
        if (!Directory.Exists(moviesDir))
        {
            return OperationResult.Fail("MOVIES_NOT_FOUND", "ReadyOrNot\\Content\\Movies directory was not found.");
        }

        var files = Directory.EnumerateFiles(moviesDir, "*", SearchOption.TopDirectoryOnly).ToList();
        var activeTargets = files
            .Where(f => !f.EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase) && IsTargetIntroVideoName(Path.GetFileName(f)))
            .ToList();
        var backupTargets = files
            .Where(f => f.EndsWith(BackupSuffix, StringComparison.OrdinalIgnoreCase) && IsTargetIntroVideoName(Path.GetFileName(f)))
            .ToList();

        if (activeTargets.Count == 0 && backupTargets.Count == 0)
        {
            return OperationResult.Fail("NO_INTRO_VIDEOS", "No startup intro videos were found in Content\\Movies.");
        }

        var movedPairs = new List<(string From, string To)>();
        var staleReplaced = new List<(string TempPath, string BackupPath)>();

        try
        {
            if (enabled)
            {
                foreach (var activePath in activeTargets)
                {
                    var backupPath = activePath + BackupSuffix;
                    if (File.Exists(backupPath))
                    {
                        var tempOld = backupPath + ".old_tmp";
                        if (File.Exists(tempOld))
                        {
                            File.Delete(tempOld);
                        }
                        File.Move(backupPath, tempOld);
                        staleReplaced.Add((tempOld, backupPath));
                    }

                    File.Move(activePath, backupPath);
                    movedPairs.Add((activePath, backupPath));
                }

                foreach (var (tempPath, _) in staleReplaced)
                {
                    if (File.Exists(tempPath))
                    {
                        File.Delete(tempPath);
                    }
                }
            }
            else
            {
                foreach (var backupPath in backupTargets)
                {
                    var originalPath = backupPath[..^BackupSuffix.Length];
                    if (File.Exists(originalPath))
                    {
                        // Game update already restored the original file; remove redundant backup.
                        File.Delete(backupPath);
                    }
                    else
                    {
                        File.Move(backupPath, originalPath);
                        movedPairs.Add((backupPath, originalPath));
                    }
                }
            }
        }
        catch (Exception ex)
        {
            for (var i = movedPairs.Count - 1; i >= 0; i--)
            {
                var (from, to) = movedPairs[i];
                try
                {
                    if (File.Exists(to) && !File.Exists(from))
                    {
                        File.Move(to, from);
                    }
                }
                catch
                {
                    // Best-effort rollback
                }
            }

            foreach (var (tempPath, backupPath) in staleReplaced)
            {
                try
                {
                    if (File.Exists(tempPath) && !File.Exists(backupPath))
                    {
                        File.Move(tempPath, backupPath);
                    }
                }
                catch
                {
                    // Best-effort rollback
                }
            }

            return OperationResult.Fail("INTRO_SKIP_FAILED", $"Failed to update intro videos: {ex.Message}");
        }

        var status = GetStatus(gameRootPath);
        return OperationResult.Ok(
            enabled ? "INTRO_SKIP_ENABLED" : "INTRO_SKIP_DISABLED",
            enabled
                ? $"Startup intro skip enabled ({status.SkippedIntroCount} video(s) hidden)."
                : $"Startup intro skip disabled ({status.ActiveIntroCount} video(s) restored).",
            data: status);
    }
}
