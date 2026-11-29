using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.Game.Spawning;
using EFT.HealthSystem;
using EFT.Interactive;
using EFT.InventoryLogic;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;
using InventoryFastAccess = EFT.InventoryLogic.FastAccess;

namespace TarkovSurvival.Client
{
    internal static class NativeCheckpointRestore
    {
        private static readonly ConditionalWeakTable<GameWorld, Attempt> Attempts = new ConditionalWeakTable<GameWorld, Attempt>();
        private static readonly EBodyPart[] BodyParts = ((EBodyPart[])Enum.GetValues(typeof(EBodyPart)))
            .Where(part => part != EBodyPart.Common).ToArray();
        private static ConfigEntry<bool> apply;
        private static ConfigEntry<bool> applyPosition;
        private static ManualLogSource log;
        private static bool attached;
        public static bool CanContinue => attached && apply?.Value == true && applyPosition?.Value == true;

        public static void Attach(Harmony harmony, ConfigFile config, ManualLogSource logger)
        {
            log = logger;
            apply = config.Bind("Checkpoint", "ApplyEquipmentOnRaidStart", true,
                "Continue with your saved gear and health when you load back in.");
            applyPosition = config.Bind("Checkpoint", "ApplyPositionOnRaidStart", true,
                "Continue where you were standing when you load back in (when the spot is safe; otherwise the nearest solid ground).");
            var create = AccessTools.GetDeclaredMethods(typeof(LocalGame)).Single(method => method.Name == "Create" &&
                method.IsStatic && method.ReturnType == typeof(LocalGame) && method.GetParameters().Length == 18 &&
                method.GetParameters()[1].ParameterType == typeof(Profile) &&
                method.GetParameters()[2].ParameterType == typeof(GameWorld) &&
                method.GetParameters()[6].ParameterType == typeof(JsonType.LocationSettings.Location) &&
                method.GetParameters()[17].ParameterType == typeof(LocalRaidSettings));
            var start = AccessTools.DeclaredMethod(typeof(GameWorld), nameof(GameWorld.OnGameStarted), Type.EmptyTypes);
            if (start == null)
                throw new MissingMethodException(typeof(GameWorld).FullName, nameof(GameWorld.OnGameStarted));

            var patch = typeof(NativeCheckpointRestore);
            harmony.Patch(start, postfix: new HarmonyMethod(patch, nameof(AfterWorldStarted)));
            harmony.Patch(create, prefix: new HarmonyMethod(patch, nameof(BeforeRaidCreate)));
            var createPlayer = AccessTools.GetDeclaredMethods(typeof(LocalPlayer)).Single(method => method.Name == "Create" &&
                method.IsStatic && method.GetParameters().Length == 21 &&
                method.GetParameters()[0].ParameterType == typeof(GameWorld) &&
                method.GetParameters()[2].ParameterType == typeof(Vector3) &&
                method.GetParameters()[3].ParameterType == typeof(Quaternion) &&
                method.GetParameters()[7].ParameterType == typeof(Profile));
            harmony.Patch(createPlayer, prefix: new HarmonyMethod(patch, nameof(BeforePlayerCreate)));
            harmony.Patch(createPlayer, prefix: new HarmonyMethod(patch, nameof(BeforeLoadPlayerEquipment))
                { priority = Priority.First });
            try
            {
                var weather = AccessTools.DeclaredMethod(typeof(BaseLocalGame<EftGamePlayerOwner>), "InitWeather",
                    new[] { typeof(TimeAndWeatherSettings) });
                if (weather == null)
                    throw new MissingMethodException(typeof(BaseLocalGame<EftGamePlayerOwner>).FullName, "InitWeather");
                harmony.Patch(weather, postfix: new HarmonyMethod(patch, nameof(AfterInitWeather)));
            }
            catch (Exception error)
            {
                log.LogWarning("The native survival clock hook could not attach: " + error.Message);
            }
            attached = true;
            log.LogInfo("Checkpoint validation attached to the local raid startup.");
        }

