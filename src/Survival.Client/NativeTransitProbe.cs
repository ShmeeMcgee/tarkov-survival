using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using HarmonyLib;
using UnityEngine;

namespace TarkovSurvival.Client
{
    internal static class NativeTransitProbe
    {
        private static readonly EBodyPart[] BodyParts = ((EBodyPart[])Enum.GetValues(typeof(EBodyPart)))
            .Where(part => part != EBodyPart.Common).ToArray();
        private static ManualLogSource log;
        private static Departure pending;

        public static void Attach(Harmony harmony, ManualLogSource logger)
        {
            log = logger;
            var stop = AccessTools.DeclaredMethod(typeof(LocalGame), "Stop",
                new[] { typeof(string), typeof(ExitStatus), typeof(string), typeof(float) });
            var start = AccessTools.DeclaredMethod(typeof(GameWorld), nameof(GameWorld.OnGameStarted), Type.EmptyTypes);
            if (stop == null || start == null)
            {
                log.LogWarning("The 40743 transit observation hooks could not be resolved.");
                return;
            }
            var probe = typeof(NativeTransitProbe);
            harmony.Patch(stop, prefix: new HarmonyMethod(probe, nameof(BeforeStop)) { priority = Priority.First });
            harmony.Patch(start, postfix: new HarmonyMethod(probe, nameof(AfterStart)));
            log.LogInfo("Transit checkpoint hooks attached to the native local raid.");
        }

        public static void Clear() => pending = null;

        private static void BeforeStop(string __0, ExitStatus __1, string __2)
        {
            if (__1 != ExitStatus.Transit || !Singleton<GameWorld>.Instantiated)
                return;

            try
            {
                var world = Singleton<GameWorld>.Instance;
                if (world == null || ReferenceEquals(pending?.World, world))
                    return;
                Clear();
                var player = world.MainPlayer;
                if (player == null || !player.IsYourPlayer || player.ProfileId != __0 || !SurvivalProfile.Matches(player.ProfileId) ||
                    !TarkovApplication.Exist(out var app) || !app.transitionStatus.InTransition)
                    return;
                pending = new Departure
                {
                    World = world,
                    Map = world.LocationId,
                    Destination = app.transitionStatus.Location,
                    ProfileId = player.ProfileId,
                    Equipment = NativeCheckpointProbe.EquipmentOf(player),
                    Health = Health(player),
                    Clock = world.GameDateTime?.Calculate()
                };
                log.LogInfo($"Native transit departure {pending.Map} -> {pending.Destination}; captured {pending.Equipment.Count} equipment records.");
                if (NativeCheckpointRestore.CanCheckpoint(world))
                    SaveDeparture(world, player, __2, pending);
            }
            catch (Exception error)
            {
                log.LogWarning("Could not capture native transit departure: " + error.Message);
            }
        }

        private static void AfterStart(GameWorld __instance)
        {
            var departure = pending;
            if (departure == null)
                return;
            Clear();
            __instance.StartCoroutine(ConfirmArrivalAfterPhysics(__instance, departure));
        }

        private static IEnumerator ConfirmArrivalAfterPhysics(GameWorld world, Departure departure)
        {
            yield return new WaitForFixedUpdate();
            yield return null;
            // Native arrival spawns can finish grounding after the world-start callback.
            yield return new WaitForSeconds(.5f);
            if (world == null || !Singleton<GameWorld>.Instantiated || Singleton<GameWorld>.Instance != world)
                yield break;
            try
            {
                var player = world.MainPlayer;
                if (player == null || !player.IsYourPlayer || player.HealthController?.IsAlive != true ||
                    player.ProfileId != departure.ProfileId ||
                    !string.Equals(departure.Destination, world.LocationId, StringComparison.OrdinalIgnoreCase))
                {
                    log.LogWarning($"No verified living arrival on {departure.Destination}. Loaded map was {world.LocationId}.");
                    yield break;
                }

                var equipment = NativeCheckpointProbe.EquipmentOf(player);
                var arrived = equipment.ToDictionary(item => item.Id, StringComparer.Ordinal);
                int absent = departure.Equipment.Count(item => !arrived.ContainsKey(item.Id));
                int changed = departure.Equipment.Count(item => arrived.TryGetValue(item.Id, out var found) &&
                    (item.ParentId != found.ParentId || item.TemplateId != found.TemplateId ||
                     item.AddressJson != found.AddressJson || item.NativeStateJson != found.NativeStateJson));
                int added = arrived.Count - (departure.Equipment.Count - absent);
                var currentHealth = Health(player);
                int changedHealth = currentHealth.Where((value, index) => Math.Abs(value - departure.Health[index]) > .01f).Count();
                var clock = world.GameDateTime?.Calculate() - departure.Clock;
                string worldMinutes = clock.HasValue ? clock.Value.TotalMinutes.ToString("F1") : "unavailable";
                log.LogInfo($"Native transit arrival {departure.Map} -> {world.LocationId}; " +
                    $"equipment missing={absent}, new={added}, changed={changed}, body parts changed={changedHealth}, " +
                    $"game-clock minutes elapsed={worldMinutes}.");
                if (departure.Revision.HasValue)
                    SaveArrival(world, player, departure, equipment, currentHealth);
            }
            catch (Exception error)
            {
                log.LogWarning("Could not confirm native transit arrival: " + error.Message);
            }
        }

