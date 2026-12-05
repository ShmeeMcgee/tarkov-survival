using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT;
using EFT.Airdrop;
using EFT.Communications;
using EFT.InventoryLogic;
using EFT.SynchronizableObjects;
using EFT.UI;
using HarmonyLib;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Supply drops (Dec 3, off by default - needs Shmees): every so often a plane flies over the map you are on and
    // drops a crate by parachute somewhere MinDistance-MaxDistance metres from you, never within 150 m of one of your
    // bedrolls. It is the game's own airdrop (plane, parachute, crate, loot table from the SPT airdrop settings) called
    // through GameWorld.InitAirdrop on one of the map's own airdrop points, which we pick. A toast says it is coming and
    // roughly where, and a second one when the crate is down. The interval counts real (wall-clock) minutes and is saved, so a
    // restart does not bring the next drop forward. The crate belongs to the map you are on: leave and it is gone.
    internal sealed class SupplyDrop
    {
        internal static SupplyDrop Current;   // QA
        private readonly ConfigEntry<bool> enabled;
        private readonly ConfigEntry<int> minutes, minDistance, maxDistance, chance, standardWeight, rareWeight, topWeight, contest;
        private readonly ManualLogSource log;

        // Maps with no sky or no airdrop points.
        private static readonly HashSet<string> Indoor = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "factory4_day", "factory4_night", "laboratory", "Labyrinth" };

        private GameWorld world; private Player target;
        private HashSet<int> before; private SynchronizableObject crate;
        private Vector3 aim, lastCratePos; private float sentAt, nextCheck, stillSince = -1f;
        private bool inbound, filled;
        internal bool Filled => filled;   // QA
        private Task<List<Item>> kit; private string kitTier; private List<(string Template, string Note)> kitList;
        private readonly List<BotOwner> contesters = new List<BotOwner>(); private float nextContest, contestUntil;
        internal string LastTier; internal int LastPlaced, LastDropped, LastContesters;   // QA
        internal readonly List<string> LastKit = new List<string>();                      // QA
        internal int[] Weights => new[] { standardWeight.Value, rareWeight.Value, topWeight.Value };

        internal string State => inbound ? (crate == null ? "Inbound" : "Falling") : "Idle";   // QA
        internal Vector3 Aim => aim;                                                           // QA
        internal string LastMessage;                                                           // QA
        internal Vector3? CratePosition => crate != null ? crate.transform.position : (Vector3?)null;   // QA
        internal int Landed;                                                                   // QA

        internal SupplyDrop(ConfigFile config, ManualLogSource log)
        {
            this.log = log;
            enabled = config.Bind("SupplyDrop", "Enabled", false,
                "Supply drops (new, off by default): now and then a plane drops a crate by parachute a few hundred metres from you (outdoor maps only) - the way to get guns and armour better than any camp sells. A message says it is coming and roughly where; nearby scavs go for it too.");
            minutes = config.Bind("SupplyDrop", "MinutesBetweenDrops", 60, "Real minutes between chances of a drop (10-240). Saved, so restarting does not bring the next one forward.");
            chance = config.Bind("SupplyDrop", "ChancePercent", 60, "When the timer comes round, the chance a plane actually comes (0-100). Otherwise the timer starts again.");
            standardWeight = config.Bind("SupplyDrop", "StandardWeight", 70, "How often a crate is Standard: a mid-tier gun (AKS-74U, AK-74N, AKM, MP5), maybe class 4 armour or a helmet, meds.");
            rareWeight = config.Bind("SupplyDrop", "RareWeight", 25, "How often a crate is Rare: an AK-74M, M4A1, HK 416, AK-103 or Mk47 with good ammo, likely armour (Korund, Slick, Trooper), maybe a helmet.");
            topWeight = config.Bind("SupplyDrop", "TopWeight", 5, "How often a crate is Top: an MDR, RSASS or SVDS, top armour (Hexgrid, Slick, Korund), likely an Altyn or Fast MT.");
            contest = config.Bind("SupplyDrop", "ContestingScavs", 3, "How many scavs already on the map (within 450 m) head for a falling crate (0-6). Grab it before they do.");
            minDistance = config.Bind("SupplyDrop", "MinDistance", 200, "Closest a crate lands to you, in metres (100-1000).");
            maxDistance = config.Bind("SupplyDrop", "MaxDistance", 700, "Farthest a crate lands from you, in metres (200-2000).");
            Current = this;
        }

        internal void Tick(GameWorld world, Player player)
        {
            try
            {
                if (inbound && (world != this.world || player != target)) { Reset("map changed"); return; }
                if (contesters.Count > 0 && herdWorld != world) { foreach (var bot in contesters) BaseRaid.Uncontest(bot); contesters.Clear(); }
                if (contesters.Count > 0) Herd();
                if (inbound) { Follow(); return; }
                if (!enabled.Value || Time.realtimeSinceStartup < nextCheck) return;
                nextCheck = Time.realtimeSinceStartup + 10f;
                if (world == null || player == null || !player.IsYourPlayer || player.HealthController?.IsAlive != true ||
                    !SurvivalProfile.Matches(player.ProfileId) || Indoor.Contains(world.LocationId ?? "") || !NativeCheckpointRestore.CanCheckpoint(world))
                    return;
                if (SecondsUntilReady(player.ProfileId) > 0) return;
                if (UnityEngine.Random.Range(0, 100) >= Mathf.Clamp(chance.Value, 0, 100))
                { Remember(player.ProfileId); log.LogInfo("Supply drop: no plane this time (" + chance.Value + "% chance); next chance in " + minutes.Value + " min."); return; }
                if (!Send(world, player, false)) nextCheck = Time.realtimeSinceStartup + 300f;
            }
            catch (Exception error) { log.LogWarning("Supply drop: " + error.GetBaseException().Message); Reset("error"); nextCheck = Time.realtimeSinceStartup + 300f; }
        }

        // Picks a landing point and calls the plane. QA passes force=true to skip the toggle and the timer.
        internal bool Send(GameWorld world, Player player, bool force)
        {
            if (inbound || world == null || player == null) return false;
            if (!force && Indoor.Contains(world.LocationId ?? "")) return false;
            var processor = world.SynchronizableObjectLogicProcessor;
            var manager = processor == null ? null : Traverse.Create(processor).Field("ServerAirdropManager").GetValue<object>();
            if (manager == null) { log.LogInfo("Supply drop: no airdrop manager on " + world.LocationId + "."); return false; }
            var points = Traverse.Create(manager).Field("_airdropPoints").GetValue<List<AirdropPoint>>();
            if (points == null || points.Count == 0) { log.LogInfo("Supply drop: no airdrop points left on " + world.LocationId + "."); return false; }

            float lo = Mathf.Clamp(minDistance.Value, 100, 1000), hi = Mathf.Max(lo + 100f, Mathf.Clamp(maxDistance.Value, 200, 2000));
            var beds = Beds(world, player);
            var at = player.Position;
            var candidates = points.Where(p => p != null).Select(p => p.transform.position).Where(p =>
            {
                float d = Flat(p - at).magnitude;
                return d >= lo && d <= hi && beds.All(b => Flat(p - b).sqrMagnitude >= 150f * 150f);
            }).ToList();
            if (candidates.Count == 0) { log.LogInfo("Supply drop: no airdrop point " + lo + "-" + hi + " m from the player on " + world.LocationId + " (" + points.Count + " points)."); return false; }
            aim = candidates[UnityEngine.Random.Range(0, candidates.Count)];

            before = new HashSet<int>(UnityEngine.Object.FindObjectsOfType<AirdropSynchronizableObject>().Select(o => o.GetInstanceID()));
            world.InitAirdrop(null, true, aim);   // takeNearbyPoint: the point nearest aim, i.e. the one we picked
            this.world = world; target = player; crate = null; inbound = true; sentAt = Time.realtimeSinceStartup; stillSince = -1f; filled = false;
            // Roll and build the crate's contents while the plane is on its way.
            var table = DropLoot.Load(log); var roll = DropLoot.Roll(table, Weights);
            kitTier = roll.Tier; kitList = roll.Items; kit = DropLoot.Build(roll.Items.Select(i => i.Template), log);
            Remember(player.ProfileId);
            float distance = Flat(aim - at).magnitude;
            Toast("Supply drop inbound: a plane is bringing a crate down about " + Round(distance) + " m " + Where(player, aim) + ".", true);
            log.LogInfo("Supply drop: plane called on " + world.LocationId + ", aiming " + aim.ToString("F0") + " (" + Mathf.RoundToInt(distance) + " m from the player, " + candidates.Count + " points in range).");
            return true;
        }

        // Finds our crate once the plane lets it go, and says so once it has stopped falling.
        private void Follow()
        {
            float now = Time.realtimeSinceStartup;
            if (crate == null)
            {
                crate = UnityEngine.Object.FindObjectsOfType<AirdropSynchronizableObject>()
                    .Where(o => o != null && !before.Contains(o.GetInstanceID()))
                    .OrderBy(o => Flat(o.transform.position - aim).sqrMagnitude).FirstOrDefault();
                if (crate != null) { lastCratePos = crate.transform.position; log.LogInfo("Supply drop: crate released at " + lastCratePos.ToString("F0") + "."); SendScavs(); }
                else if (now - sentAt > 180f) { Reset("no crate after 3 minutes"); }
                return;
            }
            if (crate == null || !crate.gameObject.activeInHierarchy) { Reset("crate gone"); return; }
            var pos = crate.transform.position;
            if (Mathf.Abs(pos.y - lastCratePos.y) < .05f && (pos - lastCratePos).sqrMagnitude < .01f) { if (stillSince < 0f) stillSince = now; }
            else stillSince = -1f;
            lastCratePos = pos;
            if ((stillSince >= 0f && now - stillSince >= 3f) || now - sentAt > 300f)
            {
                Landed++;
                FillCrate();
                float distance = target != null ? Flat(pos - target.Position).magnitude : 0f;
                Toast("The supply crate is down, about " + Round(distance) + " m " + (target != null ? Where(target, pos) : "away") + ". It stays until you leave this map.", false);
                SurvivalFeedback.Sound(EUISoundType.QuestCompleted);
                log.LogInfo("Supply drop: crate landed at " + pos.ToString("F0") + ", " + Mathf.RoundToInt(distance) + " m from the player.");
                inbound = false; crate = null; before = null; world = null; target = null;
            }
        }

        // The rolled kit goes into the crate once it is down (the game fills it with its own loot on the way; ours replaces it).
        private void FillCrate()
        {
            try
            {
                var box = crate?.GetComponentInChildren<EFT.Interactive.LootableContainer>(true);
                if (box == null || kit == null) { log.LogWarning("Supply drop: no container or kit to fill."); return; }
                if (!kit.IsCompleted) { log.LogWarning("Supply drop: kit not ready at landing; the crate keeps the game's loot."); return; }
                if (kit.IsFaulted) { log.LogWarning("Supply drop: kit failed: " + kit.Exception?.GetBaseException().Message); return; }
                int placed = DropLoot.Fill(box, kit.Result, out int dropped);
                filled = true; LastTier = kitTier; LastPlaced = placed; LastDropped = dropped;
                LastKit.Clear(); LastKit.AddRange(kitList.Select(i => i.Note));
                log.LogInfo("Supply drop: " + kitTier + " crate - " + string.Join(", ", kitList.Select(i => i.Note)) + " (" + placed + " placed" + (dropped > 0 ? ", " + dropped + " did not fit" : "") + ").");
            }
            catch (Exception error) { log.LogWarning("Supply drop: filling the crate failed: " + error.GetBaseException().Message); }
        }

        // Scavs already on the map near the drop go for it: they walk to the landing spot and fight anyone there.
        private Vector3 contestPoint; private GameWorld herdWorld;
        private void SendScavs()
        {
            contesters.Clear(); LastContesters = 0;
            int wanted = Mathf.Clamp(contest.Value, 0, 6);
            if (wanted == 0 || world == null) return;
            contestPoint = BaseRaid.Walkable(aim, 40f);
            var scavs = world.AllAlivePlayersList.Where(p => p != null && !p.IsYourPlayer && p.HealthController?.IsAlive == true &&
                    p.AIData?.BotOwner != null && p.Profile?.Info?.Settings?.Role == WildSpawnType.assault)
                .Select(p => (bot: p.AIData.BotOwner, d: Flat(p.Position - aim).magnitude)).Where(x => x.d <= 450f).OrderBy(x => x.d).Take(wanted).ToList();
            foreach (var scav in scavs) { try { BaseRaid.Contest(scav.bot, contestPoint, log); contesters.Add(scav.bot); } catch (Exception) { } }
            herdWorld = world; LastContesters = contesters.Count; nextContest = Time.realtimeSinceStartup + 15f; contestUntil = Time.realtimeSinceStartup + 360f;
            log.LogInfo("Supply drop: " + contesters.Count + " scav(s) heading for the crate" + (scavs.Count > 0 ? " (nearest " + Mathf.RoundToInt(scavs[0].d) + " m)" : "") + ".");
        }

        // Every 15 s the contesting scavs are pointed at the crate again, until they are there or six minutes pass.
        private void Herd()
        {
            if (Time.realtimeSinceStartup < nextContest) return;
            nextContest = Time.realtimeSinceStartup + 15f;
            bool over = Time.realtimeSinceStartup > contestUntil;
            foreach (var bot in contesters.ToList())
            {
                var p = bot?.GetPlayer;
                if (over || p == null || p.HealthController?.IsAlive != true || (p.Position - contestPoint).sqrMagnitude < 12f * 12f)
                { BaseRaid.Uncontest(bot); contesters.Remove(bot); continue; }
                try { BaseRaid.Contest(bot, contestPoint, log); } catch (Exception) { }
            }
        }
        internal IEnumerable<Player> Contesters => contesters.Select(b => b?.GetPlayer).Where(p => p != null);   // QA

        private void Reset(string why)
        {
            if (inbound) log.LogInfo("Supply drop: stopped following (" + why + ").");
            inbound = false; crate = null; before = null; world = null; target = null; stillSince = -1f;
            foreach (var bot in contesters) BaseRaid.Uncontest(bot);
            contesters.Clear();
        }

        private static Vector3 Flat(Vector3 v) => new Vector3(v.x, 0f, v.z);
        private static int Round(float metres) => Mathf.Max(10, Mathf.RoundToInt(metres / 10f) * 10);

        // "ahead of you", "to your right", ... from where the player is looking right now.
        private static string Where(Player player, Vector3 point)
        {
            var look = Flat(player.LookDirection); var to = Flat(point - player.Position);
            if (look.sqrMagnitude < .001f || to.sqrMagnitude < .001f) return "away";
            float angle = Vector3.SignedAngle(look, to, Vector3.up);
            if (angle >= -30f && angle <= 30f) return "ahead of you";
            if (angle > 30f && angle < 150f) return angle < 60f ? "ahead to your right" : angle > 120f ? "behind you to the right" : "to your right";
            if (angle < -30f && angle > -150f) return angle > -60f ? "ahead to your left" : angle < -120f ? "behind you to the left" : "to your left";
            return "behind you";
        }

        private void Toast(string text, bool warning)
        {
            LastMessage = text;
            try
            {
                if (warning) NotificationManager.DisplayWarningNotification(text, ENotificationDurationType.Long);
                else NotificationManager.DisplayMessageNotification(text, ENotificationDurationType.Long, ENotificationIconType.Alert, null);
            }
            catch (Exception) { }
        }

        private static List<Vector3> Beds(GameWorld world, Player player)
        {
            var store = new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"), player.ProfileId);
            return store.LoadBedrolls().Where(b => b?.Position != null && string.Equals(b.Position.Map, world.LocationId, StringComparison.OrdinalIgnoreCase))
                .Select(b => new Vector3(b.Position.X, b.Position.Y, b.Position.Z)).ToList();
        }

        // Last drop per profile, unix seconds: "profile seconds" lines. A profile with no line yet gets its first drop
        // five minutes after the feature is switched on.
        private static string DropsPath => Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "supply-drops.txt");
        internal long SecondsUntilReady(string profile)
        {
            long interval = Mathf.Clamp(minutes.Value, 10, 240) * 60L, now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            try
            {
                if (File.Exists(DropsPath))
                    foreach (var line in File.ReadAllLines(DropsPath))
                    {
                        var parts = line.Split(' ');
                        if (parts.Length == 2 && parts[0] == profile && long.TryParse(parts[1], out long last))
                            return Math.Max(0, last + interval - now);
                    }
                Remember(profile, now - interval + 300);
                return 300;
            }
            catch (Exception) { return 300; }
        }
        private static void Remember(string profile, long? at = null)
        {
            try
            {
                var lines = File.Exists(DropsPath) ? File.ReadAllLines(DropsPath).Where(line =>
                {
                    var parts = line.Split(' ');
                    return parts.Length == 2 && parts[0] != profile;
                }).ToList() : new List<string>();
                lines.Add(profile + " " + (at ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()));
                Directory.CreateDirectory(Path.GetDirectoryName(DropsPath));
                string temp = DropsPath + ".tmp";
                File.WriteAllLines(temp, lines);
                if (File.Exists(DropsPath)) File.Delete(DropsPath);
                File.Move(temp, DropsPath);
            }
            catch (Exception) { }
        }
    }
}
