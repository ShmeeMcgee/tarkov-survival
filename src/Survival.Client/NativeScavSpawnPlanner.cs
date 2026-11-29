using System;
using System.Linq;
using System.IO;
using Comfort.Common;
using EFT;
using EFT.Game.Spawning;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Admission planning only. No reservations, profiles, bots or native waves are
    // created here. The eventual adapter must recheck before each native effect.
    internal static class NativeScavSpawnPlanner
    {
        internal static bool TryPlan(GameWorld world, Player actor, BotSpawner spawner, BotCreationData profiles,
            float minimumDistance, float maximumDistance, out Candidate candidate, out string reason)
        {
            candidate = null;
            ValidateRange(minimumDistance, maximumDistance);
            if (!Current(world, actor, spawner)) { reason = "world-not-ready"; return false; }
            if (profiles == null || profiles.SpawnStopped || profiles.Profiles == null || profiles.Profiles.Count == 0 ||
                profiles._botCreator != spawner._botCreator ||
                !profiles.IsValidSpawnType(WildSpawnType.assault) ||
                profiles.Profiles.Any(profile => profile?.Info?.Settings?.Role != WildSpawnType.assault))
            { reason = "normal-scav-profiles-not-ready"; return false; }
            if (AtPopulationLimit(spawner))
            { reason = "native-population-limit"; return false; }

            var camera = RaidAim.CameraFor(actor);
            if (camera == null) { reason = "player-camera-not-ready"; return false; }
            var planes = GeometryUtility.CalculateFrustumPlanes(camera);
            var exclusions = LoadExclusions(world, actor);
            var terrain = RaidArrivalTerrain.WithSavedPlacements(world.LocationId, actor.ProfileId, actor.gameObject.transform, true);
            reason = "no-safe-native-point";
            foreach (var zone in spawner.SpawnZones(false))
            {
                if (zone == null || zone.SnipeZone || zone.SpawnPoints == null ||
                    !profiles.CanAtZoneByType(zone, spawner.BotGame.BotsController.ZonesLeaveController)) continue;
                foreach (var point in zone.SpawnPoints)
                {
                    if (!SafePoint(world, actor, point, minimumDistance, maximumDistance, planes, exclusions, terrain)) continue;
                    // Preserve the engine's own eligibility, occupancy, cooldown and
                    // role checks. Never use a forced-spawn route for this planner.
                    if (!spawner._spawnSystem.IsValidSpawn(point, profiles, Time.time)) continue;
                    candidate = new Candidate(world, actor, spawner, zone, point, minimumDistance, maximumDistance);
                    reason = null;
                    return true;
                }
            }
            return false;
        }

        internal static void ValidateRange(float minimumDistance, float maximumDistance)
        {
            if (float.IsNaN(minimumDistance) || float.IsInfinity(minimumDistance) ||
                float.IsNaN(maximumDistance) || float.IsInfinity(maximumDistance) ||
                minimumDistance < 50 || maximumDistance <= minimumDistance || maximumDistance > 2000)
                throw new ArgumentOutOfRangeException(nameof(minimumDistance), "Use a finite spawn range within 50–2000 metres.");
        }

        internal static bool Current(GameWorld world, Player actor, BotSpawner spawner)
        {
            if (world == null || actor == null || spawner == null || spawner._spawnSystem == null ||
                world.MainPlayer != actor || !actor.IsYourPlayer ||
                actor.Side == EPlayerSide.Savage || actor.HealthController?.IsAlive != true ||
                !SurvivalProfile.Matches(actor.ProfileId) || !NativeCheckpointRestore.CanCheckpoint(world) ||
                !Singleton<AbstractGame>.Instantiated || !(Singleton<AbstractGame>.Instance is LocalGame game) ||
                game.Status != GameStatus.Started || game.GameWorld != world) return false;
            return ((IBotGame)game).BotsController?.BotSpawner == spawner;
        }

        private static Vector3[] LoadExclusions(GameWorld world, Player actor)
        {
            var store = new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"), actor.ProfileId);
            var points = store.LoadFoundations(world.LocationId).Select(building =>
                new Vector3(building.Position.X, building.Position.Y, building.Position.Z)).ToList();
            var marker = store.LoadBedroll();
            if (marker != null && string.Equals(marker.Map, world.LocationId, StringComparison.OrdinalIgnoreCase))
                points.Add(new Vector3(marker.X, marker.Y, marker.Z));
            return points.ToArray();
        }

        private static bool SafePoint(GameWorld world, Player actor, ISpawnPoint point, float minimum, float maximum,
            Plane[] planes, Vector3[] exclusions, RaidArrivalTerrain terrain)
        {
            if (point == null || point.SpawnBlocked || point.IsSnipeZone || string.IsNullOrEmpty(point.Id)) return false;
            return SafePosition(world, actor, point.Position, minimum, maximum, planes, exclusions, terrain);
        }

        private static bool SafePosition(GameWorld world, Player actor, Vector3 position, float minimum, float maximum,
            Plane[] planes, Vector3[] exclusions, RaidArrivalTerrain terrain)
        {
            if (!Finite(position.x) || !Finite(position.y) || !Finite(position.z)) return false;
            float distance = (position - actor.Position).sqrMagnitude;
            if (distance < minimum * minimum || distance > maximum * maximum) return false;
            // Conservatively reject the complete padded body volume anywhere in the
            // current view, even behind cover. This avoids glass/foliage LOS guesses.
            if (GeometryUtility.TestPlanesAABB(planes, new Bounds(position + Vector3.up, new Vector3(2, 3, 2)))) return false;
            if (NativeTraderSafety.NearCamp(position)) return false;   // never replenish scavs at a trader camp
            foreach (var excluded in exclusions)
                if ((new Vector2(position.x, position.z) - new Vector2(excluded.x, excluded.z)).sqrMagnitude < 625) return false;
            var standing = new WorldPosition { Map = world.LocationId, X = position.x, Y = position.y, Z = position.z };
            return terrain.TryGetFeetHeight(position.x, position.y, position.z, out float height) &&
                Mathf.Abs(height - position.y) <= .12f && terrain.CanStandAt(standing);
        }

        private static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        private static bool AtPopulationLimit(BotSpawner spawner)
        {
            int pending = spawner.BotGame.BotsController.AliveLoadingDelayedBotsCount;
            return spawner.MaxBots <= 0 || pending < 0 || pending >= spawner.MaxBots;
        }

        internal sealed class Candidate
        {
            private readonly GameWorld world;
            private readonly Player actor;
            private readonly BotSpawner spawner;
            private readonly Vector3 position;
            private readonly string pointId;
            private readonly float minimum, maximum, expires;
            internal BotZone Zone { get; }
            internal ISpawnPoint Point { get; }

            internal Candidate(GameWorld world, Player actor, BotSpawner spawner, BotZone zone, ISpawnPoint point, float minimum, float maximum)
            {
                this.world = world; this.actor = actor; this.spawner = spawner;
                Zone = zone; Point = point; position = point.Position; pointId = point.Id;
                this.minimum = minimum; this.maximum = maximum; expires = Time.realtimeSinceStartup + 1f;
            }

            internal bool Recheck(BotCreationData profiles)
            {
                if (!Current(world, actor, spawner) || Time.realtimeSinceStartup > expires || Point.Id != pointId ||
                    (Point.Position - position).sqrMagnitude > .0001f || Zone == null || profiles == null ||
                    profiles.SpawnStopped || profiles.Profiles == null || profiles.Profiles.Count == 0 ||
                    profiles._botCreator != spawner._botCreator ||
                    !profiles.IsValidSpawnType(WildSpawnType.assault) ||
                    profiles.Profiles.Any(profile => profile?.Info?.Settings?.Role != WildSpawnType.assault) ||
                    AtPopulationLimit(spawner) ||
                    !profiles.CanAtZoneByType(Zone, spawner.BotGame.BotsController.ZonesLeaveController)) return false;
                var camera = RaidAim.CameraFor(actor);
                return camera != null && SafePoint(world, actor, Point, minimum, maximum,
                    GeometryUtility.CalculateFrustumPlanes(camera), LoadExclusions(world, actor),
                    RaidArrivalTerrain.WithSavedPlacements(world.LocationId, actor.ProfileId, actor.gameObject.transform, true)) &&
                    spawner._spawnSystem.IsValidSpawn(Point, profiles, Time.time);
            }

            // Profile/point eligibility was consumed by the native spawn pipeline.
            // Check the actual hidden body afresh immediately before native reveal.
            internal bool CanReveal(BotOwner bot)
            {
                if (!Current(world, actor, spawner) || bot?.GetPlayer == null || bot.GetPlayer.IsYourPlayer ||
                    bot.GetPlayer.Profile.Info.Settings.Role != WildSpawnType.assault ||
                    spawner.BotGame.BotsController.AliveLoadingDelayedBotsCount > spawner.MaxBots) return false;
                var camera = RaidAim.CameraFor(actor);
                return camera != null && SafePosition(world, actor, bot.GetPlayer.Position, minimum, maximum,
                    GeometryUtility.CalculateFrustumPlanes(camera), LoadExclusions(world, actor),
                    RaidArrivalTerrain.WithSavedPlacements(world.LocationId, actor.ProfileId, bot.GetPlayer.gameObject.transform, true));
            }
        }
    }
}