        public static bool CanCheckpoint(GameWorld world) => !NativeWorkbench.RequiresRecovery && !NativeTraderPurchasePrototype.RequiresRecovery && !NativeTransitAccess.RequiresRecovery && (attached
            ? Attempts.TryGetValue(world, out var attempt) && attempt.AllowWrites
            : apply?.Value != true);

        public static void AllowAfterTransit(GameWorld world)
        {
            if (Attempts.TryGetValue(world, out var attempt))
                attempt.AllowWrites = true;
        }

        private static void BeforeRaidCreate(ref Profile __1, GameWorld __2, JsonType.LocationSettings.Location __6,
                                             LocalRaidSettings __17)
        {
            var profile = __1;
            if (profile == null || __2 == null || (profile.Side != EPlayerSide.Usec && profile.Side != EPlayerSide.Bear) ||
                !SurvivalProfile.Matches(profile.Id))
                return;

            Attempts.Remove(__2);
            var attempt = new Attempt { ValidatedMap = __6?.Id, ProfileId = profile.Id };
            Attempts.Add(__2, attempt);
            try
            {
                var checkpoint = NativeCheckpointProbe.OpenStore(profile.Id).Load();
                attempt.AllowWrites = checkpoint == null;
                if (checkpoint == null)
                    return;
                // A fresh deployment on a map with regular transits also uses the Common type.
                if (__17 == null || __17.transitionType == ELocationTransition.Event)
                    return;
                if ((__17.transition?.transitionCount ?? 0) > 0 ||
                    (TarkovApplication.Exist(out var application) && application.transitionStatus.InTransition))
                {
                    if (checkpoint.IsPendingTransitDestination(__6?.Id))
                        attempt.ClockTicks = checkpoint.GameClockTicks;
                    log.LogInfo($"Checkpoint {checkpoint.Revision} is protected during native transit or unavailable raid setup.");
                    return;
                }
                if (checkpoint.PendingArrival?.Kind == "respawn")
                {
                    if (apply.Value && string.Equals(checkpoint.PendingArrival.Map, __6?.Id, StringComparison.OrdinalIgnoreCase))
                    {
                        __1 = PreparePendingRespawn(profile, checkpoint, attempt);
                        attempt.ClockTicks = checkpoint.GameClockTicks;
                    }
                    else
                        log.LogInfo("The committed death is waiting for a respawn on its home map.");
                    return;
                }
                bool isTransit = checkpoint.PendingArrival?.Kind == "transit";
                if (isTransit && (!apply.Value || !checkpoint.IsPendingTransitDestination(__6?.Id)))
                {
                    log.LogInfo("The unfinished transit is waiting for recovery on its destination map.");
                    return;
                }
                if (!isTransit && (checkpoint.PendingArrival != null ||
                    !string.Equals(checkpoint.Position.Map, __6?.Id, StringComparison.OrdinalIgnoreCase)))
                {
                    log.LogInfo("Saved checkpoint belongs to another map.");
                    return;
                }
                if (!Singleton<ItemFactory>.Instantiated)
                    throw new InvalidOperationException("The native item factory is unavailable.");

                var current = profile.Inventory?.Equipment;
                var root = checkpoint.PlayerItems.Single(item => item.ParentId == null);
                if (current == null || !string.Equals(root.TemplateId, current.TemplateId.ToString(), StringComparison.Ordinal))
                    throw new InvalidDataException("The saved equipment root has the wrong template.");
                var restored = NativeInventorySnapshot.RestoreVerified(checkpoint.PlayerItems, root.Id) as InventoryEquipment;
                if (restored == null)
                    throw new InvalidDataException("The saved inventory root is not player equipment.");
                var health = JsonConvert.DeserializeObject<Profile.HealthInfo>(checkpoint.HealthJson,
                    EftJsonConverters.SerializerSettings);
                if (health?.BodyParts == null || !IsValid(health.Energy) || !IsValid(health.Hydration) ||
                    BodyParts.Any(part => !health.BodyParts.TryGetValue(part, out var item) || !IsValid(item?.Health)))
                    throw new InvalidDataException("The saved health snapshot is missing body parts or survival stats.");
                RestoreLegacyVitalRanges(health);

                var ids = checkpoint.PlayerItems.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
                if (profile.Inventory.GetPlayerItems(EPlayerItems.All & ~EPlayerItems.Equipment).Any(item => ids.Contains(item.Id)))
                    throw new InvalidDataException("A saved equipment ID is already present outside the equipment tree.");
                log.LogInfo($"Validated checkpoint {checkpoint.Revision} as detached equipment with {ids.Count} records.");
                if (!apply.Value)
                    return;

                WorldPosition preferred = applyPosition.Value ? checkpoint.Position : null;
                if (isTransit && !TryResolveTransitOrigin(__6, profile, checkpoint.Position.Map, out preferred))
                {
                    log.LogWarning("No safe native arrival from the departure map. Transit recovery remains pending.");
                    return;
                }
                __1 = PrepareProfile(profile.Clone(), checkpoint, restored, checkpoint.PlayerItems, health, preferred, attempt);
                attempt.ClockTicks = checkpoint.GameClockTicks;
            }
            catch (Exception error)
            {
                log.LogWarning("Could not prepare checkpoint equipment for this raid: " + error.Message);
            }
        }

