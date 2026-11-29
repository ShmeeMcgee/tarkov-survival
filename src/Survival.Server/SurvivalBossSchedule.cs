using System.Text.Json;
using HarmonyLib;
using SPTarkov.Common.Models.Logging;
using SPTarkov.DI.Annotations;
using SPTarkov.Server.Core.DI;
using SPTarkov.Server.Core.Models.Common;
using SPTarkov.Server.Core.Models.Eft.Common;
using SPTarkov.Server.Core.Models.Utils;
using SPTarkov.Server.Core.Servers;
using SPTarkov.Server.Core.Services.InRaid;
using SPTarkov.Server.Core.Utils;
using Path = System.IO.Path;

namespace TarkovSurvival.Server;

// Boss return schedules (Claude, 2026-11-23). Tarkov rolls every boss again whenever a map is generated, so in
// Survival a killed boss came straight back on the next transit or death reload (farmable). The client reports
// boss deaths on the current map; for ReturnHours of real time (time away or with the game closed counts) that
// boss is left out of the map's generated boss list, which also removes its escort. Survival profiles only; the
// shared location tables are never changed (the per-raid result is replaced with a filtered copy).
public sealed record BossKilledRequest(string? Map, string[]? Bosses) : IRequestData;
public sealed record BossKilledResponse(bool Recorded, string? Reason, int Away);

[Injectable]
public sealed class SurvivalBossRouter(JsonUtil json, SaveServer saves) : StaticRouter(json,
[
    new RouteAction<BossKilledRequest>("/survival/boss/killed", (_, request, id, _, cancellation) =>
    {
        cancellation.ThrowIfCancellationRequested();
        BossKilledResponse response;
        try
        {
            if (saves.GetProfile(id)?.ProfileInfo?.Edition != "Tarkov Survival")
                response = new(false, "Survival profile required.", 0);
            else if (string.IsNullOrWhiteSpace(request.Map) || request.Bosses == null || request.Bosses.Length is 0 or > 16)
                response = new(false, "Name 1 to 16 bosses on one map.", 0);
            else
                response = new(true, null, SurvivalBossSchedule.Record(id.ToString(), request.Map!, request.Bosses));
        }
        catch (Exception error) when (error is not OperationCanceledException)
        { response = new(false, "Boss schedule unavailable: " + error.Message, 0); }
        return ValueTask.FromResult(json.Serialize(response)!);
    })
]);

[Injectable(TypePriority = OnLoadOrder.PostLoad + 2)]
public sealed class SurvivalBossSchedule(SaveServer saveServer, ISptLogger<SurvivalBossSchedule> modLogger) : IOnLoad
{
    private readonly SaveServer saves = saveServer;
    private readonly ISptLogger<SurvivalBossSchedule> logger = modLogger;
    private static SurvivalBossSchedule? active;
    private static readonly object gate = new();
    private static string statePath = "";
    private static double returnHours = 4;
    // profile -> map (lower case) -> boss name -> UTC time of death
    private static Dictionary<string, Dictionary<string, Dictionary<string, DateTime>>> kills = new(StringComparer.Ordinal);

    public Task OnLoadAsync(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            string folder = Path.GetDirectoryName(typeof(SurvivalBossSchedule).Assembly.Location)!;
            string settings = Path.Combine(folder, "boss-schedule.json");
            if (File.Exists(settings))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(settings));
                if (doc.RootElement.TryGetProperty("Enabled", out var on) && on.ValueKind == JsonValueKind.False) { logger.Info("Tarkov Survival boss schedule disabled by boss-schedule.json."); return Task.CompletedTask; }
                if (doc.RootElement.TryGetProperty("ReturnHours", out var hours) && hours.TryGetDouble(out double value)) returnHours = Math.Clamp(value, .25, 168);
            }
            statePath = Path.Combine(folder, "state", "boss-kills.json");
            if (File.Exists(statePath))
                kills = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Dictionary<string, DateTime>>>>(File.ReadAllText(statePath)) ?? kills;
            var target = AccessTools.DeclaredMethod(typeof(LocationLifecycleService),
                nameof(LocationLifecycleService.GenerateLocationAndLoot), [typeof(MongoId), typeof(string), typeof(bool)])
                ?? throw new MissingMethodException(nameof(LocationLifecycleService.GenerateLocationAndLoot));
            new Harmony("com.shmees.tarkovsurvival.bosses").Patch(target, postfix: new HarmonyMethod(typeof(SurvivalBossSchedule), nameof(AfterGenerate)));
            active = this;
            logger.Success("Tarkov Survival boss schedule enabled: killed bosses return after " + returnHours + " h.");
        }
        catch (Exception error) { logger.Warning("Tarkov Survival boss schedule unavailable: " + error.Message); }
        return Task.CompletedTask;
    }

    internal static int Record(string profile, string map, IEnumerable<string> bosses)
    {
        lock (gate)
        {
            if (!kills.TryGetValue(profile, out var maps)) kills[profile] = maps = new(StringComparer.Ordinal);
            string key = map.ToLowerInvariant();
            if (!maps.TryGetValue(key, out var dead)) maps[key] = dead = new(StringComparer.OrdinalIgnoreCase);
            foreach (string boss in bosses.Where(b => !string.IsNullOrWhiteSpace(b)).Distinct(StringComparer.OrdinalIgnoreCase))
                dead[boss] = DateTime.UtcNow;
            Save();
            active?.logger.Info("Survival boss schedule: " + string.Join(", ", bosses) + " killed on " + map + "; back in " + returnHours + " h.");
            return dead.Count;
        }
    }

    private static void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(statePath)!);
        string temp = statePath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(kills, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, statePath, true);
    }

    private static void AfterGenerate(MongoId __0, string __1, ref LocationBase __result)
    {
        var mod = active;
        if (mod == null || __result?.BossLocationSpawn == null || string.IsNullOrEmpty(__1)) return;
        try
        {
            if (mod.saves.GetProfile(__0)?.ProfileInfo?.Edition != "Tarkov Survival") return;
            HashSet<string> away;
            lock (gate)
            {
                if (!kills.TryGetValue(__0.ToString(), out var maps) || !maps.TryGetValue(__1.ToLowerInvariant(), out var dead)) return;
                foreach (var old in dead.Where(pair => DateTime.UtcNow - pair.Value >= TimeSpan.FromHours(returnHours)).Select(pair => pair.Key).ToList()) dead.Remove(old);
                away = new HashSet<string>(dead.Keys, StringComparer.OrdinalIgnoreCase);
                Save();
            }
            if (away.Count == 0) return;
            var kept = __result.BossLocationSpawn.Where(spawn => spawn?.BossName == null || !away.Contains(spawn.BossName)).ToList();
            int removed = __result.BossLocationSpawn.Count - kept.Count;
            if (removed == 0) return;
            __result = __result with { BossLocationSpawn = kept };
            mod.logger.Info("Survival boss schedule on " + __1 + ": held back " + removed + " spawn entr" + (removed == 1 ? "y" : "ies") + " for recently killed " + string.Join(", ", away) + ".");
        }
        catch (Exception error) { mod.logger.Warning("Survival boss schedule could not filter this map: " + error.Message); }
    }
}
