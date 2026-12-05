using System.Linq;
using System.Collections.Generic;
using EFT;
using UnityEngine;

namespace TarkovSurvival.Client
{
    internal sealed class FoundationPlacement
    {
        public const float Range = 5f;
        private const float SupportTolerance = .12f;
        internal static string LastBlockerDetail;   // QA
        private static readonly Vector3 Size = new Vector3(
            BaseMarkerStore.FoundationWidth, BaseMarkerStore.FoundationHeight, BaseMarkerStore.FoundationWidth);
        private static readonly float Edge = Size.x * .5f - .08f;
        private static readonly float[] Corners = { -Edge, Edge };
        private readonly Collider[] collisions = new Collider[32];
        // A foundation snapped to another stays level with it; where the ground drops away (up to this much) it stands
        // on log legs, so slopes can be built on (Rust-style). The ground may not rise into the deck.
        public const float MaximumLegLength = 1.5f;
        private const float GroundIntoDeck = .25f;
        internal static string LastRefusal;
        internal static float LastLegLength;

        public bool TryGetPosition(Camera camera, Player player, IArrivalTerrain terrain,
                                   IReadOnlyDictionary<GameObject, Building> foundations, out WorldPosition position)
        {
            position = null; LastRefusal = null; LastLegLength = 0;
            bool stilted = false;
            if (camera == null || !RaidAim.TryHit(RaidAim.CenterRay(camera), player, Range, out var hit))
                return false;

            if (foundations.TryGetValue(hit.collider.gameObject, out var anchor))
            {
                float offsetX = hit.point.x - anchor.Position.X;
                float offsetZ = hit.point.z - anchor.Position.Z;
                if (hit.normal.y < .75f)
                {
                    offsetX = hit.normal.x;
                    offsetZ = hit.normal.z;
                }
                if (Mathf.Max(Mathf.Abs(offsetX), Mathf.Abs(offsetZ)) < Size.x * .25f)
                    return false;
                var edge = FoundationEdgePiece.ClosestEdge(offsetX, offsetZ);
                position = FoundationEdgePiece.AdjacentFoundation(anchor.Position, edge);
                if (!GroundUnder(position, out string why)) { LastRefusal = why; return false; }
                stilted = true;
            }
            else
            {
                if (hit.normal.y < .55f) { LastRefusal = "Too steep here - find flatter ground, or build out from a foundation."; return false; }
                float gridX = Mathf.Round(hit.point.x / Size.x) * Size.x;
                float gridZ = Mathf.Round(hit.point.z / Size.z) * Size.z;
                bool level = terrain.TryGetFeetHeight(gridX, hit.point.y, gridZ, out float gridHeight) && Mathf.Abs(gridHeight - hit.point.y) <= SupportTolerance;
                if (level)
                    foreach (float cx in Corners) foreach (float cz in Corners)
                        if (!terrain.TryGetFeetHeight(gridX + cx, gridHeight, gridZ + cz, out float corner) || Mathf.Abs(corner - gridHeight) > SupportTolerance) level = false;
                if (level)
                    position = new WorldPosition { Map = terrain.LoadedMap, X = gridX, Y = gridHeight, Z = gridZ };
                else
                {
                    // Sloped ground (Rust-style): the deck sits level on the highest ground under it and stands on log legs
                    // where the ground falls away (up to MaximumLegLength).
                    float highest = float.NegativeInfinity;
                    foreach (var spot in LegSpots())
                        if (GroundRay(new Vector3(gridX + spot.x, hit.point.y + 2.5f, gridZ + spot.y), Vector3.down, out var ground, 6f, LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore))
                            highest = Mathf.Max(highest, ground.point.y);
                    if (float.IsNegativeInfinity(highest)) { LastRefusal = "Aim at open ground."; return false; }
                    position = new WorldPosition { Map = terrain.LoadedMap, X = gridX, Y = highest, Z = gridZ };
                    if (!GroundUnder(position, out string why)) { LastRefusal = why; return false; }
                    stilted = true;
                }
            }

            // Rust-style: a foundation placed on the grid right beside another one is built level with it (same deck height,
            // on legs where the ground is lower), not at its own ground height a few centimetres off.
            if (!foundations.TryGetValue(hit.collider.gameObject, out _))
            {
                var placed = position;
                var neighbour = foundations.Values.FirstOrDefault(other => other?.Position != null &&
                    Mathf.Abs(other.Position.Y - placed.Y) <= .6f && Mathf.Abs(other.Position.Y - placed.Y) > .005f &&
                    ((Mathf.Abs(Mathf.Abs(other.Position.X - placed.X) - Size.x) < .05f && Mathf.Abs(other.Position.Z - placed.Z) < .05f) ||
                     (Mathf.Abs(Mathf.Abs(other.Position.Z - placed.Z) - Size.z) < .05f && Mathf.Abs(other.Position.X - placed.X) < .05f)));
                if (neighbour != null)
                {
                    var levelled = new WorldPosition { Map = placed.Map, X = placed.X, Y = neighbour.Position.Y, Z = placed.Z, Yaw = placed.Yaw };
                    if (GroundUnder(levelled, out _)) { position = levelled; stilted = true; }
                }
            }

            if ((camera.transform.position - new Vector3(position.X, position.Y, position.Z)).sqrMagnitude > Range * Range)
            { LastRefusal = "Move closer."; return false; }
            if (!stilted && !terrain.CanStandAt(position)) { LastRefusal = "The foundation needs level ground and a clear footprint."; return false; }

            if (!stilted)
                foreach (float offsetX in Corners)
                foreach (float offsetZ in Corners)
                {
                    if (!terrain.TryGetFeetHeight(position.X + offsetX, position.Y, position.Z + offsetZ, out float corner) ||
                        Mathf.Abs(corner - position.Y) > SupportTolerance)
                    { LastRefusal = "The foundation needs level ground and a clear footprint."; return false; }
                }

            // Never on a road or the BTR's route (Dec 3): a base must not block the BTR.
            string road = RoadGuard.Problem(new Vector3(position.X, position.Y, position.Z), Size.x * .71f);
            if (road != null) { LastRefusal = road; return false; }

            var center = Center(position) + Vector3.up * .055f;
            var half = Size * .5f - new Vector3(.015f, .03f, .015f);
            {
                // The box stops 2 cm under the deck top: walls, doorways and windows standing on a neighbouring foundation's
                // edge start exactly at deck height and overhang the edge line, and must not block a foundation snapped beside
                // them (Rust lets you extend a walled house).
                float bottom = center.y - half.y, topY = position.Y + Size.y - .02f;
                center.y = (bottom + topY) * .5f; half.y = Mathf.Max(.01f, (topY - bottom) * .5f);
            }
            if (stilted)
            {
                // On legs the ground may reach into the bottom of the deck; only the top of the deck must be clear.
                float bottom = position.Y + GroundIntoDeck + .01f, topY = position.Y + Size.y - .01f;
                center = new Vector3(position.X, (bottom + topY) * .5f, position.Z);
                half = new Vector3(Size.x * .5f - .015f, Mathf.Max(.01f, (topY - bottom) * .5f), Size.z * .5f - .015f);
            }
            int count = Physics.OverlapBoxNonAlloc(center, half, collisions,
                Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            int prone = LayerMask.NameToLayer("PlayerCollisionTest"), water = LayerMask.NameToLayer("Water");
            Collider blocker = null;
            for (int index = 0; index < count && blocker == null; index++)
            {
                var other = collisions[index];
                if (other == null || other.gameObject.layer == prone) continue;   // the prone-test volume, not the player's body
                if (other.gameObject.layer == water || RaidAim.IsWater(other)) continue;   // shallow water surfaces don't block building
                // A wall, doorway or window of your own standing on a neighbouring foundation's edge starts at deck height
                // and overhangs the edge line by a few centimetres: it never blocks a foundation snapped beside it.
                var owner = other.transform.parent;
                if (owner != null && owner.name.StartsWith("Wooden ", System.StringComparison.Ordinal) &&
                    other.bounds.min.y >= position.Y + Size.y - .15f) continue;
                // Walk-through vegetation (the Grass and Foliage layers - Woods covers its terrain in TerrainGrass_* meshes that
                // stand well above the ground) never blocks, as for every other building piece.
                if (IsVegetation(other)) continue;
                // The ground itself (Terrain-layer slices) only blocks where it actually rises into the deck.
                if (!stilted && IsGroundMesh(other) && GroundStaysLow(other, position)) continue;
                blocker = other;
            }
            if (blocker != null) { LastRefusal = BlockerText(blocker); LastBlockerDetail = blocker.name + "<" + (blocker.transform.parent != null ? blocker.transform.parent.name : "-") + " bottom " + blocker.bounds.min.y.ToString("F2") + " deck " + (position.Y + Size.y).ToString("F2"); }
            return blocker == null;
        }

        // What the player is told about a blocker: plain words, never the game's object name (that stays in the log detail).
        private static string BlockerText(Collider blocker)
        {
            if (blocker.GetComponentInParent<EFT.Player>() != null) return "You are standing where the foundation goes. Step back.";
            string path = (blocker.name + " " + (blocker.transform.parent != null ? blocker.transform.parent.name : "") + " " +
                           (blocker.transform.root != null ? blocker.transform.root.name : "")).ToLowerInvariant();
            if (path.Contains("wooden ") || path.Contains("wood foundation") || path.Contains("tarkov survival")) return "One of your own pieces is in the way of the foundation.";
            if (path.Contains("tree") || path.Contains("pine") || path.Contains("birch") || path.Contains("trunk") || path.Contains("fir_") || path.Contains("spruce")) return "A tree is in the way of the foundation.";
            if (path.Contains("rock") || path.Contains("stone") || path.Contains("boulder")) return "A rock is in the way of the foundation.";
            return "Something is in the way of the foundation.";
        }

        // Ground under a snapped foundation: centre and corners must find ground between MaximumLegLength below the deck
        // and slightly into it.
        // Soft start: a level, clear foundation spot at a given point (no aiming), grid-snapped like the ghost.
        internal bool TryLevelSpot(IArrivalTerrain terrain, float x, float probeY, float z, out WorldPosition position, out string why)
        {
            position = null; why = null;
            float gridX = Mathf.Round(x / Size.x) * Size.x, gridZ = Mathf.Round(z / Size.z) * Size.z;
            if (!terrain.TryGetFeetHeight(gridX, probeY, gridZ, out float height)) { why = "no ground"; return false; }
            foreach (float cx in Corners) foreach (float cz in Corners)
                if (!terrain.TryGetFeetHeight(gridX + cx, height, gridZ + cz, out float corner) || Mathf.Abs(corner - height) > SupportTolerance)
                { why = "not level"; return false; }
            var candidate = new WorldPosition { Map = terrain.LoadedMap, X = gridX, Y = height, Z = gridZ };
            if (!terrain.CanStandAt(candidate)) { why = "cannot stand"; return false; }
            var center = Center(candidate) + Vector3.up * .055f;
            var half = Size * .5f - new Vector3(.015f, .03f, .015f);
            int count = Physics.OverlapBoxNonAlloc(center, half, collisions, Quaternion.identity, Physics.DefaultRaycastLayers, QueryTriggerInteraction.Ignore);
            int prone = LayerMask.NameToLayer("PlayerCollisionTest"), water = LayerMask.NameToLayer("Water");
            for (int index = 0; index < count; index++)
            {
                var other = collisions[index];
                if (other == null || other.gameObject.layer == prone || other.gameObject.layer == water || RaidAim.IsWater(other)) continue;
                if (IsVegetation(other)) continue;
                if (IsGroundMesh(other) && GroundStaysLow(other, candidate)) continue;
                why = "blocked by " + other.name; return false;
            }
            position = candidate;
            return true;
        }

        private static bool GroundUnder(WorldPosition position, out string why)
        {
            why = null;
            foreach (var offset in LegSpots())
            {
                var top = new Vector3(position.X + offset.x, position.Y + GroundIntoDeck + .05f, position.Z + offset.y);
                if (!GroundRay(top, Vector3.down, out var ground, GroundIntoDeck + .05f + MaximumLegLength, LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore))
                { why = "The ground drops away too far here (legs reach " + MaximumLegLength.ToString("0.#") + " m)."; return false; }
                if (ground.point.y > position.Y + GroundIntoDeck)
                { why = "The ground rises into the foundation here."; return false; }
                LastLegLength = Mathf.Max(LastLegLength, position.Y - ground.point.y);
            }
            return true;
        }

        // Ground probe that ignores the local player (body and prone-test volume) - those colliders move with the character
        // and made a sloped foundation flip between Ready and refused.
        private static bool GroundRay(Vector3 origin, Vector3 direction, out RaycastHit hit, float distance, int mask, QueryTriggerInteraction triggers)
        {
            hit = default;
            var me = Comfort.Common.Singleton<EFT.GameWorld>.Instantiated ? Comfort.Common.Singleton<EFT.GameWorld>.Instance.MainPlayer : null;
            int prone = LayerMask.NameToLayer("PlayerCollisionTest");
            float nearest = float.PositiveInfinity; bool found = false;
            foreach (var candidate in Physics.RaycastAll(origin, direction, distance, mask, triggers))
            {
                if (candidate.distance >= nearest || candidate.collider == null || candidate.collider.gameObject.layer == prone ||
                    (me != null && candidate.collider.transform.IsChildOf(me.gameObject.transform))) continue;
                nearest = candidate.distance; hit = candidate; found = true;
            }
            return found;
        }

        private static int terrainLayer = -2, grassLayer = -2, foliageLayer = -2;
        // The terrain itself or the maps' Terrain-layer slice meshes (Slice_1_4 on Woods).
        private static bool IsGroundMesh(Collider collider)
        {
            if (collider is TerrainCollider) return true;
            if (terrainLayer == -2) terrainLayer = LayerMask.NameToLayer("Terrain");
            return terrainLayer >= 0 && collider.gameObject.layer == terrainLayer;
        }

        private static bool IsVegetation(Collider collider)
        {
            if (grassLayer == -2) { grassLayer = LayerMask.NameToLayer("Grass"); foliageLayer = LayerMask.NameToLayer("Foliage"); }
            int layer = collider.gameObject.layer;
            return (grassLayer >= 0 && layer == grassLayer) || (foliageLayer >= 0 && layer == foliageLayer);
        }

        // A ground mesh is fine under a foundation when, at the centre, the corners and the edge midpoints, its surface stays
        // within GroundBump of the foundation's feet height.
        private const float GroundBump = .15f;
        private static bool GroundStaysLow(Collider ground, WorldPosition position)
        {
            foreach (var offset in LegSpots())
            {
                var top = new Vector3(position.X + offset.x, position.Y + Size.y + .5f, position.Z + offset.y);
                if (ground.Raycast(new Ray(top, Vector3.down), out var hit, Size.y + 1f) && hit.point.y > position.Y + GroundBump)
                    return false;
            }
            return true;
        }

        private static IEnumerable<Vector2> LegSpots()
        {
            yield return Vector2.zero;
            foreach (float x in Corners) foreach (float z in Corners) yield return new Vector2(x, z);
            // Edge midpoints too, so a bump of ground between corners can't poke up through the deck.
            yield return new Vector2(0, Corners[0]); yield return new Vector2(0, Corners[1]);
            yield return new Vector2(Corners[0], 0); yield return new Vector2(Corners[1], 0);
        }

        // Log legs from the deck down to the ground where it is lower (rebuilt on every load).
        private static void AddLegs(GameObject piece, WorldPosition position)
        {
            var spots = new List<Vector2>();
            foreach (float x in Corners) foreach (float z in Corners) spots.Add(new Vector2(x, z));
            spots.Add(new Vector2(0, Corners[0])); spots.Add(new Vector2(0, Corners[1])); spots.Add(new Vector2(Corners[0], 0)); spots.Add(new Vector2(Corners[1], 0));
            foreach (var spot in spots)
            {
                var start = new Vector3(position.X + spot.x, position.Y - .01f, position.Z + spot.y);
                if (!GroundRay(start, Vector3.down, out var ground, MaximumLegLength + .3f, LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore) ||
                    ground.collider.transform.IsChildOf(piece.transform)) continue;
                float gap = position.Y - ground.point.y;
                if (gap < .08f) continue;
                var leg = GameObject.CreatePrimitive(PrimitiveType.Cube);
                leg.name = "Foundation leg";
                leg.transform.SetParent(piece.transform, true);
                leg.transform.position = new Vector3(start.x, position.Y - gap * .5f + .02f, start.z);
                var parent = piece.transform.lossyScale;
                leg.transform.localScale = new Vector3(.17f / parent.x, (gap + .06f) / parent.y, .17f / parent.z);
                SurvivalMaterials.Apply(leg.GetComponent<Renderer>(), SurfaceKind.Logs);
            }
        }

        public static GameObject Create(WorldPosition position, bool preview, bool active = true)
        {
            var piece = GameObject.CreatePrimitive(PrimitiveType.Cube);
            piece.name = preview ? "Foundation preview" : "Wood foundation";
            piece.GetComponent<Collider>().enabled = !preview;
            piece.transform.localScale = Size;
            Move(piece, position, true, preview);
            if (!preview) { try { AddLegs(piece, position); } catch { } }
            piece.SetActive(active);
            return piece;
        }

        public static void Move(GameObject piece, WorldPosition position, bool valid, bool preview)
        {
            piece.SetActive(position != null);
            if (position == null)
                return;
            piece.transform.position = Center(position);
            if (!preview) { SurvivalMaterials.Apply(piece.GetComponent<Renderer>(), SurfaceKind.Logs); return; }
            SurvivalMaterials.Ghost(piece.GetComponent<Renderer>(), valid);
        }

        private static Vector3 Center(WorldPosition position)
        {
            return new Vector3(position.X, position.Y + Size.y * .5f, position.Z);
        }
    }
}
