using RoNModSwitcher.Core.Models;

namespace RoNModSwitcher.Core.Services;

public static class ModCategoryClassifier
{
    public static IReadOnlyList<ModCategory> Classify(IEnumerable<string>? normalizedPaths)
    {
        if (normalizedPaths is null)
        {
            return new[] { ModCategory.Unknown };
        }

        var scores = new Dictionary<ModCategory, int>();
        foreach (var raw in normalizedPaths)
        {
            if (string.IsNullOrWhiteSpace(raw)) continue;
            var p = raw.Replace('\\', '/').ToLowerInvariant();

            bool isUmap = p.EndsWith(".umap", StringComparison.Ordinal);

            if (p.Contains("/weapons/", StringComparison.Ordinal) ||
                p.Contains("/items/", StringComparison.Ordinal) ||
                p.Contains("/attachments/", StringComparison.Ordinal))
            {
                Increment(scores, ModCategory.Weapons);
            }

            if (isUmap)
            {
                scores[ModCategory.Maps] = scores.GetValueOrDefault(ModCategory.Maps) + 1000;
            }
            else if (p.Contains("/maps/", StringComparison.Ordinal) ||
                     p.Contains("/levels/", StringComparison.Ordinal))
            {
                Increment(scores, ModCategory.Maps);
            }

            if (p.Contains("/audio/", StringComparison.Ordinal) ||
                p.Contains("/sound/", StringComparison.Ordinal) ||
                p.Contains("/wwise/", StringComparison.Ordinal) ||
                p.EndsWith(".bnk", StringComparison.Ordinal) ||
                p.EndsWith(".wem", StringComparison.Ordinal))
            {
                Increment(scores, ModCategory.Audio);
            }

            if (p.Contains("/ai/", StringComparison.Ordinal) ||
                p.Contains("/suspect", StringComparison.Ordinal) ||
                p.Contains("/swat", StringComparison.Ordinal) ||
                p.Contains("/behavior", StringComparison.Ordinal))
            {
                Increment(scores, ModCategory.AI);
            }

            if (p.Contains("/characters/", StringComparison.Ordinal) ||
                p.Contains("/cosmetics/", StringComparison.Ordinal) ||
                p.Contains("/gear/", StringComparison.Ordinal) ||
                p.Contains("/uniform", StringComparison.Ordinal) ||
                p.Contains("/armor", StringComparison.Ordinal))
            {
                Increment(scores, ModCategory.Gear);
            }

            if (p.Contains("/ui/", StringComparison.Ordinal) ||
                p.Contains("/hud/", StringComparison.Ordinal) ||
                p.Contains("/textures/", StringComparison.Ordinal) ||
                p.Contains("/materials/", StringComparison.Ordinal) ||
                p.Contains("/effects/", StringComparison.Ordinal))
            {
                Increment(scores, ModCategory.Visuals);
            }

            if (p.Contains("datatable", StringComparison.Ordinal) ||
                p.Contains("/blueprints/", StringComparison.Ordinal) ||
                p.EndsWith(".ini", StringComparison.Ordinal))
            {
                Increment(scores, ModCategory.Gameplay);
            }
        }

        if (scores.Count == 0)
        {
            return new[] { ModCategory.Unknown };
        }

        var top = scores
            .OrderByDescending(kv => kv.Value)
            .ThenBy(kv => kv.Key)
            .Take(2)
            .Select(kv => kv.Key)
            .ToList();

        return top;
    }

    private static void Increment(Dictionary<ModCategory, int> scores, ModCategory cat)
    {
        scores[cat] = scores.GetValueOrDefault(cat) + 1;
    }
}
