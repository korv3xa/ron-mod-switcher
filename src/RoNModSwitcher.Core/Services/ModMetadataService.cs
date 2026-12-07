using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

public sealed class ModMetadataService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    private readonly object _lock = new();
    private readonly string _storageDir;
    private readonly string _metaPath;

    public ModMetadataService(string? storageDirOverride = null)
    {
        _storageDir = string.IsNullOrWhiteSpace(storageDirOverride)
            ? ProfileService.ResolveDefaultStorageDir()
            : storageDirOverride;
        _metaPath = Path.Combine(_storageDir, "mods-meta.json");
    }

    public string MetadataFilePath => _metaPath;

    public Dictionary<string, ModMetadataEntry> LoadAll()
    {
        lock (_lock)
        {
            return LoadAllLocked();
        }
    }

    public ModMetadataEntry? Get(string modId)
    {
        if (string.IsNullOrWhiteSpace(modId)) return null;
        lock (_lock)
        {
            var map = LoadAllLocked();
            return map.TryGetValue(modId, out var entry) ? entry : null;
        }
    }

    public void Upsert(ModMetadataEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.ModId)) return;
        lock (_lock)
        {
            var map = LoadAllLocked();
            map[entry.ModId] = entry;
            SaveAllLocked(map);
        }
    }

    public void Remove(string modId)
    {
        if (string.IsNullOrWhiteSpace(modId)) return;
        lock (_lock)
        {
            var map = LoadAllLocked();
            if (map.Remove(modId))
            {
                SaveAllLocked(map);
            }
        }
    }

    public static string? ComputeFileMd5Hex(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return null;
        }

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var hash = MD5.HashData(stream);
            return Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    private Dictionary<string, ModMetadataEntry> LoadAllLocked()
    {
        try
        {
            if (File.Exists(_metaPath))
            {
                var json = File.ReadAllText(_metaPath);
                var list = JsonSerializer.Deserialize<List<ModMetadataEntry>>(json, JsonOptions);
                if (list is not null)
                {
                    var map = new Dictionary<string, ModMetadataEntry>(StringComparer.OrdinalIgnoreCase);
                    foreach (var item in list)
                    {
                        if (!string.IsNullOrWhiteSpace(item.ModId))
                        {
                            map[item.ModId] = item;
                        }
                    }
                    return map;
                }
            }
        }
        catch
        {
            // Tolerate corrupted metadata file and return empty map
        }

        return new Dictionary<string, ModMetadataEntry>(StringComparer.OrdinalIgnoreCase);
    }

    private void SaveAllLocked(Dictionary<string, ModMetadataEntry> map)
    {
        Directory.CreateDirectory(_storageDir);
        var list = map.Values.OrderBy(m => m.ModId, StringComparer.OrdinalIgnoreCase).ToList();
        var json = JsonSerializer.Serialize(list, JsonOptions);

        var tempPath = _metaPath + ".tmp";
        File.WriteAllText(tempPath, json);
        File.Move(tempPath, _metaPath, overwrite: true);
    }
}
