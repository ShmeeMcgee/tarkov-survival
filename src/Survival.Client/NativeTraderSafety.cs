using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.HealthSystem;
using HarmonyLib;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Safe trading (user requirement): while any trader window is open (supplies, sell tab or task pane) the player takes
    // no damage, and every bot inside the camp's safe radius is removed with the game's own despawn (no corpse or loot
    // left next to the trader). For a while after a camp was cleared, a bot that newly appears inside that radius is
    // removed too, so nothing respawns at the camp; Survival's scav replenishment never picks a point near any camp.
    // With no window open the ordinary camp truce applies as before.
    internal sealed class NativeTraderSafety
    {
        private static NativeTraderSafety active;
        private readonly ConfigEntry<bool> enabled;
        private readonly ConfigEntry<float> radius;
        private readonly ConfigEntry<float> holdMinutes;
        private readonly ManualLogSource log;
        private static IHealthController protectedHealth;
        private string openCamp;
        private float nextSweep;
        private GameWorld sweptWorld;
        // camp id -> (cleared until, bots that already existed when it was cleared)
        private readonly Dictionary<string, KeyValuePair<float, HashSet<string>>> held = new Dictionary<string, KeyValuePair<float, HashSet<string>>>(StringComparer.Ordinal);
        private static readonly List<Vector3> campCenters = new List<Vector3>();
        private static float campExclusion;

        internal NativeTraderSafety(ConfigFile config, ManualLogSource log, Harmony harmony)
        {
            this.log = log;
            enabled = config.Bind("WorldTraders", "EnableTradeSafety", true,
                "While a trader window is open you take no damage, and hostile bots near that camp are removed (and kept from respawning there for a while).");
            radius = config.Bind("WorldTraders", "TradeSafetyRadius", 40f, "Radius around a trader camp, in metres, that is cleared of bots while you trade.");
            holdMinutes = config.Bind("WorldTraders", "TradeSafetyHoldMinutes", 15f, "After a camp was cleared, bots that newly appear inside its radius are removed for this many minutes.");
            active = this;
            harmony.Patch(AccessTools.DeclaredMethod(typeof(ActiveHealthController), nameof(ActiveHealthController.ApplyDamage)),
                prefix: new HarmonyMethod(typeof(NativeTraderSafety), nameof(BeforeApplyDamage)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(ActiveHealthController), nameof(ActiveHealthController.Kill)),
                prefix: new HarmonyMethod(typeof(NativeTraderSafety), nameof(BeforeKill)));
        }

        internal static bool Protecting => protectedHealth != null;

        // Scav replenishment: never plan a spawn this close to a camp on the current map.
        internal static bool NearCamp(Vector3 position)
        {
            foreach (var center in campCenters)
                if ((new Vector2(position.x, position.z) - new Vector2(center.x, center.z)).sqrMagnitude < campExclusion * campExclusion) return true;
            return false;
        }

        private static bool BeforeApplyDamage(ActiveHealthController __instance, ref float __result)
        {
            if (protectedHealth == null || !ReferenceEquals(__instance, protectedHealth)) return true;
            __result = 0f;
            return false;
        }

        private static bool BeforeKill(ActiveHealthController __instance) =>
            protectedHealth == null || !ReferenceEquals(__instance, protectedHealth);

        // Called every frame from NativeWorldTraderTasks.Update with the camp whose window is open (null when none).
        internal void Update(GameWorld world, Player player, IReadOnlyDictionary<string, GameObject> camps, string openTrader)
        {
            if (!ReferenceEquals(world, sweptWorld)) { sweptWorld = world; held.Clear(); openCamp = null; }
            campExclusion = radius.Value + 20f;
            campCenters.Clear();
            foreach (var camp in camps) if (camp.Value != null) campCenters.Add(camp.Value.transform.position);

            bool trading = enabled.Value && openTrader != null && player?.HealthController?.IsAlive == true &&
                camps.TryGetValue(openTrader, out var desk) && desk != null;
            protectedHealth = trading ? player.HealthController : null;
            if (!trading)
            {
                openCamp = null;
                if (Time.realtimeSinceStartup >= nextSweep && held.Count > 0)
                {
                    nextSweep = Time.realtimeSinceStartup + 3f;
                    SweepHeld(world, player, camps);
                }
                return;
            }
            bool opened = openCamp != openTrader;
            openCamp = openTrader;
            if (!opened && Time.realtimeSinceStartup < nextSweep) return;
            nextSweep = Time.realtimeSinceStartup + 3f;
            var center = camps[openTrader].transform.position;
            int removed = Clear(world, player, center, null);
            var existing = new HashSet<string>(world.AllAlivePlayersList.Where(p => p != null && !p.IsYourPlayer).Select(p => p.ProfileId), StringComparer.Ordinal);
            held[openTrader] = new KeyValuePair<float, HashSet<string>>(Time.realtimeSinceStartup + holdMinutes.Value * 60f, existing);
            if (removed > 0)
            {
                log.LogInfo("Camp secured at " + NativeTraderRoster.NameOf(openTrader) + "'s camp on " + world.LocationId + ": " + removed + " bot(s) removed within " + radius.Value + " m.");
                try { NotificationManager.DisplayMessageNotification("Camp secured.", ENotificationDurationType.Default, ENotificationIconType.Default, null); } catch (Exception) { }
            }
        }

        private void SweepHeld(GameWorld world, Player player, IReadOnlyDictionary<string, GameObject> camps)
        {
            foreach (var camp in held.ToList())
            {
                if (Time.realtimeSinceStartup >= camp.Value.Key || !camps.TryGetValue(camp.Key, out var desk) || desk == null) { held.Remove(camp.Key); continue; }
                int removed = Clear(world, player, desk.transform.position, camp.Value.Value);
                if (removed > 0) log.LogInfo("Kept " + NativeTraderRoster.NameOf(camp.Key) + "'s camp clear: removed " + removed + " newly arrived bot(s).");
            }
        }

        // Removes AI players inside the radius; with `onlyNewerThan`, only bots that did not exist at clearing time.
        private int Clear(GameWorld world, Player player, Vector3 center, HashSet<string> onlyNewerThan)
        {
            if (world == null || !Singleton<IBotGame>.Instantiated) return 0;
            var game = Singleton<IBotGame>.Instance;
            float limit = radius.Value * radius.Value;
            int removed = 0;
            foreach (var bot in world.AllAlivePlayersList.ToList())
            {
                if (bot == null || bot.IsYourPlayer || ReferenceEquals(bot, player)) continue;
                var owner = bot.AIData?.BotOwner;
                if (owner == null) continue;
                if ((bot.Position - center).sqrMagnitude > limit) continue;
                if (onlyNewerThan != null && onlyNewerThan.Contains(bot.ProfileId)) continue;
                try
                {
                    game.BotDespawn(owner);
                    removed++;
                }
                catch (Exception error) { log.LogWarning("Could not remove a bot near the camp: " + error.Message); }
            }
            return removed;
        }

        internal void Reset() { protectedHealth = null; openCamp = null; held.Clear(); }
    }
}
