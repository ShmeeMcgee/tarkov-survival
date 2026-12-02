using System;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using EFT.Ballistics;
using HarmonyLib;
using UnityEngine;
using UnityEngine.AI;

namespace TarkovSurvival.Client
{
    // Base pieces must hide you from bots and stop their bullets (user report, Nov 25: "scavs were able to see me through
    // the walls of my base and killed me"). Our pieces collide on Unity's Default layer, which the player moves against but
    // which Tarkov's AI line-of-sight and ballistics do not use. Each solid piece therefore gets a "Ballistic shadow": a
    // child collider of the same shape on the layer Tarkov's AI vision mask contains (HighPolyCollider), carrying a native
    // BallisticCollider whose material and penetration values are copied from a real wooden surface of the map.
    internal static class BaseBallistics
    {
        internal const string ShadowName = "Ballistic shadow";
        private static int layer = -2;
        private static bool templateSearched;
        private static object woodMaterial;            // MaterialType value of a native wooden surface
        private static float? penetrationLevel, penetrationChance;
        internal static ManualLogSource Log;
        internal static int Shadows;                   // QA

        internal static bool IsShadow(Collider collider) => collider != null && collider.name == ShadowName;

        private static int Layer
        {
            get
            {
                if (layer != -2) return layer;
                layer = LayerMask.NameToLayer("HighPolyCollider");
                try
                {
                    // Prefer whatever non-terrain layer the AI vision mask really contains (logged once).
                    int mask = AiVisionMask();
                    if (mask != 0 && layer >= 0 && (mask & (1 << layer)) == 0)
                        for (int candidate = 0; candidate < 32; candidate++)
                            if ((mask & (1 << candidate)) != 0 && LayerMask.LayerToName(candidate) != "Terrain") { layer = candidate; break; }
                    Log?.LogInfo("Base ballistics: AI vision mask " + mask + " (" + string.Join(",", Enumerable.Range(0, 32).Where(i => (mask & (1 << i)) != 0).Select(LayerMask.LayerToName)) +
                        "); base pieces get a shadow collider on layer " + LayerMask.LayerToName(layer) + ".");
                }
                catch (Exception error) { Log?.LogWarning("Base ballistics: AI vision mask unavailable (" + error.Message + "); using HighPolyCollider."); }
                return layer;
            }
        }

