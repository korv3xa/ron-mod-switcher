using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

public sealed class ProfileShareService
{
    private const string PrefixV1 = "RONMODS1:";
    private const string PrefixV2 = "RONMODS2:";
    private static readonly Regex ShareTokenV1Regex = new(@"RONMODS1:([A-Za-z0-9\-_]+)", RegexOptions.Compiled);
    private static readonly Regex ShareTokenV2Regex = new(@"RONMODS2:([A-Za-z0-9\-_]+)", RegexOptions.Compiled);

    private sealed class SharePayloadV1
    {
        public int V { get; set; } = 1;
        public string Name { get; set; } = string.Empty;
        public bool DisableChecksum { get; set; } = true;
        public bool EnableModIo { get; set; } = true;
        public List<string> Mods { get; set; } = new();
    }

    private sealed class SharePayloadV2
    {
        public int SchemaVersion { get; set; } = 2;
        public string ProfileName { get; set; } = string.Empty;
        public bool DisableChecksum { get; set; } = true;
        public bool EnableModIo { get; set; } = true;
        public List<SharedModEntry> Mods { get; set; } = new();
    }

    public string ExportShareText(ModProfile profile, IReadOnlyList<ModUnit> allLocalMods)
    {
        var enabledSet = new HashSet<string>(profile.EnabledModIds, StringComparer.OrdinalIgnoreCase);
        var disabledSet = new HashSet<string>(profile.DisabledModIds, StringComparer.OrdinalIgnoreCase);

        var includedMods = new List<ModUnit>();
        if (profile.IsModdedMode)
        {
            foreach (var mod in allLocalMods)
            {
                bool isIncluded = profile.TrackNewModsAsEnabled
                    ? !disabledSet.Contains(mod.Id)
                    : enabledSet.Contains(mod.Id);

                if (isIncluded)
                {
                    includedMods.Add(mod);
                }
            }
        }

        var entries = includedMods
            .OrderBy(m => m.RawName, StringComparer.OrdinalIgnoreCase)
            .Select(m => new SharedModEntry
            {
                ModId = m.Id,
                DisplayName = m.DisplayName,
                RawName = m.RawName,
                OriginalName = m.Metadata?.OriginalName,
                NexusModId = m.Metadata?.NexusModId,
                NexusFileId = m.Metadata?.NexusFileId,
                Version = m.Metadata?.Version,
                ArchiveMd5 = m.Metadata?.ArchiveMd5
            })
            .ToList();

        var payload = new SharePayloadV2
        {
            SchemaVersion = 2,
            ProfileName = profile.Name,
            DisableChecksum = profile.DisableChecksum,
            EnableModIo = profile.EnableModIo,
            Mods = entries
        };

        var json = JsonSerializer.Serialize(payload);
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(json))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