        private static void AfterInitWeather(BaseLocalGame<EftGamePlayerOwner> __instance)
        {
            var world = __instance.GameWorld;
            if (world == null || world.GameDateTime == null || !Attempts.TryGetValue(world, out var attempt) ||
                !attempt.ClockTicks.HasValue)
                return;
            // At this point both the world and the weather controller share the raid-owned clock.
            // Set it after the native map-specific and alternate-time overrides have run.
            var saved = new DateTime(attempt.ClockTicks.Value, DateTimeKind.Utc);
            world.GameDateTime.ResetForce(saved);
            attempt.RestoredClock = saved;
        }

        private static bool TryResolveTransitOrigin(JsonType.LocationSettings.Location map, Profile profile,
                                                    string departedMap, out WorldPosition safe)
        {
            var terrain = RaidArrivalTerrain.WithSavedPlacements(map.Id, profile.Id);
            var side = profile.Side == EPlayerSide.Bear ? EPlayerSideMask.Bear : EPlayerSideMask.Usec;
            var pmcSpawns = (map.SpawnPointParams ?? Array.Empty<SpawnPointParams>()).Where(point =>
                point.Position != null && (point.Sides & side) != 0 &&
                (point.Categories & ESpawnCategoryMask.Player) != 0).ToArray();
            foreach (var origin in LocationScene.GetAllObjects<LocationOrigin>(false))
            {
                if (origin == null || origin._locations == null ||
                    !origin._locations.Any(location => string.Equals(location, departedMap, StringComparison.OrdinalIgnoreCase)))
                    continue;
                var nearest = pmcSpawns.OrderBy(point => origin.GetDistanceSqr(point.Position)).FirstOrDefault();
                if (nearest.Position == null)
                    break;
                var anchor = nearest.Position;
                var preferred = new WorldPosition { Map = map.Id, X = anchor.x, Y = anchor.y, Z = anchor.z,
                    Yaw = nearest.Rotation };
                if (ArrivalResolver.TryResolve(terrain, preferred, null, out safe))
                    return true;
            }
            safe = null;
            return false;
        }

        private static Profile PreparePendingRespawn(Profile source, Campaign checkpoint, Attempt attempt)
        {
            if (!Singleton<ItemFactory>.Instantiated)
                throw new InvalidOperationException("The native item factory is unavailable.");
            var current = source.Inventory?.Equipment;
            var currentPockets = current?.GetSlot(EquipmentSlot.Pockets)?.ContainedItem;
            if (currentPockets == null)
                throw new InvalidDataException("The native PMC pocket template is unavailable.");
            var empty = NativeSecurePouch.CreateReplacement(current, checkpoint.PreservedPouchItems);
            var equipment = FlatItemRecords.Read(NativeInventorySnapshot.Capture(empty));
            var native = Singleton<GlobalConfiguration>.Instance.Health.ProfileHealthSettings;
            var health = new Profile.HealthInfo
            {
                Energy = native.HealthFactorsSettings[EHealthFactorType.Energy].ValueInfo,
                Hydration = native.HealthFactorsSettings[EHealthFactorType.Hydration].ValueInfo
            };
            foreach (var part in BodyParts)
            {
                health.BodyParts.Add(part, new Profile.HealthInfo.BodyPartInfo
                {
                    Health = native.BodyPartsSettings[part].ValueInfo
                });
            }
            return PrepareProfile(source.Clone(), checkpoint, empty, equipment, health,
                checkpoint.PendingArrival.PreferredPosition, attempt);
        }