        private static int AiVisionMask()
        {
            foreach (var type in typeof(EFT.Player).Assembly.GetTypes())
            {
                var field = type.GetField("HighPolyWithTerrainMaskAI", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (field != null) return Convert.ToInt32(field.GetValue(null) is LayerMask lm ? lm.value : field.GetValue(null));
                var property = type.GetProperty("HighPolyWithTerrainMaskAI", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
                if (property != null) { var value = property.GetValue(null); return value is LayerMask m ? m.value : Convert.ToInt32(value); }
            }
            return 0;
        }

        private static void FindWoodTemplate()
        {
            if (templateSearched) return;
            templateSearched = true;
            try
            {
                foreach (var native in UnityEngine.Object.FindObjectsOfType<BallisticCollider>())
                {
                    var material = Member(native, "TypeOfMaterial");
                    if (material == null || material.ToString().IndexOf("Wood", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    woodMaterial = material;
                    penetrationLevel = Member(native, "PenetrationLevel") is float level ? level : (float?)null;
                    penetrationChance = Member(native, "PenetrationChance") is float chance ? chance : (float?)null;
                    Log?.LogInfo("Base ballistics: copying " + material + " (penetration level " + penetrationLevel + ", chance " + penetrationChance + ") from " + native.name + ".");
                    return;
                }
                Log?.LogWarning("Base ballistics: no native wooden surface on this map; shadows keep the default material.");
            }
            catch (Exception error) { Log?.LogWarning("Base ballistics: wood template unavailable: " + error.Message); }
        }

        private static object Member(object target, string name)
        {
            var type = target.GetType();
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null) return field.GetValue(target);
            return type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)?.GetValue(target);
        }

        private static void SetMember(object target, string name, object value)
        {
            if (value == null) return;
            var type = target.GetType();
            var field = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (field != null && field.FieldType.IsInstanceOfType(value)) { field.SetValue(target, value); return; }
            var property = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
            if (property != null && property.CanWrite && property.PropertyType.IsInstanceOfType(value)) property.SetValue(target, value);
        }

        // Adds the shadow to a built piece whose own collider is enabled (previews and decoration are skipped).
        internal static void AddShadow(GameObject piece)
        {
            try
            {
                if (piece == null) return;
                var source = piece.GetComponent<Collider>();
                if (source == null || !source.enabled || source.isTrigger || piece.transform.Find(ShadowName) != null) return;
                int target = Layer;
                if (target < 0) return;
                FindWoodTemplate();
                var shadow = new GameObject(ShadowName) { layer = target };
                shadow.transform.SetParent(piece.transform, false);
                if (source is BoxCollider box)
                {
                    var copy = shadow.AddComponent<BoxCollider>(); copy.center = box.center; copy.size = box.size;
                }
                else if (source is MeshCollider mesh)
                {
                    var copy = shadow.AddComponent<MeshCollider>(); copy.sharedMesh = mesh.sharedMesh; copy.convex = mesh.convex;
                }
                else { UnityEngine.Object.Destroy(shadow); return; }
                var ballistic = shadow.AddComponent<BallisticCollider>();
                SetMember(ballistic, "TypeOfMaterial", woodMaterial);
                SetMember(ballistic, "PenetrationLevel", penetrationLevel);
                SetMember(ballistic, "PenetrationChance", penetrationChance);
                // A reinforced wall (its root carries log braces) lets nothing through.
                if (piece.transform.parent != null && piece.transform.parent.Find("Log brace") != null) Bulletproof(ballistic);
                Shadows++;
            }
            catch (Exception error) { Log?.LogWarning("Base ballistics: shadow not added to " + piece?.name + ": " + error.Message); }
        }

        internal static int Hardened;   // QA
        private static void Bulletproof(BallisticCollider ballistic)
        {
            ballistic.PenetrationChance = 0f;
            ballistic.PenetrationLevel = 1000f;
            Hardened++;
        }

        // Every ballistic shadow under a wall that has just been reinforced.
        internal static void Harden(GameObject root)
        {
            try { foreach (var ballistic in root.GetComponentsInChildren<BallisticCollider>(true)) if (IsShadow(ballistic.GetComponent<Collider>())) Bulletproof(ballistic); }
            catch (Exception error) { Log?.LogWarning("Base ballistics: wall not hardened: " + error.Message); }
        }

        // ---- Bots keep off the walls (player report, Dec 1: "PMCs walk into my base walls, their gun clips through and
        // they shoot me through the wall"). Tarkov's bots path on the map's baked NavMesh, which knows nothing about base
        // pieces, so a bot would walk straight at a wall and stand pressed against it - and a rifle is longer than a board
        // wall is thick. Every upright ground-storey part therefore gets a carving NavMeshObstacle (the mechanism the game
        // uses for its own doors): the NavMesh gets a hole under the wall plus the agent radius, bots route round it, and
        // a doorway stays a way in while its door is open or missing.
        internal const string CarverName = "Nav carver";
        internal const float CarverThickness = .5f;      // a board wall is 14 cm; the hole is at least this deep
        internal static int Carvers;                    // QA
        private static readonly System.Collections.Generic.Dictionary<int, NavMeshObstacle> carvers = new System.Collections.Generic.Dictionary<int, NavMeshObstacle>();
        private static readonly RaycastHit[] probeHits = new RaycastHit[16];

        // part: one solid box of a piece. baseY: where the piece stands (its deck or ground). blocking: false for a door
        // or gate leaf that stands open. Parts that start well above the base (lintels, window heads, beams) never carve.
        internal static void MaintainCarver(GameObject part, float baseY, bool blocking)
        {
            try
            {
                if (part == null) return;
                int id = part.GetInstanceID();
                if (carvers.TryGetValue(id, out var existing))
                {
                    if (existing != null && existing.enabled != blocking) existing.enabled = blocking;
                    return;
                }
                if (!blocking) return;
                var box = part.GetComponent<BoxCollider>();
                if (box == null || !box.enabled || box.isTrigger || part.layer != 0) return;
                var scale = part.transform.lossyScale;
                scale = new Vector3(Mathf.Abs(scale.x), Mathf.Abs(scale.y), Mathf.Abs(scale.z));
                if (scale.x < .0001f || scale.y < .0001f || scale.z < .0001f) { carvers[id] = null; return; }
                var size = Vector3.Scale(box.size, scale);
                var centre = part.transform.TransformPoint(box.center);
                float bottom = centre.y - size.y * .5f, top = Mathf.Min(centre.y + size.y * .5f, baseY + 2.3f);
                if (bottom > baseY + .5f || top < baseY + .6f) { carvers[id] = null; return; }
                // Down to the ground under the deck (foundations stand up to 1.5 m off the ground on a slope): the NavMesh
                // lies on the ground, and an obstacle only carves the NavMesh it reaches.
                float ground = baseY - 2.1f;
                int mask = LayersMaskController.HighPolyWithTerrainMask;
                int count = mask == 0 ? 0 : Physics.RaycastNonAlloc(new Vector3(centre.x, baseY + .2f, centre.z), Vector3.down, probeHits, 2.4f, mask, QueryTriggerInteraction.Ignore);
                float nearest = float.MaxValue;
                for (int index = 0; index < count; index++)
                    if (!IsShadow(probeHits[index].collider) && probeHits[index].distance < nearest) { nearest = probeHits[index].distance; ground = probeHits[index].point.y - .25f; }
                var carver = new GameObject(CarverName);
                carver.transform.SetParent(part.transform, false);
                var obstacle = carver.AddComponent<NavMeshObstacle>();
                obstacle.shape = NavMeshObstacleShape.Box;
                var world = new Vector3(size.x, top - ground, size.z);
                if (world.x <= world.z) world.x = Mathf.Max(world.x, CarverThickness); else world.z = Mathf.Max(world.z, CarverThickness);
                obstacle.size = new Vector3(world.x / scale.x, world.y / scale.y, world.z / scale.z);
                obstacle.center = box.center + new Vector3(0f, ((top + ground) * .5f - centre.y) / scale.y, 0f);
                obstacle.carveOnlyStationary = true;
                obstacle.carving = true;
                carvers[id] = obstacle;
                Carvers++;
            }
            catch (Exception error) { Log?.LogWarning("Base navigation: carver not added to " + part?.name + ": " + error.Message); }
        }

        // ---- A shot never starts on the far side of a base wall. A bot that still ends up against a wall (pushed there,
        // or shooting from where it stood when the wall was built) has its muzzle beyond the boards; Tarkov starts the
        // bullet at the muzzle, so the wall was never in its way. The bullet of an AI shooter now starts on the shooter's
        // side of the first base piece between their body and the muzzle, and then has to get through the wood like any
        // other bullet. The player's own weapon is already kept out of walls by the game.
        internal static int ShotsPulledBack;            // QA
        internal static int ShotsChecked;               // QA: AI shots examined
        private static readonly RaycastHit[] shotHits = new RaycastHit[16];

        internal static void Install(Harmony harmony)
        {
            int patched = 0;
            foreach (var type in new[] { typeof(EFT.Player.FirearmController), AccessTools.TypeByName("EFT.ClientFirearmController") })
            {
                try
                {
                    var method = type == null ? null : AccessTools.DeclaredMethod(type, "InitiateShot");
                    if (method == null) continue;
                    harmony.Patch(method, prefix: new HarmonyMethod(typeof(BaseBallistics), nameof(BeforeInitiateShot)));
                    patched++;
                }
                catch (Exception error) { Log?.LogWarning("Base ballistics: shot guard not attached to " + type?.Name + ": " + error.Message); }
            }
            Log?.LogInfo("Base ballistics: shot guard attached to " + patched + " shot method(s).");
        }

        private static void BeforeInitiateShot(EFT.Player ____player, ref Vector3 shotPosition)
        {
            try
            {
                if (Shadows == 0 || layer < 0 || ____player == null || !____player.IsAI) return;
                ShotsChecked++;
                if (TryPullBack(____player.Position, ref shotPosition)) ShotsPulledBack++;
            }
            catch (Exception error) { Log?.LogWarning("Base ballistics: shot guard: " + error.Message); }
        }

        // feet: the shooter's position. True when a base piece stood between the shooter's body and the shot's start.
        internal static bool TryPullBack(Vector3 feet, ref Vector3 shotPosition)
        {
            var from = new Vector3(feet.x, Mathf.Clamp(shotPosition.y, feet.y + .3f, feet.y + 1.6f), feet.z);
            var path = shotPosition - from;
            float length = path.magnitude;
            if (length < .05f || length > 4f) return false;
            var direction = path / length;
            int count = Physics.RaycastNonAlloc(from, direction, shotHits, length, 1 << Layer, QueryTriggerInteraction.Ignore);
            float nearest = float.MaxValue;
            for (int index = 0; index < count; index++)
                if (IsShadow(shotHits[index].collider) && shotHits[index].distance < nearest) nearest = shotHits[index].distance;
            if (nearest == float.MaxValue) return false;
            shotPosition = from + direction * Mathf.Max(0f, nearest - .05f);
            return true;
        }
    }
}