        private static void SaveDeparture(GameWorld world, Player player, string point, Departure departure)
        {
            var store = NativeCheckpointProbe.OpenStore(player.ProfileId);
            var previous = store.Load();
            if (previous != null && (previous.PendingArrival != null || previous.Position.Map != world.LocationId))
                return;
            var committed = store.CommitTransitDeparture(previous?.Revision ?? 0, NativeCheckpointProbe.PositionOf(world, player),
                NativeCheckpointProbe.HealthOf(player), departure.Equipment, departure.Clock?.Ticks,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds(), departure.Destination, point,
                initialSpawn: NativeCheckpointProbe.InitialPositionOf(world, player),
                questProgressJson: NativeQuestProgress.Capture(player.Profile),
                questItems: NativeQuestInventoryPrototype.CaptureIfQa(player.Profile));
            departure.Revision = committed.Revision;
            departure.Point = point;
            departure.CheckpointUnixTime = committed.CheckpointUnixTime;
            log.LogInfo($"Committed transit departure checkpoint {committed.Revision} via {point}.");
        }

        private static void SaveArrival(GameWorld world, Player player, Departure departure,
                                        IReadOnlyList<ItemRecord> equipment, float[] currentHealth)
        {
            if (currentHealth.Where((value, index) => float.IsNaN(value) || float.IsNaN(departure.Health[index]) ||
                    Math.Abs(value - departure.Health[index]) > .5f).Any())
                throw new InvalidDataException("Body-part health changed across transit. The checkpoint remains pending.");

            // Final statistics may publish a metadata-only revision while maps load.
            // Accept that revision only while the exact departure is still pending.
            var latest = NativeCheckpointProbe.OpenStore(player.ProfileId).Load();
            if (latest == null || latest.Revision < departure.Revision.Value ||
                !latest.IsPendingTransitDestination(world.LocationId) || latest.PendingArrival.PointId != departure.Point ||
                latest.Position.Map != departure.Map || latest.CheckpointUnixTime != departure.CheckpointUnixTime)
                throw new InvalidDataException("The saved transit departure changed before arrival.");
            // A fast travel ends at your bedroll on this map (when you have one and its ground is ready).
            if (departure.Point == FastTravel.PointName) FastTravel.ArriveAtBedroll(world, player, log);
            var position = NativeCheckpointProbe.PositionOf(world, player);
            var terrain = RaidArrivalTerrain.WithSavedPlacements(world.LocationId, player.ProfileId, player.gameObject.transform);
            if (!terrain.VerifyStanding(position))
            {
                if (!ArrivalResolver.TryResolve(terrain, position, null, out var clear))
                    throw new InvalidDataException("No nearby clear standing point exists for this transit arrival. The departure remains saved.");
                player.Move(Vector2.zero);
                player.Teleport(new Vector3(clear.X, clear.Y, clear.Z), false);
                if (!terrain.VerifyStanding(NativeCheckpointProbe.PositionOf(world, player)))
                    throw new InvalidDataException("The adjusted transit arrival is not clear. The departure remains saved.");
                log.LogInfo($"Adjusted native transit arrival to nearby clear ground on {world.LocationId}.");
            }
            var committed = NativeCheckpointProbe.SaveTransitArrival(world, player, latest.Revision, equipment);
            NativeCheckpointRestore.AllowAfterTransit(world);
            log.LogInfo($"Committed transit arrival checkpoint {committed.Revision} on {committed.Position.Map}.");
        }

        internal static bool HasPendingDeparture(GameWorld world) => ReferenceEquals(pending?.World, world);

        internal static void RecordCommittedDeparture(GameWorld world, Player player, Campaign committed)
        {
            if (committed?.PendingArrival?.Kind != "transit" || committed.Position.Map != world.LocationId)
                throw new InvalidDataException("A committed native transit departure is required.");
            pending = new Departure
            {
                World = world, Map = world.LocationId, Destination = committed.PendingArrival.Map,
                ProfileId = player.ProfileId, Equipment = committed.PlayerItems, Health = Health(player),
                Clock = committed.GameClockTicks.HasValue ? new DateTime(committed.GameClockTicks.Value, DateTimeKind.Utc) : (DateTime?)null,
                Revision = committed.Revision, Point = committed.PendingArrival.PointId, CheckpointUnixTime = committed.CheckpointUnixTime
            };
        }

        private static float[] Health(Player player) =>
            BodyParts.Select(part => player.HealthController.GetBodyPartHealth(part, false).Current).ToArray();

        private sealed class Departure
        {
            public GameWorld World;
            public string Map;
            public string Destination;
            public string ProfileId;
            public IReadOnlyList<ItemRecord> Equipment;
            public float[] Health;
            public DateTime? Clock;
            public long? Revision;
            public string Point;
            public long? CheckpointUnixTime;
        }
    }
}