        private static Profile PrepareProfile(Profile raidProfile, Campaign checkpoint, InventoryEquipment equipment,
            IReadOnlyList<ItemRecord> records, Profile.HealthInfo health, WorldPosition preferred, Attempt attempt)
        {
            var ids = records.Select(item => item.Id).ToHashSet(StringComparer.Ordinal);
            var inventory = raidProfile.Inventory;
            var bindings = inventory.FastAccess.BoundItems.Where(pair => ids.Contains(pair.Value.Id))
                .ToDictionary(pair => pair.Key, pair => (MongoID)pair.Value.Id);
            var fastAccess = new InventoryFastAccess(equipment, bindings);
            AccessTools.FieldRefAccess<Inventory, InventoryEquipment>(nameof(Inventory.Equipment))(inventory) = equipment;
            AccessTools.FieldRefAccess<Inventory, InventoryFastAccess>(nameof(Inventory.FastAccess))(inventory) = fastAccess;
            inventory.TotalWeight.SetDirty();
            inventory.TotalWeightEliteSkill.SetDirty();
            raidProfile.Health = health;
            attempt.Health = BodyParts.Select(part => health.BodyParts[part].Health.Current).ToArray();
            attempt.Energy = health.Energy;
            attempt.Hydration = health.Hydration;
            attempt.Equipment = records;
            attempt.Profile = raidProfile;
            attempt.Preferred = preferred;
            attempt.Applied = checkpoint;
            return raidProfile;
        }

        private static bool BeforeLoadPlayerEquipment(GameWorld __0, Profile __7, bool __8,
            MethodBase __originalMethod, object[] __args, ref Task<LocalPlayer> __result)
        {
            if (__0 != null && !__8 && __7 != null && SurvivalProfile.Matches(__7.Id))
            {
                if (NativeProgressBoundary.HasPending(__7.Id))
                {
                    __result = WaitForFinalizedProgress(__0, __7.Id, (MethodInfo)__originalMethod, (object[])__args.Clone());
                    return false;
                }
                var saved = NativeCheckpointProbe.OpenStore(__7.Id).Load();
                // A statistics save may have delayed creation after the earlier
                // raid-setup read failed. Recover the transit clock before spawning.
                if (saved?.IsPendingTransitDestination(__0.LocationId) == true &&
                    Attempts.TryGetValue(__0, out var transitAttempt))
                {
                    transitAttempt.ClockTicks = saved.GameClockTicks;
                    if (saved.GameClockTicks.HasValue && __0.GameDateTime != null)
                    {
                        var clock = new DateTime(saved.GameClockTicks.Value, DateTimeKind.Utc);
                        __0.GameDateTime.ResetForce(clock);
                        transitAttempt.RestoredClock = clock;
                    }
                }
                var journal = saved?.QuestProgressJson;
                if (journal != null && NativeQuestProgress.Capture(__7) != journal)
                    NativeQuestProgress.Restore(__7, journal);
                bool verifiedTransit = Attempts.TryGetValue(__0, out var context) && context.ProfileId == __7.Id &&
                    saved?.IsPendingTransitDestination(context.ValidatedMap) == true;
                NativeQuestInventoryPrototype.RestoreBeforePlayerCreate(__7, saved?.QuestItems,
                    saved?.PendingArrival?.Kind == "respawn", saved?.Revision ?? 0,
                    verifiedTransit);
            }
            if (__0 == null || __8 || !Attempts.TryGetValue(__0, out var attempt) ||
                attempt.ResourcesReady || attempt.Applied == null || !ReferenceEquals(__7, attempt.Profile))
                return true;
            __result = LoadEquipmentAndCreatePlayer(__0, __7, attempt, (MethodInfo)__originalMethod,
                (object[])__args.Clone());
            return false;
        }

