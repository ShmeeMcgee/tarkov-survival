using System;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using EFT.Ballistics;
using UnityEngine;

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
                Shadows++;
            }
            catch (Exception error) { Log?.LogWarning("Base ballistics: shadow not added to " + piece?.name + ": " + error.Message); }
        }
    }
}
