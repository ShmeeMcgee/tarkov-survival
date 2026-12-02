using System;
using System.Collections.Generic;
using System.Linq;
using Comfort.Common;
using EFT;
using EFT.Ballistics;
using EFT.HealthSystem;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Wooden spikes (Dec 2): a square of sharpened stakes on the ground. Anyone who moves across it - a scav, a raider,
    // you - takes leg damage for every step. Bots do not know it is there (it is not an obstacle to their pathfinding),
    // which is the point: lay them in the gaps of your perimeter. Standing still on them does nothing.
    internal sealed class SpikeTrap : MonoBehaviour
    {
        internal const float OwnDamage = 10f, OtherDamage = 30f, Tick = .25f, Half = .8f;
        internal static int Stabbed, OthersStabbed;   // QA counters
        internal static string LastVictim, LastError; // QA
        private static float nextWarning;
        private readonly Dictionary<string, Vector3> last = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        private float next; private int side;
        internal Vector3 Centre;

        private void Update()
        {
            if (Time.time < next) return;
            next = Time.time + Tick;
            if (!Singleton<GameWorld>.Instantiated) return;
            var world = Singleton<GameWorld>.Instance;
            List<Player> players;
            try { players = world.AllAlivePlayersList.Where(p => p != null).ToList(); } catch (Exception) { return; }
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var player in players)
            {
                var at = player.Position;
                // Everyone within a few metres is followed, so a runner who is on the spikes for a single tick still counts
                // as having moved onto them.
                if ((at - Centre).sqrMagnitude > 16f) continue;
                string id = player.ProfileId ?? player.GetInstanceID().ToString();
                seen.Add(id);
                bool known = last.TryGetValue(id, out var before);
                last[id] = at;
                if (Mathf.Abs(at.x - Centre.x) > Half || Mathf.Abs(at.z - Centre.z) > Half || at.y < Centre.y - .5f || at.y > Centre.y + .9f) continue;
                // Standing still on them does nothing: damage needs movement since the last tick.
                if (!known || (at - before).sqrMagnitude < .1f * .1f) continue;
                Stab(world, player, at, Centre, side++);
            }
            if (last.Count > seen.Count) foreach (var gone in last.Keys.Where(key => !seen.Contains(key)).ToList()) last.Remove(gone);
        }

        // One step on the spikes. Static so the lab can run the exact same hit on a bot that will not walk where it is told.
        internal static bool Stab(GameWorld world, Player player, Vector3 at, Vector3 centre, int step)
        {
            try
            {
                if (!(player.HealthController is ActiveHealthController health) || !health.IsAlive) return false;
                var leg = (step & 1) == 0 ? EBodyPart.LeftLeg : EBodyPart.RightLeg;
                float amount = player.IsYourPlayer ? OwnDamage : OtherDamage;
                var info = new DamageInfo { Damage = amount, HitPoint = at + Vector3.up * .3f, Direction = Vector3.up, HitNormal = Vector3.down, MasterOrigin = centre };
                if (Enum.TryParse("Barbed", out EDamageType barbed)) info.DamageType = barbed;
                // Bots need to know who hurt them (their damage handling expects an attacker): the spikes are yours.
                if (!player.IsYourPlayer && world.MainPlayer != null)
                    try { info.Player = world.GetAlivePlayerBridgeByProfileID(world.MainPlayer.ProfileId); } catch (Exception) { }
                health.ApplyDamage(leg, amount, info);
                Stabbed++; LastVictim = player.IsYourPlayer ? "you" : (player.Profile?.Info?.Settings?.Role.ToString() ?? "other");
                if (!player.IsYourPlayer) OthersStabbed++;
                SurvivalFeedback.WorldSound("body_drop_wood_thin_0" + (1 + (Stabbed % 4)), at, .7f);
                if (player.IsYourPlayer && Time.time >= nextWarning)
                {
                    nextWarning = Time.time + 6f;
                    SurvivalFeedback.Report("Spikes! They cannot tell friend from foe - walk around them.");
                }
                return true;
            }
            catch (Exception error) { LastError = error.GetType().Name + ": " + error.Message; return false; }
        }
    }
}