        private static async Task<LocalPlayer> WaitForFinalizedProgress(GameWorld world, string profileId,
            MethodInfo create, object[] arguments)
        {
            while (NativeProgressBoundary.HasPending(profileId))
            {
                if (!Singleton<GameWorld>.Instantiated || Singleton<GameWorld>.Instance != world)
                    throw new OperationCanceledException("The world changed while saving finalized progress.");
                try { NativeProgressBoundary.Flush(profileId); }
                catch (Exception error) when (error is IOException || error is UnauthorizedAccessException)
                {
                    log.LogWarning("Waiting to save finalized character progress before creating the player: " + error.Message);
                    await Task.Delay(5000);
                }
            }
            return await (Task<LocalPlayer>)create.Invoke(null, arguments);
        }

        private static async Task<LocalPlayer> LoadEquipmentAndCreatePlayer(GameWorld world, Profile profile,
            Attempt attempt, MethodInfo create, object[] arguments)
        {
            var factory = Singleton<ObjectsFactory>.Instance;
            var cancellation = ObjectsFactory.DefaultCancellationToken;
            var resources = profile.GetAllPrefabPaths(allCustomization: true)
                .Where(key => key != null && key != ResourceKey.EmptyResourceKey).Distinct().ToArray();
            await factory.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid,
                ObjectsFactory.AssemblyType.Local, resources, JobYieldPriority.General, null, cancellation);
            cancellation.ThrowIfCancellationRequested();
            if (!Singleton<GameWorld>.Instantiated || Singleton<GameWorld>.Instance != world ||
                !ReferenceEquals(factory, Singleton<ObjectsFactory>.Instance))
                throw new OperationCanceledException("The raid changed while restoring equipment resources.");
            attempt.ResourcesReady = true;
            log.LogInfo($"Loaded {resources.Length} native prefab resources for restored checkpoint {attempt.Applied.Revision}.");
            return await (Task<LocalPlayer>)create.Invoke(null, arguments);
        }

        private static void BeforePlayerCreate(GameWorld __0, ref Vector3 __2, ref Quaternion __3, Profile __7, bool __8)
        {
            if (__0 == null || __8 || !Attempts.TryGetValue(__0, out var attempt) ||
                attempt.Preferred == null || !ReferenceEquals(__7, attempt.Profile))
                return;

            try
            {
                var saved = attempt.Preferred;
                if (!string.Equals(__0.LocationId, saved.Map, StringComparison.OrdinalIgnoreCase))
                    return;
                // A living PMC can stand on surfaces outside the AI navigation mesh.
                var terrain = RaidArrivalTerrain.WithSavedPlacements(saved.Map, __7.Id);
                if (!ArrivalResolver.TryResolve(terrain, saved, null, out var safe))
                {
                    // Saved over water, on a rock or on something that has gone: the nearest solid, walkable ground
                    // within 30 m instead of a raid spawn with autosaves paused.
                    var walkable = RaidArrivalTerrain.WithSavedPlacements(saved.Map, __7.Id, requireNavigation: true);
                    if (!ArrivalResolver.TryResolveNearest(walkable, saved, NearestSolidGroundRadius, out safe, out float moved))
                    {
                        log.LogWarning("No clear standing position near the checkpoint. Using the native raid spawn. " +
                            terrain.DescribeRejectionAt(saved));
                        return;
                    }
                    MovedToSolidGround = moved;
                    log.LogInfo($"The saved spot could not be stood on ({terrain.DescribeRejectionAt(saved)}); " +
                        $"restoring on the nearest solid ground {moved:F1} m away.");
                }
                attempt.Position = safe;
                __2 = new Vector3(safe.X, safe.Y, safe.Z);
                __3 = Quaternion.Euler(0, safe.Yaw, 0);
            }
            catch (Exception error)
            {
                log.LogWarning("Could not validate the saved position: " + error.Message);
            }
        }

