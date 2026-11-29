using HarmonyLib;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Generators.Loot;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Spt.Tables;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Utils;

namespace TarkovSurvival.Server;

// Renewable world loot (Claude, 2026-11-23). A long Survival stay on one map never re-rolls its containers, so the
// client asks for a fresh roll of specific emptied static containers. The roll uses SPT's own static-container
// generator with that map's loot/ammo tables (same item counts and odds as a fresh raid), then the Survival loot
// economy filter (scarcer good guns), exactly like raid-start loot. Survival profiles only; read-only for the server.
public sealed record WorldLootRestockRequest(string? Map, string[]? Containers) : IRequestData;
public sealed record WorldLootRestockResponse(bool Available, string? Reason, Dictionary<string, List<SptLootItem>>? Loot);

[Injectable]
public sealed class WorldLootRestockRouter(JsonUtil json, SaveServer saves, LocationTable locations, LocationLootGenerator generator) : StaticRouter(json,
[
    new RouteAction<WorldLootRestockRequest>("/survival/loot/restock", (_, request, id, _, cancellation) =>
    {
        cancellation.ThrowIfCancellationRequested();
        WorldLootRestockResponse response;
        try
        {
            if (saves.GetProfile(id)?.ProfileInfo?.Edition != "Tarkov Survival")
                response = new(false, "Survival profile required.", null);
            else if (string.IsNullOrWhiteSpace(request.Map) || request.Containers == null || request.Containers.Length == 0 || request.Containers.Length > WorldLootRestock.MaxContainers)
                response = new(false, "Ask for 1 to " + WorldLootRestock.MaxContainers + " containers on one map.", null);
            else
                response = new(true, null, WorldLootRestock.Roll(locations, generator, request.Map!, request.Containers));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        { response = new(false, "Restock unavailable: " + (error.InnerException ?? error).GetType().Name + ": " + (error.InnerException ?? error).Message, null); }
        return ValueTask.FromResult(json.Serialize(response)!);
    })
]);

internal static class WorldLootRestock
{
    internal const int MaxContainers = 8;
    private static readonly System.Reflection.MethodInfo AddLoot =
        AccessTools.Method(typeof(LocationLootGenerator), "AddLootToContainer")
        ?? throw new MissingMethodException(nameof(LocationLootGenerator), "AddLootToContainer");

    internal static Dictionary<string, List<SptLootItem>> Roll(LocationTable locations, LocationLootGenerator generator, string map, IEnumerable<string> containerIds)
    {
        var location = locations.GetLocation(map) ?? locations.GetLocation(map.ToLowerInvariant())
            ?? throw new InvalidOperationException("Unknown map " + map);
        var details = location.StaticContainers?.Value ?? throw new InvalidOperationException("Map has no static containers");
        var lootDist = location.StaticLoot?.Value ?? throw new InvalidOperationException("Map has no static loot table");
        var known = details.StaticContainers.Where(c => c.Template?.Id != null).GroupBy(c => c.Template!.Id!).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        var result = new Dictionary<string, List<SptLootItem>>(StringComparer.Ordinal);
        foreach (string containerId in containerIds.Distinct(StringComparer.Ordinal))
        {
            if (!known.TryGetValue(containerId, out var native) || native.Template?.Items == null) continue;
            var root = native.Template.Items.FirstOrDefault(item => item.Id.ToString() == native.Template.Root) ?? native.Template.Items.First();
            // Work on a copy holding only the empty container root; never mutate the shared location tables.
            var empty = native with { Template = native.Template with { Items = new List<SptLootItem> { root with { } } } };
            var filled = (StaticContainerData)AddLoot.Invoke(generator, [empty, Array.Empty<StaticForced>(), lootDist, location.StaticAmmo, map.ToLowerInvariant()])!;
            var spawn = WorldLootEconomy.FilterForSurvival([filled.Template!]).FirstOrDefault();
            var items = spawn?.Items?.Where(item => item.Id != root.Id).ToList() ?? new List<SptLootItem>();
            result[containerId] = items;
        }
        return result;
    }
}
