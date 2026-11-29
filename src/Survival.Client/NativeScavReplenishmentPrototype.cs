using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.Game.Spawning;
using HarmonyLib;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Continuous-world scav replenishment (promoted from Codex's prototype). A long-session study showed native waves
    // stop refilling ordinary scavs after the opening minutes, so the map empties as the player clears it. On a saved
    // per-map clock, one ordinary scav is added through the native spawner at a validated point 100-400 m away and out
    // of sight, while fewer than the configured number of ordinary (assault/marksman) scavs are alive.
    internal sealed class NativeScavReplenishmentPrototype : IDisposable
    {
        private const string Channel = "survival-scavs-v1";   // fresh clock; the old QA prototype clock is left untouched
        private static NativeScavReplenishmentPrototype attached;
        private readonly ConfigEntry<bool> enabled;
        private readonly ConfigEntry<int> interval, limit;
        private readonly ConfigEntry<float> minimum, maximum;
        private readonly ConfigEntry<BotDifficulty> difficulty;
        private readonly NativeCheckpointProbe checkpoint;
        private readonly ManualLogSource log;
        private readonly ConfigEntryBase[] settings;
        private readonly ConfigFile configuration;
        private readonly Dictionary<string, Flight> owned = new Dictionary<string, Flight>(StringComparer.Ordinal);
        private Harmony hooks;
        private float nextAttempt, nextWarning;
        private bool loading, disposed;
        private Flight active;
        private long epoch;

        internal NativeScavReplenishmentPrototype(ConfigFile config, ManualLogSource log, NativeCheckpointProbe checkpoint)
        {
            this.log = log; this.checkpoint = checkpoint;
            enabled = config.Bind("ScavReplenishment", "Enabled", true, "Keep the world alive: new scavs arrive over time, out of your sight.");
            interval = config.Bind("ScavReplenishment", "IntervalSeconds", 300, "Seconds between new scavs arriving (10-86400).");
            limit = config.Bind("ScavReplenishment", "OrdinaryScavLimit", 10, "New scavs arrive only while fewer than this many ordinary scavs are alive (1-128).");
            minimum = config.Bind("ScavReplenishment", "MinimumDistance", 100f, "New scavs appear at least this far from you, in metres (50 or more), never in view.");
            maximum = config.Bind("ScavReplenishment", "MaximumDistance", 400f, "New scavs appear at most this far from you, in metres (up to 2000).");
            difficulty = config.Bind("ScavReplenishment", "Difficulty", BotDifficulty.normal, "Difficulty of newly arriving scavs.");
            settings = new ConfigEntryBase[] { enabled, interval, limit, minimum, maximum, difficulty };
            configuration = config;
            configuration.SettingChanged += OnPolicyChanged;
        }

        internal void Tick(GameWorld world, Player player)
        {
            try
            {
                if (disposed || !enabled.Value || player == null || !player.IsYourPlayer || !SurvivalProfile.Matches(player.ProfileId))
                { CancelFlights(); return; }
                if (!Singleton<AbstractGame>.Instantiated || !(Singleton<AbstractGame>.Instance is LocalGame game))
                { CancelFlights(); return; }
                var spawner = ((IBotGame)game).BotsController?.BotSpawner;
                if (!NativeScavSpawnPlanner.Current(world, player, spawner)) { CancelFlights(); return; }
                if (active != null && Time.realtimeSinceStartup > active.Deadline)
                { active.Data.StopSpawn(); active = null; Warn("Native scav attempt timed out; its reservation stays consumed and cancellation guards stay armed."); }
                if (loading || active != null || Time.realtimeSinceStartup < nextAttempt) return;
                nextAttempt = Time.realtimeSinceStartup + 5;
                if (owned.Count >= 32) { Warn("Too many unresolved native scav cancellations; further prototype batches are blocked."); return; }
                if (interval.Value < 10 || interval.Value > 86400 || limit.Value < 1 || limit.Value > 128)
                    throw new InvalidOperationException("Invalid prototype cooldown or population policy.");
                if (!Enum.IsDefined(typeof(BotDifficulty), difficulty.Value))
                    throw new InvalidOperationException("Invalid native scav difficulty.");
                NativeScavSpawnPlanner.ValidateRange(minimum.Value, maximum.Value);
                var store = NativeCheckpointProbe.OpenStore(player.ProfileId);
                var saved = store.Load();
                if (saved?.Position?.Map != world.LocationId || saved.PendingArrival != null) return;
                var clocks = saved.Maps[world.LocationId].Replenishment;
                if (clocks == null || !clocks.TryGetValue(Channel, out var clock))
                {
                    store.Commit(saved.Revision, campaign => campaign.ObserveReplenishment(Channel, interval.Value, limit.Value, Now()));
                    return;
                }
                if (clock.IntervalSeconds != interval.Value || clock.PopulationLimit != limit.Value)
                    throw new InvalidOperationException("Prototype clock policy changed; migrate explicitly instead of resetting the cooldown.");
                if (Math.Max(Now(), clock.LastObservedAt) < clock.ReadyAt ||
                    OrdinaryScavs(world) >= limit.Value ||
                    ((IBotGame)game).BotsController.AliveLoadingDelayedBotsCount >= spawner.MaxBots) return;
                Attach();
                Attempt(world, player, spawner);
            }
            catch (Exception error) { Warn("Scav prototype deferred: " + error.GetBaseException().Message); }
        }

        private static int OrdinaryScavs(GameWorld world) => world.AllAlivePlayersList.Count(bot => bot != null && !bot.IsYourPlayer &&
            bot.HealthController?.IsAlive == true && bot.Side == EPlayerSide.Savage &&
            (bot.Profile?.Info?.Settings?.Role == WildSpawnType.assault || bot.Profile?.Info?.Settings?.Role == WildSpawnType.marksman));

        private async void Attempt(GameWorld world, Player player, BotSpawner spawner)
        {
            loading = true; BotCreationData data = null; Flight flight = null;
            nextAttempt = Time.realtimeSinceStartup + 30;
            var policy = new Policy { Interval = interval.Value, Limit = limit.Value, Minimum = minimum.Value,
                Maximum = maximum.Value, Difficulty = difficulty.Value };
            long attemptEpoch = Interlocked.Read(ref epoch);
            try
            {
                var parameters = new BotSpawnParams { ShallBeGroup = new ShallBeGroupParams(false, false, 1) };
                var request = new GetProfileDataParams(EPlayerSide.Savage, WildSpawnType.assault, policy.Difficulty, 0, parameters, true);
                // EFT 40743 dereferences ITokenGetter in both native factory
                // branches. Use the same raid-lifetime provider as native waves.
                data = await BotCreationData.Create(request, spawner._botCreator, 1, spawner);
                if (data == null) return;
                if (disposed || !enabled.Value || attemptEpoch != Interlocked.Read(ref epoch) ||
                    !PolicyMatches(policy) || !NativeScavSpawnPlanner.Current(world, player, spawner)) { data.StopSpawn(); return; }
                if (!NativeScavSpawnPlanner.TryPlan(world, player, spawner, data, policy.Minimum, policy.Maximum, out var candidate, out _))
                { data.StopSpawn(); return; }
                if (!checkpoint.TryCaptureImportantChange(world, player)) { data.StopSpawn(); return; }
                var store = NativeCheckpointProbe.OpenStore(player.ProfileId);
                var saved = store.Load();
                int population = OrdinaryScavs(world);
                var grant = store.ReserveReplenishment(saved.Revision, Channel, Now(), 1, population);
                if (grant == null || attemptEpoch != Interlocked.Read(ref epoch) || !enabled.Value ||
                    !PolicyMatches(policy) || !candidate.Recheck(data)) { data.StopSpawn(); return; }
                flight = new Flight { Data = data, Candidate = candidate, Generation = grant.Generation,
                    Policy = policy, Epoch = attemptEpoch, Deadline = Time.realtimeSinceStartup + 120 };
                foreach (var profile in data.Profiles)
                {
                    if (owned.ContainsKey(profile.Id)) throw new InvalidOperationException("A native profile is already in flight.");
                    flight.Ids.Add(profile.Id);
                }
                if (flight.Ids.Count != 1) throw new InvalidOperationException("The native prototype requires exactly one normal scav profile.");
                foreach (string id in flight.Ids) owned.Add(id, flight);
                active = flight;
                var delayed = spawner.TryToSpawnInZoneInner(candidate.Zone, data, 1, true, true,
                    new List<ISpawnPoint> { candidate.Point }, false);
                if (delayed != null)
                {
                    data.StopSpawn(); Forget(flight);
                    log.LogInfo("Scav prototype reservation consumed; native admission deferred the batch. No delayed retry was enqueued.");
                }
            }
            catch (Exception error)
            {
                data?.StopSpawn();
                // Keep owned cancellation guards if a native effect might already
                // have started. Never retry a consumed reservation or show its body.
                if (flight != null && active == flight) active = null;
                Warn("Native scav attempt failed: " + error.GetBaseException().Message);
            }
            finally { loading = false; }
        }

        private void Attach()
        {
            if (hooks != null) return;
            var visual = AccessTools.DeclaredMethod(typeof(BotCreatorClient), "SwitchBotVisual", new[] { typeof(BotOwner), typeof(bool) });
            var completion = AccessTools.DeclaredMethod(typeof(BotSpawner), "ActivateBotCallback",
                new[] { typeof(BotOwner), typeof(BotCreationData), typeof(Action<BotOwner>), typeof(bool), typeof(Stopwatch) });
            if (visual == null || completion == null) throw new MissingMethodException("Pinned native scav activation hooks are unavailable.");
            var patcher = new Harmony("com.shmees.tarkovsurvival.scav-prototype");
            try
            {
                attached = this;
                patcher.Patch(visual, prefix: new HarmonyMethod(typeof(NativeScavReplenishmentPrototype), nameof(BeforeReveal)));
                patcher.Patch(completion, postfix: new HarmonyMethod(typeof(NativeScavReplenishmentPrototype), nameof(AfterActivation)));
                hooks = patcher;
            }
            catch { patcher.UnpatchSelf(); attached = null; throw; }
        }

        private static bool BeforeReveal(BotOwner __0, bool __1)
        {
            var self = attached;
            if (!__1 || self == null || __0?.GetPlayer == null || !self.owned.TryGetValue(__0.GetPlayer.ProfileId, out var flight)) return true;
            try
            {
                if (!self.disposed && self.enabled.Value && flight.Epoch == Interlocked.Read(ref self.epoch) &&
                    Time.realtimeSinceStartup <= flight.Deadline && self.PolicyMatches(flight.Policy) && !flight.Data.SpawnStopped &&
                    flight.Candidate.CanReveal(__0) &&
                    OrdinaryScavs(Singleton<GameWorld>.Instance) <= flight.Policy.Limit) return true;   // the revealed scav is already counted
            }
            catch (Exception error) { self.Warn("Native scav reveal rejected: " + error.GetBaseException().Message); }
            flight.Rejected = true;
            flight.Data.StopSpawn();
            // Preserve the native callback's SpawnStopped branch: it removes the
            // preactivated body and updates the engine's own spawn bookkeeping.
            return false;
        }

        private static void AfterActivation(BotCreationData __1)
        {
            var self = attached;
            if (self == null) return;
            var flight = self.owned.Values.FirstOrDefault(value => ReferenceEquals(value.Data, __1));
            if (flight == null) return;
            self.log.LogInfo("Scav prototype native callback finished; reservation=" + flight.Generation +
                ", cancelled=" + (flight.Rejected || flight.Data.SpawnStopped) + ". Native activation bookkeeping returned.");
            self.Forget(flight);
        }

        private void Forget(Flight flight)
        {
            foreach (string id in flight.Ids) owned.Remove(id);
            if (active == flight) active = null;
        }
        private void CancelFlights()
        {
            // Invalidate profile preparation too: there may not yet be an owned
            // body to stop. Re-enabling or returning to the same actor must not
            // revive work that crossed a disabled/dead/transit interval.
            Interlocked.Increment(ref epoch);
            foreach (var flight in owned.Values.Distinct())
                if (!flight.Data.SpawnStopped) flight.Data.StopSpawn();
        }
        private void OnPolicyChanged(object sender, SettingChangedEventArgs args)
        {
            // Settings may change off the Unity thread. Only invalidate here;
            // native cancellation and cleanup stay on the normal game path.
            if (settings.Contains(args.ChangedSetting)) Interlocked.Increment(ref epoch);
        }
        private void Warn(string message)
        {
            if (Time.realtimeSinceStartup < nextWarning) return;
            nextWarning = Time.realtimeSinceStartup + 30; log.LogWarning(message);
        }
        private static long Now() => DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        private bool PolicyMatches(Policy policy) => interval.Value == policy.Interval && limit.Value == policy.Limit &&
            minimum.Value == policy.Minimum && maximum.Value == policy.Maximum && difficulty.Value == policy.Difficulty;
        public void Dispose()
        {
            configuration.SettingChanged -= OnPolicyChanged;
            disposed = true; CancelFlights(); hooks?.UnpatchSelf(); hooks = null;
            if (attached == this) attached = null;
        }
        private sealed class Flight
        {
            internal BotCreationData Data;
            internal NativeScavSpawnPlanner.Candidate Candidate;
            internal long Generation;
            internal long Epoch;
            internal Policy Policy;
            internal float Deadline;
            internal bool Rejected;
            internal readonly List<string> Ids = new List<string>();
        }
        private sealed class Policy
        {
            internal int Interval, Limit;
            internal float Minimum, Maximum;
            internal BotDifficulty Difficulty;
        }
    }
}