        private static void AfterWorldStarted(GameWorld __instance)
        {
            if (!Attempts.TryGetValue(__instance, out var attempt))
                return;
            if (attempt.RestoredClock.HasValue && __instance.GameDateTime != null)
            {
                var observed = __instance.GameDateTime.Calculate();
                log.LogInfo($"Loaded the survival clock on {__instance.LocationId}. Saved {attempt.RestoredClock:O}, native {observed:O}.");
            }
            if (attempt.Applied == null)
                return;
            try
            {
                var player = __instance.MainPlayer;
                if (player == null || !SurvivalProfile.Matches(player.ProfileId))
                    throw new InvalidOperationException("The local survival PMC was unavailable at raid start.");
                int flags = NativeInventorySnapshot.RestoreRecordedSessionFlags(attempt.Equipment,
                    player.InventoryController.Inventory.Equipment);
                if (flags > 0) log.LogInfo($"Restored {flags} saved found-in-raid flags after native raid initialization.");
                var actual = NativeInventorySnapshot.Capture(player.InventoryController.Inventory.Equipment);
                NativeInventorySnapshot.VerifyMatch(attempt.Equipment, actual);
                NativeQuestInventoryPrototype.VerifyArrival(player.Profile, attempt.Applied.QuestItems);
                for (int index = 0; index < BodyParts.Length; index++)
                {
                    float health = player.HealthController.GetBodyPartHealth(BodyParts[index], false).Current;
                    if (float.IsNaN(health) || Math.Abs(health - attempt.Health[index]) > .5f)
                        throw new InvalidDataException("The restored body-part health differs from the checkpoint.");
                }
                if (!(player.HealthController is ActiveHealthController survival) ||
                    !MatchesVital(survival.Energy, attempt.Energy) || !MatchesVital(survival.Hydration, attempt.Hydration))
                    throw new InvalidDataException("The restored energy or hydration differs from the checkpoint.");
                if (attempt.Preferred == null)
                {
                    CompleteRestore(__instance, player, attempt);
                    return;
                }
                if (attempt.Position == null)
                {
                    // Nothing could be verified around the saved spot while the player was being created (the scene
                    // there may still be loading). Wait for it, then restore at the saved spot or the nearest solid
                    // ground instead of keeping the raid spawn with autosaves paused.
                    __instance.StartCoroutine(ResolveAfterLoad(__instance, player, attempt));
                    return;
                }
                // The character controller and terrain colliders can still synchronize during world startup.
                __instance.StartCoroutine(FinishAfterPhysics(__instance, player, attempt));
            }
            catch (Exception error)
            {
                log.LogWarning("Checkpoint autosaves paused after an unverified restore: " + error.Message);
            }
        }

        private static IEnumerator ResolveAfterLoad(GameWorld world, Player player, Attempt attempt)
        {
            var saved = attempt.Preferred;
            // Large maps (Lighthouse) only load ground physics near the player: hold the player at the saved spot -
            // re-placed every frame so they cannot fall - until the ground there exists, then settle them on it.
            var spawn = player.Position;
            var hold = Coordinates(saved) + Vector3.up * .3f;
            float until = Time.realtimeSinceStartup + 25f, nextTry = 0;
            WorldPosition safe = null; float moved = 0;
            while (Time.realtimeSinceStartup < until && safe == null)
            {
                yield return null;
                if (player == null || player.HealthController?.IsAlive != true || !ReferenceEquals(world.MainPlayer, player)) yield break;
                player.Teleport(hold, false);
                if (Time.realtimeSinceStartup < nextTry) continue;
                nextTry = Time.realtimeSinceStartup + .5f;
                try
                {
                    var terrain = RaidArrivalTerrain.WithSavedPlacements(saved.Map, player.ProfileId, player.gameObject.transform);
                    if (ArrivalResolver.TryResolve(terrain, saved, null, out var near)) { safe = near; moved = 0; }
                    else
                    {
                        var walkable = RaidArrivalTerrain.WithSavedPlacements(saved.Map, player.ProfileId, player.gameObject.transform, requireNavigation: true);
                        if (ArrivalResolver.TryResolveNearest(walkable, saved, NearestSolidGroundRadius, out var nearest, out float distance))
                        { safe = nearest; moved = distance; }
                    }
                }
                catch (Exception error) { log.LogWarning("Could not resolve the saved position after loading: " + error.Message); yield break; }
            }
            if (safe == null)
            {
                if (player != null) player.Teleport(spawn, false);
                log.LogWarning("Checkpoint autosaves paused after an unverified restore: no solid ground within " +
                    NearestSolidGroundRadius + " m of the saved position.");
                yield break;
            }
            player.Teleport(Coordinates(safe), false);
            attempt.Position = safe;
            if (moved > .5f) MovedToSolidGround = moved;
            log.LogInfo(moved > .5f
                ? $"Restored on the nearest solid ground {moved:F1} m from the saved position once the area had loaded."
                : "Restored at the saved position once the area had loaded.");
            yield return new WaitForFixedUpdate();
            yield return null;
            yield return FinishAfterPhysics(world, player, attempt);
        }

