using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using EFT.Interactive;
using UnityEngine;
using UnityEngine.AI;

namespace TarkovSurvival.Client
{
    internal sealed class RaidArrivalTerrain : IArrivalTerrain
    {
        private static readonly System.Reflection.MethodInfo HazardCheck =
            AccessTools.Method(typeof(BorderZone), "IsInTriggerZone", new[] { typeof(Vector3) });
        private readonly Transform ignoredBody;
        private readonly bool checkBedroll;
        private readonly bool requireNavigation;
        private readonly IReadOnlyList<Building> savedSolids;
        private readonly IReadOnlyList<EdgePiecePart> savedDoorParts;
        private readonly IReadOnlyList<EdgePiecePart> floors;
        private readonly IReadOnlyList<(RoofRamp Ramp, WorldPosition Foundation)> ramps;
        private readonly Collider[] overlaps = new Collider[32];
        private readonly RaycastHit[] groundHits = new RaycastHit[16];
        private readonly BorderZone[] hazards = UnityEngine.Object.FindObjectsOfType<BorderZone>();
        // Use the same solid layers as CharacterControllerSpawner. DefaultRaycastLayers
        // includes nonphysical spawn/culling volumes, which can reject valid native spawns.
        private static int SolidMask => LayersMaskController.PlayerCollisionsMask;

        public RaidArrivalTerrain(string map, Transform ignoredBody = null, bool checkBedroll = false,
                                  IReadOnlyList<Building> savedSolids = null, bool requireNavigation = false,
                                  IReadOnlyList<EdgePiecePart> savedDoorParts = null,
                                  IReadOnlyList<EdgePiecePart> floors = null,
                                  IReadOnlyList<(RoofRamp Ramp, WorldPosition Foundation)> ramps = null)
        {
            LoadedMap = map;
            this.ignoredBody = ignoredBody;
            this.checkBedroll = checkBedroll;
            this.savedSolids = savedSolids;
            this.savedDoorParts = savedDoorParts;
            this.floors = floors;
            this.ramps = ramps;
            this.requireNavigation = requireNavigation;
        }

        public string LoadedMap { get; }
        private string lastRejection;

        public static RaidArrivalTerrain WithSavedPlacements(string map, string profileId, Transform ignoredBody = null,
                                                             bool requireNavigation = false)
        {
            var path = Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers");
            var store = new BaseMarkerStore(path, profileId);
            var parts = new List<EdgePiecePart>();
            foreach (var doorway in store.LoadEdgePieces(map))
            {
                parts.AddRange(doorway.StructureParts());
                if (doorway.DoorId != null)
                    parts.Add(doorway.DoorPart(doorway.IsOpen));
            }
            var solids = store.LoadSolidPlacements(map);
            var foundations = solids.Where(piece => piece.Kind == "foundation")
                .ToDictionary(piece => piece.Id, piece => piece.Position, System.StringComparer.Ordinal);
            var roofs = store.LoadRoofSupports(map).Select(id => FoundationEdgePiece.RoofBounds(foundations[id]))
                .Concat(store.LoadUpperRoofs(map).Select(id => FoundationEdgePiece.RoofBounds(foundations[id], 1)))
                .Concat(store.LoadFloors(map).Select(piece => SupportedFloor.Bounds(piece.Position))).ToArray();
            var ramps = store.LoadRoofRamps(map).Select(ramp => (ramp, foundations[ramp.FoundationId])).ToArray();
            parts.AddRange(roofs);
            // Stairs steps and triangle decks are walkable surfaces (not obstacles) for saved-position checks.
            float deckSquare = TriangleFoundation.Inradius * 1.4f;
            var walkable = roofs
                .Concat(store.LoadStairs(map).Where(stairs => foundations.ContainsKey(stairs.FoundationId)).SelectMany(stairs => stairs.Blocks(foundations[stairs.FoundationId])))
                .Concat(store.LoadTriangles(map).Select(triangle => new EdgePiecePart { X = triangle.Position.X, Z = triangle.Position.Z,
                    Y = triangle.Position.Y + BaseMarkerStore.FoundationHeight - .07f, Height = .14f, Width = deckSquare, Depth = deckSquare })).ToArray();
            return new RaidArrivalTerrain(map, ignoredBody, savedSolids: solids,
                requireNavigation: requireNavigation, savedDoorParts: parts, floors: walkable, ramps: ramps);
        }

        public bool VerifyStanding(WorldPosition position)
        {
            if (!TryGetFeetHeight(position.X, position.Y, position.Z, out float floor))
                return false;
            if (Mathf.Abs(floor - position.Y) > .35f)
                return Reject($"Player height {position.Y:F2} differs from the checked floor height {floor:F2}.");
            // The player transform can settle below the surface used to build the standing capsule.
            return CanStandAt(WithFeetHeight(position, floor));
        }

        public string DescribeRejectionAt(WorldPosition position)
        {
            if (TryGetFeetHeight(position.X, position.Y, position.Z, out float ground))
                CanStandAt(WithFeetHeight(position, ground));
            return lastRejection ?? "No valid position was selected.";
        }

        public string LastRejection => lastRejection;

        private static WorldPosition WithFeetHeight(WorldPosition position, float height) =>
            new WorldPosition { Map = position.Map, X = position.X, Y = height, Z = position.Z, Yaw = position.Yaw };

