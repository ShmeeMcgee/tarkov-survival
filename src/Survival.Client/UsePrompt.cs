using System;
using BepInEx.Configuration;
using EFT;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // A small "press this key" line under the crosshair when you look at something of yours that a key works on:
    // a wood door or shutter, a high gate, the workbench, a storage box. Hidden in build mode (the build hint is there)
    // and whenever the cursor is free (menus, inventory).
    internal static class UsePrompt
    {
        internal static ConfigEntry<bool> Enabled;
        internal static string Text { get; private set; }   // also read by QA
        private static float nextCheck, shownSince;
        private static GUIStyle keyStyle, textStyle;
        private static string keyLabel, actionLabel;
        private static KeyCode? storageKey, workbenchKey;
        private static float nextKeyLookup;

        internal static void Update(Player player, EdgeConstruction doors, bool buildMode, KeyCode doorKey, System.Collections.Generic.List<GameObject> bedrolls)
        {
            if (Time.realtimeSinceStartup < nextCheck) return;
            nextCheck = Time.realtimeSinceStartup + .12f;
            string key = null, action = null;
            try
            {
                if ((Enabled == null || Enabled.Value) && !buildMode && player != null && Cursor.lockState == CursorLockMode.Locked &&
                    player.HealthController?.IsAlive == true)
                {
                    var camera = RaidAim.CameraFor(player);
                    if (camera != null && RaidAim.TryHit(RaidAim.CenterRay(camera), player, 3.5f, out var hit))
                        Classify(hit, doors, doorKey, out key, out action);
                    if (key == null && camera != null && bedrolls != null && SurvivalProfile.IsSoft) Bedroll(camera, bedrolls, out key, out action);
                }
            }
            catch (Exception) { key = null; }
            if (key == null) { Text = null; return; }
            if (Text == null) shownSince = Time.realtimeSinceStartup;
            keyLabel = key; actionLabel = action; Text = "[" + key + "] " + action;
        }

        private static void Classify(RaycastHit hit, EdgeConstruction doors, KeyCode doorKey, out string key, out string action)
        {
            key = null; action = null;
            var target = hit.collider.transform;
            if (target.name.StartsWith("Gate leaf", StringComparison.Ordinal) && target.parent != null)
            {
                key = Name(doorKey); action = GateIsOpen(target) ? "Close gate" : "Open gate"; return;
            }
            if (hit.distance <= 3f && doors != null && doors.DoorLookedAt(target.gameObject, out bool open, out bool window))
            {
                key = Name(doorKey); action = (open ? "Close " : "Open ") + (window ? "shutters" : "door"); return;
            }
            if (hit.distance > 3f) return;
            var barrel = RainBarrel.On ? RainBarrel.Root(target) : null;
            if (barrel != null)
            {
                float wait = RainBarrel.Wait(barrel);
                key = Name(doorKey); action = wait > 0f ? "Empty - fills in " + Mathf.CeilToInt(wait / 60f) + " min" : "Drink";
                return;
            }
            for (var node = target; node != null; node = node.parent)
            {
                if (node.name == "Survival wood workbench")
                {
                    var bound = OtherKey("InteractWithWorkbench", ref workbenchKey);
                    if (bound != null) { key = Name(bound.Value); action = "Work on a gun"; }
                    return;
                }
                if (node.name == "Tarkov Survival Storage Box")
                {
                    var bound = OtherKey("InteractWithStorage", ref storageKey);
                    if (bound != null) { key = Name(bound.Value); action = "Open storage box"; }
                    return;
                }
            }
        }

        // Bedrolls have no collider: looking down at one from beside it is enough (Soft edition: fast travel leaves from here).
        private static KeyCode? travelKey;
        private static void Bedroll(Camera camera, System.Collections.Generic.List<GameObject> bedrolls, out string key, out string action)
        {
            key = null; action = null;
            var eye = camera.transform.position; var look = camera.transform.forward;
            foreach (var bedroll in bedrolls)
            {
                if (bedroll == null) continue;
                var to = bedroll.transform.position + Vector3.up * .1f - eye;
                if (to.sqrMagnitude > 3.2f * 3.2f || Vector3.Dot(to.normalized, look) < .92f) continue;
                var bound = OtherKey("FastTravel", ref travelKey);
                if (bound != null && TravelOn()) { key = Name(bound.Value); action = "Fast travel"; }
                return;
            }
        }

        // A closed leaf lies along the line between the two posts; an open one stands across it.
        private static bool GateIsOpen(Transform leaf)
        {
            Vector3? first = null, second = null;
            foreach (Transform child in leaf.parent)
                if (child.name == "Gate post") { if (first == null) first = child.position; else second = child.position; }
            if (first == null || second == null) return false;
            var along = second.Value - first.Value; along.y = 0;
            var scale = leaf.lossyScale;
            var wide = scale.x >= scale.z ? leaf.right : leaf.forward; wide.y = 0;
            return along.sqrMagnitude > .01f && Mathf.Abs(Vector3.Dot(along.normalized, wide.normalized)) < .7f;
        }

        // The storage box and workbench keys belong to the world plugin: read them from its settings.
        private static KeyCode? OtherKey(string name, ref KeyCode? cached)
        {
            if (cached != null && Time.realtimeSinceStartup < nextKeyLookup) return cached;
            nextKeyLookup = Time.realtimeSinceStartup + 10f;
            foreach (var plugin in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
            {
                if (plugin?.Instance == null || plugin.Metadata.GUID.IndexOf("tarkovsurvival", StringComparison.OrdinalIgnoreCase) < 0) continue;
                if (plugin.Instance.Config.TryGetEntry<KeyCode>("Controls", name, out var entry) && entry.Value != KeyCode.None)
                { cached = entry.Value; return cached; }
            }
            return cached;
        }

        private static bool TravelOn()
        {
            foreach (var plugin in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                if (plugin?.Instance != null && plugin.Instance.Config.TryGetEntry<bool>("FastTravel", "Enabled", out var entry)) return entry.Value;
            return false;
        }

        private static string Name(KeyCode key)
        {
            string name = key.ToString();
            if (name.StartsWith("Alpha", StringComparison.Ordinal)) return name.Substring(5);
            if (name.StartsWith("Keypad", StringComparison.Ordinal)) return "Num " + name.Substring(6);
            if (name.StartsWith("Mouse", StringComparison.Ordinal)) return "Mouse " + (name[5] - '0' + 1);
            return name;
        }

        // Called from the building plugin's OnGUI.
        internal static void Draw()
        {
            if (Text == null || Event.current.type != EventType.Repaint || !Redeploy.Services.RespawnSessionState.IsInRaid) return;
            float scale = Screen.height / 1080f;
            if (keyStyle == null)
            {
                keyStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleCenter, fontStyle = FontStyle.Bold };
                textStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.MiddleLeft };
            }
            keyStyle.fontSize = Mathf.RoundToInt(17 * scale); textStyle.fontSize = Mathf.RoundToInt(19 * scale);
            float alpha = Mathf.Clamp01((Time.realtimeSinceStartup - shownSince) / .15f);
            float keyWidth = Mathf.Max(34 * scale, keyStyle.CalcSize(new GUIContent(keyLabel)).x + 14 * scale);
            float textWidth = textStyle.CalcSize(new GUIContent(actionLabel)).x;
            float width = keyWidth + 10 * scale + textWidth, height = 32 * scale;
            float x = Screen.width * .5f - width * .5f, y = Screen.height * .5f + 46 * scale;
            var previous = GUI.color;
            GUI.color = new Color(0, 0, 0, .45f * alpha);
            GUI.DrawTexture(new Rect(x - 10 * scale, y - 5 * scale, width + 20 * scale, height + 10 * scale), Texture2D.whiteTexture);
            // Key cap: a pale plate with dark lettering, the way the game draws its own key hints.
            GUI.color = new Color(.86f, .84f, .78f, .95f * alpha);
            GUI.DrawTexture(new Rect(x, y, keyWidth, height), Texture2D.whiteTexture);
            keyStyle.normal.textColor = new Color(.08f, .08f, .07f, 1f);
            GUI.color = new Color(1, 1, 1, alpha);
            GUI.Label(new Rect(x, y, keyWidth, height), keyLabel, keyStyle);
            textStyle.normal.textColor = new Color(.93f, .9f, .82f, 1f);
            GUI.Label(new Rect(x + keyWidth + 10 * scale, y, textWidth + 4, height), actionLabel, textStyle);
            GUI.color = previous;
        }
    }
}