        private static IEnumerator FinishAfterPhysics(GameWorld world, Player player, Attempt attempt)
        {
            yield return new WaitForFixedUpdate();
            yield return null;
            // A player saved on a roof, upper storey, floor or ramp is created before the base's own colliders exist and
            // drops to whatever is below. Wait (up to 12 s) for a solid surface at the saved spot, then put them back.
            var savedSpot = attempt.Position;
            if (savedSpot != null && player != null && savedSpot.Y > player.Position.y + .5f &&
                (new Vector2(player.Position.x, player.Position.z) - new Vector2(savedSpot.X, savedSpot.Z)).sqrMagnitude < 4f)
            {
                float until = Time.realtimeSinceStartup + 12f;
                while (Time.realtimeSinceStartup < until && !SurfaceAt(savedSpot)) yield return null;
                if (SurfaceAt(savedSpot) && player != null)
                {
                    player.Teleport(Coordinates(savedSpot), false);
                    log.LogInfo("Put the restored player back on the saved structure surface once it had loaded.");
                    yield return new WaitForFixedUpdate();
                    yield return null;
                }
            }
            bool adjusted = false;
            try
            {
                VerifyCurrentPlayer(world, player);
                var expected = attempt.Position;
                var position = NativeCheckpointProbe.PositionOf(world, player);
                if ((player.Position - Coordinates(expected)).sqrMagnitude > 1f)
                    throw new InvalidDataException("The raid player did not arrive at the validated checkpoint position.");
                if (attempt.Applied.PendingArrival == null)
                {
                    var terrain = RaidArrivalTerrain.WithSavedPlacements(expected.Map, player.ProfileId,
                        player.gameObject.transform, requireNavigation: false);
                    if (!terrain.VerifyStanding(position) &&
                        ArrivalResolver.TryResolve(terrain, attempt.Preferred, null, out var alternate) &&
                        (Coordinates(alternate) - player.Position).sqrMagnitude > .0025f)
                    {
                        // Recheck the saved area once against the fully loaded scene.
                        player.Teleport(Coordinates(alternate), false);
                        attempt.Position = alternate;
                        adjusted = true;
                    }
                }
            }
            catch (Exception error)
            {
                log.LogWarning("Checkpoint autosaves paused after an unverified restore: " + error.Message);
                yield break;
            }

            if (adjusted)
            {
                yield return new WaitForFixedUpdate();
                yield return null;
            }
            try
            {
                VerifyCurrentPlayer(world, player);
                var expected = attempt.Position;
                var position = NativeCheckpointProbe.PositionOf(world, player);
                if ((player.Position - Coordinates(expected)).sqrMagnitude > 1f)
                    throw new InvalidDataException("The raid player did not stay near the validated checkpoint position.");
                var terrain = RaidArrivalTerrain.WithSavedPlacements(expected.Map, player.ProfileId,
                    player.gameObject.transform);
                if (!terrain.VerifyStanding(position))
                    throw new InvalidDataException("The restored player has no verified standing clearance. " +
                        $"Player at ({position.X:F2}, {position.Y:F2}, {position.Z:F2}). {terrain.LastRejection}");
                log.LogInfo($"Raid player arrived at the validated checkpoint position for revision {attempt.Applied.Revision}.");
                CompleteRestore(world, player, attempt);
            }
            catch (Exception error)
            {
                log.LogWarning("Checkpoint autosaves paused after an unverified restore: " + error.Message);
            }
        }

