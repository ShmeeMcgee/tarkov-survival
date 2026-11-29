using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Neutral ground at trader camps. The traders supply the local scavs too, so ordinary scavs keep a code at their
    // camps: within a short radius they will not START a fight with the player, and scavs already hunting the player
    // stand down when the player walks in. It is a code of conduct, not invulnerability: bosses, followers, Raiders,
    // Rogues and PMC bots ignore it, and if the player harms a scav inside a camp's ground, that camp's truce is
    // broken for a while and the native AI reacts normally.
    internal sealed class NativeTraderTruce
    {
        private static NativeTraderTruce active;
        private readonly ConfigEntry<bool> enabled;
        private readonly ConfigEntry<float> radius;
        private readonly ConfigEntry<float> brokenSeconds;
        private readonly ManualLogSource log;
        private readonly Func<IEnumerable<KeyValuePair<string, GameObject>>> camps;
        private readonly Dictionary<string, float> brokenUntil = new Dictionary<string, float>(StringComparer.Ordinal);
        private string currentCamp;
        private bool protectedNow;      // cached per frame: the hooks below run very often
        private string mainProfile;
        private float noticeUntil;
        private string notice;
        private GUIStyle noticeStyle;

        internal NativeTraderTruce(ConfigFile config, ManualLogSource log, Harmony harmony, Func<IEnumerable<KeyValuePair<string, GameObject>>> camps)
        {
            this.log = log; this.camps = camps;
            enabled = config.Bind("WorldTraders", "EnableCampTruce", true,
                "Ordinary scavs will not start fights at trader camps, and stand down when you arrive. Harming a scav there breaks that camp's truce for a while. Bosses, Raiders, Rogues and PMC bots ignore it.");
            radius = config.Bind("WorldTraders", "CampTruceRadius", 25f, "Neutral ground radius around each trader camp, in metres.");
            brokenSeconds = config.Bind("WorldTraders", "CampTruceBrokenSeconds", 180f, "How long a camp's truce stays broken after you harm a scav there.");
            active = this;
            harmony.Patch(AccessTools.DeclaredMethod(typeof(BotsGroup), nameof(BotsGroup.AddEnemy)),
                prefix: new HarmonyMethod(typeof(NativeTraderTruce), nameof(BeforeAddEnemy)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(BotsGroup), nameof(BotsGroup.CheckAndAddEnemy)),
                prefix: new HarmonyMethod(typeof(NativeTraderTruce), nameof(BeforeCheckAndAddEnemy)));
            // Default disposition (the same native check behind friendly-scav loyalty): not an enemy on neutral ground.
            harmony.Patch(AccessTools.DeclaredMethod(typeof(BotsGroup), nameof(BotsGroup.IsPlayerEnemy)),
                prefix: new HarmonyMethod(typeof(NativeTraderTruce), nameof(BeforeIsPlayerEnemy)));
            harmony.Patch(AccessTools.DeclaredMethod(typeof(Player), nameof(Player.ApplyDamageInfo)),
                postfix: new HarmonyMethod(typeof(NativeTraderTruce), nameof(AfterDamage)));
        }

        internal string CurrentCamp => currentCamp;
        internal bool IsBroken(string trader) => trader != null && brokenUntil.TryGetValue(trader, out var until) && Time.realtimeSinceStartup < until;

        internal void Update(GameWorld world, Player player)
        {
            if (!enabled.Value || world == null || player == null || player.HealthController?.IsAlive != true || !SurvivalProfile.Matches(player.ProfileId))
            { currentCamp = null; protectedNow = false; return; }
            string inside = CampAt(player.Position);
            mainProfile = player.ProfileId;
            protectedNow = inside != null && !IsBroken(inside);
            if (inside != currentCamp)
            {
                currentCamp = inside;
                if (inside != null)
                {
                    string name = NativeTraderRoster.NameOf(inside);
                    if (IsBroken(inside)) Notify("You broke the truce at " + name + "'s camp. The scavs here remember.");
                    else
                    {
                        Notify("Neutral ground — " + name + "'s camp. Local scavs won't start trouble here.");
                        int calmed = StandDown(world, player);
                        if (calmed > 0) log.LogInfo($"Camp truce at {name}: {calmed} scav group(s) stood down.");
                    }
                }
            }
        }

        private string CampAt(Vector3 position)
        {
            float limit = radius.Value * radius.Value;
            foreach (var camp in camps())
                if (camp.Value != null && (camp.Value.transform.position - position).sqrMagnitude <= limit) return camp.Key;
            return null;
        }

        private bool Protects(IPlayer person, BotsGroup group) =>
            protectedNow && person != null && group != null && person.ProfileId == mainProfile && OrdinaryScavGroup(group);

        // Bosses, followers, Raiders, Rogues and PMC bots keep native behaviour.
        private static bool OrdinaryScavGroup(BotsGroup group)
        {
            var role = group.InitialBotType;
            return role == WildSpawnType.assault || role == WildSpawnType.marksman || role == WildSpawnType.cursedAssault;
        }

        private int StandDown(GameWorld world, Player player)
        {
            var person = (IPlayer)(object)player; // avoids a compile-time dependency on the voice-chat interface
            var groups = new HashSet<BotsGroup>();
            foreach (var bot in world.AllAlivePlayersList)
            {
                var group = bot?.AIData?.BotOwner?.BotsGroup;
                if (group != null && group.IsEnemy(person) && OrdinaryScavGroup(group)) groups.Add(group);
            }
            foreach (var group in groups)
            {
                try { group.RemoveEnemy(person, EBotEnemyCause.addPlayer); }
                catch (Exception error) { log.LogWarning("A scav group could not stand down: " + error.Message); }
            }
            return groups.Count;
        }

        private static bool BeforeAddEnemy(BotsGroup __instance, IPlayer person, ref bool __result)
        {
            if (active?.Protects(person, __instance) != true) return true;
            __result = false; return false;
        }

        private static bool BeforeIsPlayerEnemy(BotsGroup __instance, IPlayer player, ref bool __result)
        {
            if (active?.Protects(player, __instance) != true) return true;
            __result = false; return false;
        }

        private static bool BeforeCheckAndAddEnemy(BotsGroup __instance, IPlayer player, ref bool __result)
        {
            if (active?.Protects(player, __instance) != true) return true;
            __result = false; return false;
        }

        // The player harming a scav on neutral ground breaks that camp's truce.
        private static void AfterDamage(Player __instance, EFT.Ballistics.DamageInfo damageInfo)
        {
            var self = active;
            if (self == null || __instance == null || __instance.IsYourPlayer || __instance.Side != EPlayerSide.Savage) return;
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            var main = world?.MainPlayer;
            if (main == null || damageInfo.Player?.iPlayer?.ProfileId != main.ProfileId || !SurvivalProfile.Matches(main.ProfileId)) return;
            string camp = self.CampAt(main.Position) ?? self.CampAt(__instance.Position);
            if (camp == null || self.IsBroken(camp)) return;
            self.brokenUntil[camp] = Time.realtimeSinceStartup + self.brokenSeconds.Value;
            self.protectedNow = false;
            self.Notify("You broke the truce at " + NativeTraderRoster.NameOf(camp) + "'s camp!");
            self.log.LogInfo("Camp truce broken at " + NativeTraderRoster.NameOf(camp) + " for " + self.brokenSeconds.Value + "s.");
        }

        private void Notify(string text) { notice = text; noticeUntil = Time.realtimeSinceStartup + 5f; }

        internal void Draw()
        {
            if (notice == null || Time.realtimeSinceStartup > noticeUntil) return;
            if (noticeStyle == null)
                noticeStyle = new GUIStyle(GUI.skin.label) { fontSize = 16, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(.9f, .84f, .62f) } };
            float alpha = Mathf.Clamp01(noticeUntil - Time.realtimeSinceStartup);
            var old = GUI.color; GUI.color = new Color(1, 1, 1, alpha);
            GUI.Label(new Rect(0, Screen.height * .18f, Screen.width, 30), notice, noticeStyle);
            GUI.color = old;
        }

        internal void Reset() { currentCamp = null; protectedNow = false; brokenUntil.Clear(); notice = null; }
    }
}