        public bool TryGetFeetHeight(float x, float expectedY, float z, out float height)
        {
            lastRejection = null;
            height = 0;
            var top = new Vector3(x, expectedY + 0.4f, z);
            int count = Physics.RaycastNonAlloc(top, Vector3.down, groundHits, 1.2f,
                SolidMask, QueryTriggerInteraction.Ignore);
            var candidates = groundHits;
            if (count == groundHits.Length)
            {
                candidates = Physics.RaycastAll(top, Vector3.down, 1.2f,
                    SolidMask, QueryTriggerInteraction.Ignore);
                count = candidates.Length;
            }
            var floor = default(RaycastHit);
            float nearest = float.PositiveInfinity;
            for (int i = 0; i < count; i++)
            {
                var hit = candidates[i];
                if (hit.distance >= nearest || (ignoredBody != null && hit.transform.IsChildOf(ignoredBody)))
                    continue;
                floor = hit;
                nearest = hit.distance;
            }
            // At player creation the mod's roof and ramp colliders may not exist yet.
            if (!requireNavigation && ignoredBody == null &&
                TrySavedFloor(x, z, expectedY, floor.collider == null ? float.NegativeInfinity : floor.point.y, out float savedFloor))
            {
                height = savedFloor + .025f;
                return true;
            }
            if (floor.collider == null)
                return Reject("No floor near the expected height.");
            if (floor.collider.attachedRigidbody != null || floor.normal.y < 0.75f)
                return Reject("The floor is steep or movable.");
            if (requireNavigation && (!NavMesh.SamplePosition(floor.point, out var walkable, 0.42f, NavMesh.AllAreas) ||
                (walkable.position - floor.point).sqrMagnitude > 0.17f))
                return Reject("No walkable navigation surface near the floor.");
            height = floor.point.y + 0.025f;
            return true;
        }

        private bool TrySavedFloor(float x, float z, float expectedY, float nativeHeight, out float height)
        {
            float best = nativeHeight;
            void Consider(float surface)
            {
                if (surface > best && surface >= expectedY - .8f && surface <= expectedY + .4f)
                    best = surface;
            }
            if (floors != null)
                foreach (var floor in floors)
                    if (Mathf.Abs(x - floor.X) <= floor.Width * .5f && Mathf.Abs(z - floor.Z) <= floor.Depth * .5f)
                        Consider(floor.Y + floor.Height * .5f);
            if (ramps != null)
                foreach (var ramp in ramps)
                    if (ramp.Ramp.TrySurfaceHeight(ramp.Foundation, x, z, out float surface))
                        Consider(surface);
            height = best;
            return best > nativeHeight;
        }

        public bool CanStandAt(WorldPosition position)
        {
            const float radius = 0.3f;
            if (savedSolids != null && !BaseMarkerStore.HasStandingClearance(position, savedSolids))
                return Reject("A saved structure blocks the standing area.");
            if (savedDoorParts != null)
                foreach (var part in savedDoorParts)
                    if (part.BlocksStanding(position, radius))
                        return Reject("A saved wall, door, doorway or roof blocks the standing area.");
            if (ramps != null)
                foreach (var ramp in ramps)
                    if (ramp.Ramp.BlocksStanding(ramp.Foundation, position, radius))
                        return Reject("A saved ramp blocks the standing area.");
            var feet = new Vector3(position.X, position.Y, position.Z);
            foreach (var hazard in hazards)
                if (hazard != null && (HazardCheck == null || (bool)HazardCheck.Invoke(hazard, new object[] { feet })))
                    return Reject("The position is in a border hazard.");
            var lower = feet + Vector3.up * 0.45f;
            var upper = feet + Vector3.up * 1.5f;
            int count = Physics.OverlapCapsuleNonAlloc(lower, upper, radius, overlaps,
                SolidMask, QueryTriggerInteraction.Ignore);
            var candidates = overlaps;
            if (count == overlaps.Length)
            {
                candidates = Physics.OverlapCapsule(lower, upper, radius,
                    SolidMask, QueryTriggerInteraction.Ignore);
                count = candidates.Length;
            }
            return CheckClearance(candidates, count, "standing area") &&
                (!checkBedroll || HasBedrollFootprint(feet, position.Yaw));
        }

        private bool HasBedrollFootprint(Vector3 feet, float yaw)
        {
            var rotation = Quaternion.Euler(0, yaw, 0);
            var end = rotation * Vector3.forward * .8f;
            var front = feet + end;
            var back = feet - end;
            if (!TryGetFeetHeight(front.x, feet.y, front.z, out float frontHeight) ||
                !TryGetFeetHeight(back.x, feet.y, back.z, out float backHeight))
                return false;
            if (Mathf.Abs(frontHeight - feet.y) > .15f || Mathf.Abs(backHeight - feet.y) > .15f)
                return Reject("Ground height varies too much across the bedroll.");

            var center = feet + Vector3.up * .19f;
            var halfSize = new Vector3(.385f, .095f, .935f);
            int count = Physics.OverlapBoxNonAlloc(center, halfSize, overlaps, rotation,
                SolidMask, QueryTriggerInteraction.Ignore);
            var candidates = overlaps;
            if (count == overlaps.Length)
            {
                candidates = Physics.OverlapBox(center, halfSize, rotation,
                    SolidMask, QueryTriggerInteraction.Ignore);
                count = candidates.Length;
            }
            return CheckClearance(candidates, count, "bedroll footprint");
        }

        private bool CheckClearance(Collider[] candidates, int count, string area)
        {
            for (int i = 0; i < count; i++)
            {
                var collider = candidates[i];
                if (RaidAim.IsWater(collider)) continue;   // waking at a bedroll in a swamp's shallows
                if (ignoredBody == null || !collider.transform.IsChildOf(ignoredBody))
                    return Reject($"Collider {collider.name} on layer {collider.gameObject.layer} blocks the {area}.");
            }
            return true;
        }

        private bool Reject(string reason)
        {
            lastRejection = reason;
            return false;
        }
    }
}