        private static void VerifyCurrentPlayer(GameWorld world, Player player)
        {
            if (world == null || player == null || !ReferenceEquals(world.MainPlayer, player) ||
                player.HealthController?.IsAlive != true)
                throw new InvalidOperationException("The restored player changed before arrival could be verified.");
        }

        private static bool SurfaceAt(WorldPosition position) =>
            Physics.Raycast(Coordinates(position) + Vector3.up * .4f, Vector3.down, out var hit, 1.0f, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore) &&
            hit.normal.y > .7f;

        private static Vector3 Coordinates(WorldPosition position) =>
            new Vector3(position.X, position.Y, position.Z);

        // Metres the last restore moved the player to reach solid ground (0 = restored where saved).
        internal const float NearestSolidGroundRadius = 30f;
        internal static float MovedToSolidGround;

        private static void CompleteRestore(GameWorld world, Player player, Attempt attempt)
        {
            if (MovedToSolidGround > 0)
            {
                SurvivalFeedback.Report($"You woke on solid ground {MovedToSolidGround:F0} m from where you saved.");
                MovedToSolidGround = 0;
            }
            if (attempt.Applied.PendingArrival?.Kind == "respawn")
            {
                var replacement = NativeCheckpointProbe.SaveReplacement(world, player, attempt.Applied.Revision);
                log.LogInfo($"Committed home respawn after restart at checkpoint {replacement.Revision}.");
            }
            else if (attempt.Applied.PendingArrival?.Kind == "transit")
            {
                var arrival = NativeCheckpointProbe.SaveTransitArrival(world, player, attempt.Applied.Revision,
                    NativeCheckpointProbe.EquipmentOf(player));
                log.LogInfo($"Committed recovered transit arrival after restart at checkpoint {arrival.Revision}.");
            }
            attempt.AllowWrites = true;
            log.LogInfo($"Raid player equipment, body-part health, energy and hydration match checkpoint {attempt.Applied.Revision}.");
        }

        private static void RestoreLegacyVitalRanges(Profile.HealthInfo health)
        {
            bool energyMissing = health.Energy.Maximum == 0 && health.Energy.Current == 0;
            bool hydrationMissing = health.Hydration.Maximum == 0 && health.Hydration.Current == 0;
            if (!energyMissing && !hydrationMissing)
                return;
            var factors = Singleton<GlobalConfiguration>.Instance.Health.ProfileHealthSettings.HealthFactorsSettings;
            if (energyMissing)
                health.Energy = factors[EHealthFactorType.Energy].ValueInfo;
            if (hydrationMissing)
                health.Hydration = factors[EHealthFactorType.Hydration].ValueInfo;
            log.LogInfo("Repaired a legacy checkpoint with a zero-capacity energy or hydration stat.");
        }

        private static bool MatchesVital(ValueStruct observed, Profile.HealthInfo.ValueInfo expected)
        {
            // Metabolism can start ticking before the live-world callback.
            return Math.Abs(observed.Maximum - expected.Maximum) <= .01f &&
                   Math.Abs(observed.Current - expected.Current) <= 3f;
        }

        private static bool IsValid(Profile.HealthInfo.ValueInfo value) => value != null &&
            !float.IsNaN(value.Current) && !float.IsInfinity(value.Current) &&
            !float.IsNaN(value.Maximum) && !float.IsInfinity(value.Maximum) && value.Maximum >= 0;

        private sealed class Attempt
        {
            public string ValidatedMap;
            public string ProfileId;
            public bool AllowWrites;
            public bool ResourcesReady;
            public long? ClockTicks;
            public DateTime? RestoredClock;
            public Campaign Applied;
            public IReadOnlyList<ItemRecord> Equipment;
            public float[] Health;
            public Profile.HealthInfo.ValueInfo Energy;
            public Profile.HealthInfo.ValueInfo Hydration;
            public Profile Profile;
            public WorldPosition Preferred;
            public WorldPosition Position;
        }
    }
}
