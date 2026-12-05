using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.Communications;
using EFT.Game.Spawning;
using EFT.UI;
using HarmonyLib;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Raid night (Dec 3, off by default - needs Shmees): at night, once you have spent a minute inside your own base
    // (see InBase), a scav party (3 by default) arrives through the native spawner 120-400 m out, never in view, and a
    // warning toast tells you they are coming. They walk in along the navmesh - a trail of "go and check" places, a new
    // one each time they reach the last - and fight with their normal AI once they see you. Your walls (they cut the
    // bots' paths), gates, bars, reinforced walls and spikes are what hold them off. Toasts count the raiders down
    // ("Raid repelled" at the end; "pulled back" after 10 minutes). One raid per map per cooldown, saved so a restart
    // does not bring the next one forward.
    // Hard rule (Shmees): a raid never touches your base while you are away. It only runs live with you in base; leave
    // (15 s outside StayReach), fast travel, die or quit and it ends, and every ending despawns the whole party.
    // Nothing about a raid is saved except the cooldown time, so loading a save never resumes one.
    internal sealed class BaseRaid
    {
        internal static BaseRaid Current;   // QA
        private readonly ConfigEntry<bool> enabled;
        private readonly ConfigEntry<int> party, cooldown;
        private readonly ManualLogSource log;

        private enum Phase { Idle, Spawning, Active }
        private Phase phase = Phase.Idle;
        private GameWorld world; private Player target; private Vector3 home; private string map;
        private float atBaseSince = -1f, nextCheck, spawnAt, nextAttempt, nextSteer, endsAt;
        private int attempts, downReported;
        private bool loading, pointWarned, anywhere;
        private float awaySince = -1f, nextBaseCheck;
        internal int LastRemoved;   // QA
        private const float InsideReach = 5f, StayReach = 30f;

        // "In your base": standing on or right beside one of your own base pieces on this map - a foundation, triangle,
        // bedroll, storage box or workbench (InsideReach horizontally, from 2 m below to 9 m above it, so an upper storey
        // counts) - with one of your bedrolls within 60 m of you. A raid starts only there; once it is on you may fight
        // from the yard, walls or the slope out to StayReach of any of those pieces.
        private float nextFoundations; private string foundationsMap; private List<Vector3> foundations = new List<Vector3>();
        internal bool InBase(GameWorld world, Player player, float reach)
        {
            if (world == null || player == null) return false;
            if (foundationsMap != world.LocationId + player.ProfileId || Time.realtimeSinceStartup >= nextFoundations)
            {
                nextFoundations = Time.realtimeSinceStartup + 5f; foundationsMap = world.LocationId + player.ProfileId;
                var store = new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"), player.ProfileId);
                var map = world.LocationId;
                foundations = store.LoadFoundations(map).Concat(store.LoadTriangles(map)).Concat(store.LoadStorage(map))
                    .Concat(store.LoadWorkbenches(map))
                    .Concat(store.LoadBedrolls().Where(b => b?.Position != null && string.Equals(b.Position.Map, map, StringComparison.OrdinalIgnoreCase)))
                    .Where(b => b?.Position != null).Select(b => new Vector3(b.Position.X, b.Position.Y, b.Position.Z)).ToList();
            }
            var at = player.Position; bool near = false;
            foreach (var piece in foundations)
            {
                float dy = at.y - piece.y;
                if (dy < -2f || dy > 9f) continue;
                if ((new Vector2(at.x - piece.x, at.z - piece.z)).sqrMagnitude <= reach * reach) { near = true; break; }
            }
            return near && NearestBed(world, player, out var bed) && (bed - at).sqrMagnitude <= 60f * 60f;
        }
        private BotSpawner hooked, raisedOn;
        private int raisedBy;
        private readonly HashSet<string> raiderIds = new HashSet<string>(StringComparer.Ordinal);
        private readonly List<Raider> raiders = new List<Raider>();

        internal string State => phase.ToString();     // QA
        internal int Expected => raiderIds.Count;      // QA
        internal int Arrived => raiders.Count;         // QA
        internal int Down => raiders.Count(r => !Alive(r.Player));   // QA
        internal Vector3 Home => home;                  // QA
        internal string LastMessage;                    // QA
        internal readonly List<string> Steers = new List<string>();   // QA: "id distance" each steer

        private sealed class Raider { internal Player Player; internal BotOwner Bot; internal Vector3? Crumb; internal float CrumbAt; }

        internal BaseRaid(ConfigFile config, ManualLogSource log)
        {
            this.log = log;
            enabled = config.Bind("BaseRaid", "Enabled", false,
                "Raid night (new, off by default): at night, after a minute inside your own base (on or beside your foundations, bedroll, storage or workbench, with a bedroll nearby), a small party of scavs comes for it. Walls, gates, bars and spikes hold them off. Raids only happen with you there: leave and they turn back - nothing at your base is ever touched while you are away.");
            party = config.Bind("BaseRaid", "PartySize", 3, "How many scavs come in a raid (1-5).");
            cooldown = config.Bind("BaseRaid", "MinutesBetweenRaids", 60, "Real minutes before the same map can be raided again (10-1440).");
            Current = this;
        }

        internal void Tick(GameWorld world, Player player)
        {
            try
            {
                if (phase != Phase.Idle && (world != this.world || player != target || player == null || player.HealthController?.IsAlive != true))
                { Stop("ended (player gone)"); return; }
                switch (phase)
                {
                    case Phase.Idle: Watch(world, player); break;
                    case Phase.Spawning: TrySpawn(); Steer(); break;
                    case Phase.Active: Steer(); break;
                }
            }
            catch (Exception error) { log.LogWarning("Raid night: " + error.GetBaseException().Message); Stop("error"); }
        }

        // Natural trigger: night, a Survival character inside their own base (InBase) for a minute, cooldown over.
        private void Watch(GameWorld world, Player player)
        {
            if (!enabled.Value || Time.realtimeSinceStartup < nextCheck) return;
            nextCheck = Time.realtimeSinceStartup + 2f;
            if (world == null || player == null || !player.IsYourPlayer || player.HealthController?.IsAlive != true ||
                !SurvivalProfile.Matches(player.ProfileId) || !Night(world) || !NativeCheckpointRestore.CanCheckpoint(world))
            { atBaseSince = -1f; return; }
            if (!InBase(world, player, InsideReach)) { atBaseSince = -1f; return; }
            if (atBaseSince < 0f) { atBaseSince = Time.realtimeSinceStartup; return; }
            if (Time.realtimeSinceStartup - atBaseSince < 60f) return;
            if (SecondsUntilReady(player.ProfileId, world.LocationId) > 0) return;
            Begin(world, player, false);
        }

        // Starts a raid now (QA passes force=true to skip the night/at-base/cooldown checks).
        internal bool Begin(GameWorld world, Player player, bool force, bool here = false)
        {
            if (phase != Phase.Idle || world == null || player == null || !SurvivalProfile.Matches(player.ProfileId)) return false;
            if (!force && !enabled.Value) return false;
            if (here || !NearestBed(world, player, out home)) home = player.Position;   // here: QA, the raid comes to where you stand
            anywhere = here; awaySince = -1f;
            walkHome = OnNavMesh(home, 150f);
            this.world = world; target = player; map = world.LocationId;
            raiderIds.Clear(); raiders.Clear(); Steers.Clear(); attempts = 0; downReported = 0;
            int size = Mathf.Clamp(party.Value, 1, 5);
            for (int index = 0; index < size; index++) raiderIds.Add("pending-" + index);   // placeholders until the profiles exist
            // The warning only comes once the party is actually on its way (no false alarms when no safe point is free).
            phase = Phase.Spawning; nextAttempt = 0f; spawnAt = Time.realtimeSinceStartup; endsAt = Time.realtimeSinceStartup + 600f;
            log.LogInfo("Raid night: gathering a party of " + size + " on " + map + ".");
            return true;
        }

        private async void TrySpawn()
        {
            if (loading || Time.realtimeSinceStartup < nextAttempt) return;
            if (raiders.Count > 0 || attempts >= 8)
            {
                if (raiders.Count == 0)
                {
                    log.LogInfo("Raid night: no safe spawn point found; trying again in five minutes.");
                    Stop("no spawn"); nextCheck = Time.realtimeSinceStartup + 300f;
                }
                else phase = Phase.Active;
                return;
            }
            if (!Singleton<AbstractGame>.Instantiated || !(Singleton<AbstractGame>.Instance is LocalGame game)) return;
            var spawner = ((IBotGame)game).BotsController?.BotSpawner;
            if (!NativeScavSpawnPlanner.Current(world, target, spawner)) return;
            attempts++; nextAttempt = Time.realtimeSinceStartup + 6f; loading = true;
            BotCreationData data = null;
            int size = raiderIds.Count;
            try
            {
                Hook(spawner);
                PatchSearch();
                // A full map (the native bot cap) must not stop a raid: the party gets its own room above the cap for the
                // length of the raid, and the cap goes back when it ends.
                if (raisedOn == null) { raisedOn = spawner; raisedBy = size; spawner.SetMaxBots(spawner.MaxBots + size); }
                var parameters = new BotSpawnParams { ShallBeGroup = new ShallBeGroupParams(size > 1, false, size) };
                var request = new GetProfileDataParams(EPlayerSide.Savage, WildSpawnType.assault, BotDifficulty.normal, 0, parameters, true);
                data = await BotCreationData.Create(request, spawner._botCreator, size, spawner);
                if (data == null || phase != Phase.Spawning) { data?.StopSpawn(); return; }
                if (!NativeScavSpawnPlanner.TryPlan(world, target, spawner, data, attempts <= 4 ? 120f : 100f, attempts <= 4 ? 250f : 400f, out var candidate, out string reason))
                { data.StopSpawn(); log.LogInfo("Raid night: attempt " + attempts + " found no point (" + reason + ")."); return; }
                if (!candidate.Recheck(data)) { data.StopSpawn(); return; }
                if (!anywhere && !InBase(world, target, StayReach)) { data.StopSpawn(); log.LogInfo("Raid night: you left your base before the party set out; no raid."); Stop("player left before the party set out"); return; }
                raiderIds.Clear();
                foreach (var profile in data.Profiles) raiderIds.Add(profile.Id);
                var delayed = spawner.TryToSpawnInZoneInner(candidate.Zone, data, data.Profiles.Count, true, true,
                    new List<ISpawnPoint> { candidate.Point }, false);
                if (delayed != null) { data.StopSpawn(); log.LogInfo("Raid night: native admission deferred the party."); return; }
                log.LogInfo("Raid night: party of " + data.Profiles.Count + " sent from " + candidate.Point.Position.ToString("F0") +
                    " (" + Vector3.Distance(candidate.Point.Position, home).ToString("F0") + " m from the base).");
                phase = Phase.Active; spawnAt = Time.realtimeSinceStartup;
                Remember(target.ProfileId, map);
                Toast("Raid night: a scav party is coming for your base. Get behind your walls.", true);
                SurvivalFeedback.Sound(EUISoundType.QuestFailed);
            }
            catch (Exception error) { data?.StopSpawn(); log.LogWarning("Raid night spawn failed: " + error.GetBaseException().Message); }
            finally { loading = false; }
        }

        // Scavs answer a "go and check this" place with the assault-target layer, which for them only holds position or
        // takes cover (its search step is switched off). For raiders - and only raiders - the search step is on, so they
        // actually walk to the place. One narrow patch, attached the first time a raid starts.
        private static readonly HashSet<BotOwner> searching = new HashSet<BotOwner>();
        private static Harmony patches;
        private static AccessTools.FieldRef<object, BotOwner> layerOwner;
        internal static int SearchOverrides;   // QA
        private void PatchSearch() => EnsureSearchPatch(log);

        // Supply drops (Dec 3) reuse the same search step for the scavs that go for a crate.
        private static readonly HashSet<BotOwner> contesting = new HashSet<BotOwner>();
        internal static void Contest(BotOwner bot, Vector3 point, ManualLogSource log)
        {
            EnsureSearchPatch(log);
            contesting.Add(bot); KeepAwake(bot);
            var group = bot.BotsGroup;
            if (group == null) return;
            group.AddPointToSearch(point, 100f, bot, true, true);
            group.CalcGoalForBot(bot);
        }
        internal static void Uncontest(BotOwner bot) { if (bot != null) contesting.Remove(bot); }
        internal static Vector3 Walkable(Vector3 at, float radius) => OnNavMesh(at, radius);

        private static void EnsureSearchPatch(ManualLogSource log)
        {
            if (patches != null) return;
            var layer = AccessTools.TypeByName("AdvAssaultTargetLayer");
            var shall = layer == null ? null : AccessTools.DeclaredMethod(layer, "ShallSearch");
            var owner = AccessTools.Field(AccessTools.TypeByName("BaseLogicLayerSimple"), "_owner");
            if (shall == null || owner == null) { log.LogWarning("Raid night: the scav search step could not be found; raiders may hold back."); patches = new Harmony("com.shmees.tarkovsurvival.raid-night"); return; }
            layerOwner = AccessTools.FieldRefAccess<object, BotOwner>(owner);
            patches = new Harmony("com.shmees.tarkovsurvival.raid-night");
            patches.Patch(shall, prefix: new HarmonyMethod(typeof(BaseRaid), nameof(BeforeShallSearch)));
        }
        private static bool BeforeShallSearch(object __instance, ref bool __result)
        {
            try
            {
                if ((searching.Count == 0 && contesting.Count == 0) || layerOwner == null) return true;
                var bot = layerOwner(__instance);
                if (bot == null || (!searching.Contains(bot) && !contesting.Contains(bot))) return true;
                __result = true; SearchOverrides++;
                return false;
            }
            catch (Exception) { return true; }
        }

        private void Hook(BotSpawner spawner)
        {
            if (hooked == spawner) return;
            if (hooked != null) hooked.OnBotCreated -= Created;
            hooked = spawner; spawner.OnBotCreated += Created;
        }

        private void Created(BotOwner bot)
        {
            try
            {
                var player = bot?.GetPlayer;
                if (player == null || !raiderIds.Contains(player.ProfileId) || raiders.Any(r => r.Player == player)) return;
                raiders.Add(new Raider { Player = player, Bot = bot });
                searching.Add(bot);
                KeepAwake(bot);
            }
            catch (Exception error) { log.LogWarning("Raid night: " + error.GetBaseException().Message); }
        }

        // Every few seconds each raider is told where you are (a sense, not a sighting), and one that has stopped
        // closing in on the base for 15 s is walked towards it. Kills are counted down; the raid ends when all are down.
        private void Steer()
        {
            if (raiders.Count == 0)
            {
                if (phase == Phase.Active && Time.realtimeSinceStartup > spawnAt + 120f) Stop("party never arrived");
                return;
            }
            int down = raiders.Count(r => !Alive(r.Player));
            if (down > downReported)
            {
                downReported = down;
                if (down >= raiderIds.Count) { Toast("Raid repelled: all " + raiderIds.Count + " raiders down.", false); SurvivalFeedback.Sound(EUISoundType.QuestCompleted); Stop("repelled"); return; }
                Toast("Raider down: " + down + " of " + raiderIds.Count + ".", false);
            }
            if (Time.realtimeSinceStartup > endsAt) { Toast("The raiders have pulled back.", false); Stop("timed out"); return; }
            // Raids only happen with you there. Out of your base for 15 s and the party turns back (removed from the map):
            // an empty base is never attacked, and nothing at it is touched.
            if (!anywhere && Time.realtimeSinceStartup >= nextBaseCheck)
            {
                nextBaseCheck = Time.realtimeSinceStartup + 1f;
                if (InBase(world, target, StayReach)) awaySince = -1f;
                else if (awaySince < 0f) awaySince = Time.realtimeSinceStartup;
                else if (Time.realtimeSinceStartup - awaySince >= 15f) { Toast("You left your base: the raiders turned back.", false); Stop("player left the base"); return; }
            }
            if (Time.realtimeSinceStartup < nextSteer) return;
            nextSteer = Time.realtimeSinceStartup + 2f;
            foreach (var raider in raiders)
            {
                if (!Alive(raider.Player) || raider.Bot == null) continue;
                // A new place only once the last one is reached (or after 30 s): every new place starts a fresh look-around.
                bool fresh = raider.Crumb == null || (raider.Player.Position - raider.Crumb.Value).sqrMagnitude < 10f * 10f ||
                    Time.realtimeSinceStartup - raider.CrumbAt > 30f;
                if (fresh) { raider.Crumb = Point(raider.Bot); raider.CrumbAt = Time.realtimeSinceStartup; }
                else KeepAwake(raider.Bot);
                float distance = Vector3.Distance(raider.Player.Position, home);
                if (fresh && Steers.Count < 300)
                {
                    string layer; try { layer = raider.Bot.Brain?.ActiveLayerName() ?? "?"; } catch (Exception) { layer = "-"; }
                    string mover; try { mover = raider.Bot.Mover == null ? "no mover" : raider.Bot.Mover.CurrentState + (raider.Bot.Mover.IsMoving ? " moving" : " still") + (raider.Bot.Mover.Pause ? " paused" : ""); } catch (Exception) { mover = "-"; }
                    Steers.Add(raider.Player.ProfileId.Substring(18) + " " + distance.ToString("F0") + " m " + layer + (raider.Bot.Memory?.HaveEnemy == true ? " enemy" : "") + " | " + mover + " | " + lastPath + " | standby " + raider.Bot.StandBy?.StandByType + " | state " + raider.Bot.BotState);
                }

            }
        }

        // A trail of "go and check this" places (what a gunshot gives a bot), each about 60 m further along the walkable
        // path from the raider to the base, the last one beside you. Scavs walk these on their own and fall back on their
        // normal fighting once they see you. No enemy is pushed on them from afar: a bot that "knows" of an enemy 300 m
        // away just holds its ground.
        private Vector3? Point(BotOwner bot)
        {
            var group = bot?.BotsGroup;
            var self = bot?.GetPlayer;
            if (group == null || target == null || self == null) return null;
            string step = "awake";
            try
            {
                KeepAwake(bot);
                step = "path";
                Vector3 from = OnNavMesh(self.Position, 15f), goal = walkHome;
                if ((walkHome - from).sqrMagnitude < 70f * 70f)
                    goal = OnNavMesh(target.Position + new Vector3(UnityEngine.Random.Range(-3f, 3f), 0f, UnityEngine.Random.Range(-3f, 3f)), 150f);
                else if (UnityEngine.AI.NavMesh.CalculatePath(from, walkHome, UnityEngine.AI.NavMesh.AllAreas, path) && path.corners.Length > 1)
                {
                    float left = 70f; goal = path.corners[path.corners.Length - 1];
                    for (int index = 1; index < path.corners.Length; index++)
                    {
                        float leg = Vector3.Distance(path.corners[index - 1], path.corners[index]);
                        if (leg >= left) { goal = Vector3.MoveTowards(path.corners[index - 1], path.corners[index], left); break; }
                        left -= leg;
                    }
                }
                else goal = OnNavMesh(from + Vector3.ClampMagnitude(walkHome - from, 70f), 15f);
                lastPath = path.status + " next " + Vector3.Distance(from, goal).ToString("F0") + " m";
                step = "search"; group.AddPointToSearch(goal, 100f, bot, true, true);
                step = "goal"; group.CalcGoalForBot(bot);
                return goal;
            }
            catch (Exception error)
            {
                if (!pointWarned) { pointWarned = true; log.LogWarning("Raid night: steering step '" + step + "' failed: " + error); }
                return null;
            }
        }

        // Far bots go to sleep (the game's stand-by) and stand where they are; raiders stay awake for the raid.
        private static void KeepAwake(BotOwner bot)
        {
            try
            {
                var standBy = bot?.StandBy;
                if (standBy != null) { standBy.CanDoStandBy = false; if (standBy.StandByType != BotStandByType.active) standBy.Activate(); }
            }
            catch (Exception) { }
        }
        private readonly UnityEngine.AI.NavMeshPath path = new UnityEngine.AI.NavMeshPath();
        private string lastPath;   // QA
        private Vector3 walkHome;  // the base on the walkable navmesh (a bedroll on a foundation is off it)
        // The nearest walkable spot, looking further out step by step (a base on a cliff can be far from the navmesh;
        // raiders then come as close as they can walk and fight from there).
        private static Vector3 OnNavMesh(Vector3 at, float radius)
        {
            for (float reach = 5f; ; reach = Mathf.Min(reach * 3f, radius))
            {
                if (UnityEngine.AI.NavMesh.SamplePosition(at, out var hit, reach, UnityEngine.AI.NavMesh.AllAreas)) return hit.position;
                if (reach >= radius) return at;
            }
        }
        private void Stop(string why)
        {
            if (phase != Phase.Idle) log.LogInfo("Raid night " + why + ": " + raiders.Count(r => !Alive(r.Player)) + " of " + raiders.Count + " raiders down.");
            // However a raid ends, the party leaves with it: nobody stays behind at the base (left, died, travelled, timed out).
            int removed = 0;
            foreach (var raider in raiders)
            {
                if (!Alive(raider.Player) || raider.Bot == null) continue;
                try { if (Singleton<IBotGame>.Instantiated) { Singleton<IBotGame>.Instance.BotDespawn(raider.Bot); removed++; } } catch (Exception) { }
            }
            if (removed > 0) log.LogInfo("Raid night: " + removed + " raider(s) left the map.");
            LastRemoved = removed;
            phase = Phase.Idle; atBaseSince = -1f; loading = false;
            if (hooked != null) { try { hooked.OnBotCreated -= Created; } catch (Exception) { } hooked = null; }
            if (raisedOn != null) { try { raisedOn.SetMaxBots(Math.Max(1, raisedOn.MaxBots - raisedBy)); } catch (Exception) { } raisedOn = null; raisedBy = 0; }
            searching.Clear();
            raiders.Clear(); raiderIds.Clear(); target = null; world = null;
        }

        private void Toast(string text, bool warning)
        {
            LastMessage = text;
            try
            {
                if (warning) NotificationManager.DisplayWarningNotification(text, ENotificationDurationType.Long);
                else NotificationManager.DisplayMessageNotification(text, ENotificationDurationType.Default, ENotificationIconType.Alert, null);
            }
            catch (Exception) { }
        }

        private static bool Alive(Player player) => player != null && player.HealthController?.IsAlive == true;

        private static bool Night(GameWorld world)
        {
            if (world?.GameDateTime == null) return false;
            var now = world.GameDateTime.Calculate();
            return now.Hour >= 21 || now.Hour < 5;
        }

        private static bool NearestBed(GameWorld world, Player player, out Vector3 bed)
        {
            bed = default; float best = float.MaxValue;
            var store = new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"), player.ProfileId);
            foreach (var roll in store.LoadBedrolls())
            {
                if (roll?.Position == null || !string.Equals(roll.Position.Map, world.LocationId, StringComparison.OrdinalIgnoreCase)) continue;
                var at = new Vector3(roll.Position.X, roll.Position.Y, roll.Position.Z);
                float sq = (at - player.Position).sqrMagnitude;
                if (sq < best) { best = sq; bed = at; }
            }
            return best < float.MaxValue;
        }

        // Last raid per profile and map, unix seconds: "profile map seconds" lines.
        private static string RaidsPath => Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "raids.txt");
        internal long SecondsUntilReady(string profile, string map)
        {
            try
            {
                if (!File.Exists(RaidsPath)) return 0;
                foreach (var line in File.ReadAllLines(RaidsPath))
                {
                    var parts = line.Split(' ');
                    if (parts.Length == 3 && parts[0] == profile && string.Equals(parts[1], map, StringComparison.OrdinalIgnoreCase) && long.TryParse(parts[2], out long last))
                        return Math.Max(0, last + Mathf.Clamp(cooldown.Value, 10, 1440) * 60L - DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                }
            }
            catch (Exception) { }
            return 0;
        }
        private static void Remember(string profile, string map)
        {
            try
            {
                var lines = File.Exists(RaidsPath) ? File.ReadAllLines(RaidsPath).Where(line =>
                {
                    var parts = line.Split(' ');
                    return parts.Length == 3 && !(parts[0] == profile && string.Equals(parts[1], map, StringComparison.OrdinalIgnoreCase));
                }).ToList() : new List<string>();
                lines.Add(profile + " " + map + " " + DateTimeOffset.UtcNow.ToUnixTimeSeconds());
                Directory.CreateDirectory(Path.GetDirectoryName(RaidsPath));
                string temp = RaidsPath + ".tmp";
                File.WriteAllLines(temp, lines);
                if (File.Exists(RaidsPath)) File.Delete(RaidsPath);
                File.Move(temp, RaidsPath);
            }
            catch (Exception) { }
        }
    }
}