        var sb = new StringBuilder();
        sb.AppendLine($"[Vosien Mod Manager Loadout — {profile.Name}]");
        sb.AppendLine($"Mods: {entries.Count} | Checksum: {(profile.DisableChecksum ? "Off" : "On")} | mod.io: {(profile.EnableModIo ? "On" : "Off")}");
        foreach (var m in entries)
        {
            var nexusSuffix = m.NexusModId is > 0
                ? $" (https://www.nexusmods.com/readyornot/mods/{m.NexusModId.Value})"
                : string.Empty;
            sb.AppendLine($"- {m.RawName}{nexusSuffix}");
        }
        sb.Append($"{PrefixV2}{b64}");
        return sb.ToString();
    }

    public OperationResult CompareSharedText(string rawInput, IReadOnlyList<ModUnit> allLocalMods, bool isPremiumUser = false)
    {
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return OperationResult.Fail("SHARE_INPUT_EMPTY", "Paste a shared loadout text or code first.");
        }

        SharePayloadV2? payload = TryDecodeV2(rawInput) ?? TryDecodeV1AsV2(rawInput) ?? TryParsePlainListAsV2(rawInput);
        if (payload is null)
        {
            return OperationResult.Fail("SHARE_INPUT_INVALID", "Could not recognize a valid Vosien Mod Manager share code or .pak list.");
        }

        var localByNexusId = new Dictionary<int, ModUnit>();
        var localByMd5 = new Dictionary<string, ModUnit>(StringComparer.OrdinalIgnoreCase);
        var localByRaw = new Dictionary<string, ModUnit>(StringComparer.OrdinalIgnoreCase);
        var localByStem = new Dictionary<string, ModUnit>(StringComparer.OrdinalIgnoreCase);

        foreach (var mod in allLocalMods)
        {
            if (mod.Metadata?.NexusModId is int nid && nid > 0)
            {
                localByNexusId.TryAdd(nid, mod);
            }
            if (!string.IsNullOrWhiteSpace(mod.Metadata?.ArchiveMd5))
            {
                localByMd5.TryAdd(mod.Metadata!.ArchiveMd5!, mod);
            }
            if (!string.IsNullOrWhiteSpace(mod.Metadata?.OriginalName))
            {
                localByStem.TryAdd(mod.Metadata!.OriginalName!, mod);
            }
            localByRaw.TryAdd(mod.RawName, mod);
            localByStem.TryAdd(Path.GetFileNameWithoutExtension(mod.RawName), mod);
            localByStem.TryAdd(mod.DisplayName, mod);
        }

        var matching = new List<string>();
        var missingNames = new List<string>();
        var missingDetails = new List<MissingSharedModDto>();
        var versionMismatches = new List<SharedVersionMismatchDto>();
        var matchedIds = new List<string>();
        var matchedIdSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var remote in payload.Mods)
        {
            var label = !string.IsNullOrWhiteSpace(remote.RawName) ? remote.RawName.Trim() : remote.DisplayName.Trim();
            if (string.IsNullOrEmpty(label) && remote.NexusModId is not > 0) continue;

            ModUnit? localMatch = null;
            if (remote.NexusModId is int rNid && rNid > 0)
            {
                localByNexusId.TryGetValue(rNid, out localMatch);
            }
            if (localMatch is null && !string.IsNullOrWhiteSpace(remote.ArchiveMd5))
            {
                localByMd5.TryGetValue(remote.ArchiveMd5!, out localMatch);
            }
            if (localMatch is null && !string.IsNullOrWhiteSpace(remote.OriginalName))
            {
                localByStem.TryGetValue(remote.OriginalName!, out localMatch);
            }
            if (localMatch is null && !string.IsNullOrWhiteSpace(remote.RawName))
            {
                if (!localByRaw.TryGetValue(remote.RawName.Trim(), out localMatch))
                {
                    var stem = Path.GetFileNameWithoutExtension(remote.RawName.Trim());
                    localByStem.TryGetValue(stem, out localMatch);
                }
            }
            if (localMatch is null && !string.IsNullOrWhiteSpace(remote.DisplayName))
            {
                localByStem.TryGetValue(remote.DisplayName.Trim(), out localMatch);
            }

            if (localMatch is not null)
            {
                matching.Add(localMatch.RawName);
                if (matchedIdSet.Add(localMatch.Id))
                {
                    matchedIds.Add(localMatch.Id);
                }

                var localVer = localMatch.Metadata?.Version;
                if (!string.IsNullOrWhiteSpace(remote.Version) &&
                    !string.IsNullOrWhiteSpace(localVer) &&
                    !string.Equals(remote.Version.Trim(), localVer.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    versionMismatches.Add(new SharedVersionMismatchDto
                    {
                        DisplayName = localMatch.DisplayName,
                        LocalVersion = localVer,
                        SharedVersion = remote.Version,
                        NexusModId = remote.NexusModId ?? localMatch.Metadata?.NexusModId
                    });
                }
            }
            else
            {
                var displayLabel = string.IsNullOrEmpty(label) ? $"Nexus #{remote.NexusModId}" : label;
                missingNames.Add(displayLabel);
                missingDetails.Add(new MissingSharedModDto
                {
                    DisplayName = !string.IsNullOrWhiteSpace(remote.DisplayName) ? remote.DisplayName : displayLabel,
                    ModId = remote.ModId,
                    RawName = remote.RawName,
                    NexusModId = remote.NexusModId,
                    NexusFileId = remote.NexusFileId,
                    Version = remote.Version,
                    NexusPageUrl = remote.NexusModId is > 0
                        ? $"https://www.nexusmods.com/readyornot/mods/{remote.NexusModId.Value}"
                        : null,
                    CanAutoDownload = isPremiumUser && remote.NexusModId is > 0
                });
            }
        }

        var extra = allLocalMods
            .Where(m => m.IsEnabled && !matchedIdSet.Contains(m.Id))
            .Select(m => m.RawName)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var result = new ProfileCompareResult
        {
            ProfileName = string.IsNullOrWhiteSpace(payload.ProfileName) ? "Shared Co-Op" : payload.ProfileName,
            DisableChecksum = payload.DisableChecksum,
            EnableModIo = payload.EnableModIo,
            MatchingMods = matching,
            MissingLocalMods = missingNames,
            ExtraLocalEnabledMods = extra,
            MatchedLocalModIds = matchedIds,
            MissingModDetails = missingDetails,
            VersionMismatches = versionMismatches
        };

        return OperationResult.Ok("SHARE_COMPARED", "Loadout compared.", data: result);
    }

    private static SharePayloadV2? TryDecodeV2(string rawInput)
    {
        var match = ShareTokenV2Regex.Match(rawInput);
        if (!match.Success) return null;

        try
        {
            var json = DecodeBase64Url(match.Groups[1].Value);
            return JsonSerializer.Deserialize<SharePayloadV2>(json);
        }
        catch
        {
            return null;
        }
    }

    private static SharePayloadV2? TryDecodeV1AsV2(string rawInput)
    {
        var match = ShareTokenV1Regex.Match(rawInput);
        if (!match.Success) return null;

        try
        {
            var json = DecodeBase64Url(match.Groups[1].Value);
            var v1 = JsonSerializer.Deserialize<SharePayloadV1>(json);
            if (v1 is null) return null;

            return new SharePayloadV2
            {
                SchemaVersion = 1,
                ProfileName = v1.Name,
                DisableChecksum = v1.DisableChecksum,
                EnableModIo = v1.EnableModIo,
                Mods = v1.Mods.Select(m => new SharedModEntry
                {
                    RawName = m,
                    DisplayName = Path.GetFileNameWithoutExtension(m)
                }).ToList()
            };
        }
        catch
        {
            return null;
        }
    }

    private static SharePayloadV2? TryParsePlainListAsV2(string rawInput)
    {
        var lines = rawInput
            .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
            .Select(l => l.Trim().TrimStart('-', '*', '•', ' '))
            .Where(l => l.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) ||
                        l.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase) ||
                        l.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (lines.Count == 0) return null;

        return new SharePayloadV2
        {
            SchemaVersion = 1,
            ProfileName = "Imported List",
            DisableChecksum = true,
            EnableModIo = true,
            Mods = lines.Select(m => new SharedModEntry
            {
                RawName = m,
                DisplayName = Path.GetFileNameWithoutExtension(m)
            }).ToList()
        };
    }

    private static string DecodeBase64Url(string token)
    {
        var norm = token.Replace('-', '+').Replace('_', '/');
        int pad = (4 - norm.Length % 4) % 4;
        norm += new string('=', pad);
        var bytes = Convert.FromBase64String(norm);
        return Encoding.UTF8.GetString(bytes);
    }
}
