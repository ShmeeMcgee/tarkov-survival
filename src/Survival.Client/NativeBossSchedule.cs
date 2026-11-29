using System;
using System.Collections.Generic;
using System.Linq;
using BepInEx.Logging;
using EFT;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Boss return schedules, client half (Claude, 2026-11-23): reports bosses that died on the current map so the
    // server leaves them out of the next generated copy of this map until their return time
    // (SurvivalBossSchedule). Survival characters only. Any boss death counts, whoever killed it.
    internal sealed class NativeBossSchedule
    {
        private readonly ManualLogSource log;
        private readonly HashSet<string> reported = new HashSet<string>(StringComparer.Ordinal);
        private GameWorld world;
        private float nextCheck;
        private bool busy;
        internal string LastResult { get; private set; } = "";

        internal NativeBossSchedule(ManualLogSource log) { this.log = log; }

        internal void Tick(GameWorld current, Player player)
        {
            try
            {
                if (busy || current == null || player == null || !player.IsYourPlayer || !SurvivalProfile.Matches(player.ProfileId)) return;
                if (!ReferenceEquals(current, world)) { world = current; reported.Clear(); nextCheck = Time.realtimeSinceStartup + 10f; }
                if (Time.realtimeSinceStartup < nextCheck) return;
                nextCheck = Time.realtimeSinceStartup + 5f;
                var dead = new List<string>();
                foreach (var other in current.AllPlayersEverExisted)
                {
                    if (other == null || other.IsYourPlayer || other.Profile?.Info?.Settings == null) continue;
                    string role = other.Profile.Info.Settings.Role.ToString();
                    if (!role.StartsWith("boss", StringComparison.OrdinalIgnoreCase) || other.HealthController?.IsAlive != false) continue;
                    if (reported.Add(other.ProfileId)) dead.Add(role);
                }
                if (dead.Count > 0) Report(current.LocationId, dead);
            }
            catch (Exception error) { log.LogWarning("Boss schedule check failed: " + error.Message); }
        }

        internal async void Report(string map, List<string> bosses)
        {
            busy = true;
            try
            {
                string body = new JObject { ["Map"] = map, ["Bosses"] = new JArray(bosses.Distinct()) }.ToString(Formatting.None);
                var reply = JObject.Parse(await RequestHandler.PostJsonAsync("/survival/boss/killed", body));
                LastResult = (bool)reply["Recorded"] ? "recorded " + string.Join(", ", bosses) + " on " + map : "refused: " + reply["Reason"];
                log.LogInfo("Boss schedule: " + LastResult + ".");
            }
            catch (Exception error) { LastResult = "failed: " + error.Message; log.LogWarning("Boss schedule report failed: " + error.Message); }
            finally { busy = false; }
        }
    }
}
