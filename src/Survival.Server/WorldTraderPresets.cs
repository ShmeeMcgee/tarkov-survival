using System.Text;
using System.Text.Json;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;
using Path = System.IO.Path;

namespace TarkovSurvival.Server;

// Complete camp gear (Claude, 2026-11-23): armour is sold with its native inserts and guns with their parts, i.e. as
// the game's own DEFAULT preset for the template (globals ItemPresets, "_encyclopedia" = template). Read-only: the
// client rebuilds the item tree with fresh IDs. Only templates on a camp catalog are answered.
public sealed record WorldTraderPresetRequest(string[]? Templates) : IRequestData;

[Injectable]
public sealed class WorldTraderPresetRouter(JsonUtil json, SaveServer saves) : StaticRouter(json,
[
    new RouteAction<WorldTraderPresetRequest>("/survival/trader/presets", (_, request, id, _, cancellation) =>
    {
        cancellation.ThrowIfCancellationRequested();
        if (saves.GetProfile(id)?.ProfileInfo?.Edition != "Tarkov Survival" || request.Templates == null || request.Templates.Length is 0 or > 16)
            return ValueTask.FromResult("{\"Available\":false,\"Presets\":{}}");
        try { return ValueTask.FromResult(WorldTraderPresets.Answer(request.Templates)); }
        catch (Exception error) when (error is not OperationCanceledException)
        { return ValueTask.FromResult("{\"Available\":false,\"Reason\":" + JsonSerializer.Serialize(error.Message) + ",\"Presets\":{}}"); }
    })
]);

internal static class WorldTraderPresets
{
    private static Dictionary<string, string>? byTemplate;
    private static readonly object gate = new();

    internal static string Answer(IEnumerable<string> templates)
    {
        var presets = Load();
        var sb = new StringBuilder("{\"Available\":true,\"Presets\":{");
        bool first = true;
        foreach (string template in templates.Distinct(StringComparer.Ordinal))
        {
            if (!presets.TryGetValue(template, out var items)) continue;
            if (!first) sb.Append(','); first = false;
            sb.Append(JsonSerializer.Serialize(template)).Append(':').Append(items);
        }
        return sb.Append("}}").ToString();
    }

    // Ammo packs (Nov 25 user report: "the ammo packs traders sell have 0 bullets"): an ammo box is sold full, as Tarkov
    // does - its cartridges sit in the box's "cartridges" stack slot, split into stacks of the round's StackMaxSize.
    private const string AmmoBoxParent = "543be5cb4bdc2deb348b4568";
    private static void AddAmmoBoxes(string itemsFile, Dictionary<string, string> result)
    {
        using var doc = JsonDocument.Parse(File.ReadAllBytes(itemsFile));
        var all = doc.RootElement;
        foreach (var entry in all.EnumerateObject())
        {
            var box = entry.Value;
            if (!box.TryGetProperty("_parent", out var parent) || parent.GetString() != AmmoBoxParent || result.ContainsKey(entry.Name)) continue;
            if (!box.TryGetProperty("_props", out var props) || !props.TryGetProperty("StackSlots", out var slots) ||
                slots.ValueKind != JsonValueKind.Array || slots.GetArrayLength() == 0) continue;
            var slot = slots[0];
            string slotName = slot.GetProperty("_name").GetString()!;
            int count = slot.GetProperty("_max_count").GetInt32();
            var filters = slot.GetProperty("_props").GetProperty("filters");
            if (count <= 0 || filters.GetArrayLength() == 0) continue;
            var filter = filters[0].GetProperty("Filter");
            if (filter.GetArrayLength() == 0) continue;
            string round = filter[0].GetString()!;
            if (!all.TryGetProperty(round, out var roundTemplate)) continue;
            int stack = roundTemplate.GetProperty("_props").TryGetProperty("StackMaxSize", out var max) && max.GetInt32() > 0 ? max.GetInt32() : count;
            var sb = new StringBuilder("[{\"_id\":\"box\",\"_tpl\":").Append(JsonSerializer.Serialize(entry.Name)).Append('}');
            for (int index = 0, left = count; left > 0; index++)
            {
                int amount = Math.Min(stack, left); left -= amount;
                sb.Append(",{\"_id\":\"round").Append(index).Append("\",\"_tpl\":").Append(JsonSerializer.Serialize(round))
                  .Append(",\"parentId\":\"box\",\"slotId\":").Append(JsonSerializer.Serialize(slotName))
                  .Append(",\"location\":").Append(index).Append(",\"upd\":{\"StackObjectsCount\":").Append(amount).Append("}}");
            }
            result[entry.Name] = sb.Append(']').ToString();
        }
    }

    private static Dictionary<string, string> Load()
    {
        lock (gate)
        {
            if (byTemplate != null) return byTemplate;
            // user/mods/TarkovSurvival -> SPT_Runtime -> SPT_Data/database/globals.json
            string modDir = Path.GetDirectoryName(typeof(WorldTraderPresets).Assembly.Location)!;
            string globals = Path.GetFullPath(Path.Combine(modDir, "..", "..", "..", "SPT_Data", "database", "globals.json"));
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            using (var doc = JsonDocument.Parse(File.ReadAllBytes(globals)))
            {
                if (doc.RootElement.TryGetProperty("ItemPresets", out var all))
                    foreach (var preset in all.EnumerateObject())
                    {
                        var value = preset.Value;
                        if (!value.TryGetProperty("_encyclopedia", out var tpl) || tpl.ValueKind != JsonValueKind.String) continue;
                        if (!value.TryGetProperty("_items", out var items) || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() < 2) continue;
                        string key = tpl.GetString()!;
                        if (!result.ContainsKey(key)) result[key] = items.GetRawText();
                    }
            }
            AddAmmoBoxes(Path.GetFullPath(Path.Combine(modDir, "..", "..", "..", "SPT_Data", "database", "templates", "items.json")), result);
            // Custom camp builds (tools/make_whacky_builds.py: Mechanic's guns) replace the default preset of their template.
            string builds = Path.Combine(modDir, "trader-builds.json");
            if (File.Exists(builds))
                using (var doc = JsonDocument.Parse(File.ReadAllBytes(builds)))
                    foreach (var build in doc.RootElement.EnumerateObject())
                        if (build.Value.ValueKind == JsonValueKind.Array && build.Value.GetArrayLength() > 1) result[build.Name] = build.Value.GetRawText();
            return byTemplate = result;
        }
    }
}
