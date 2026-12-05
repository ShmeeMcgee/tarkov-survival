using System;
using BepInEx.Configuration;
using EFT;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // A small "press this key" line under the crosshair when you look at something of yours that a key works on:
    // a wood door or shutter, a high gate, the workbench, a storage box, a water barrel, a light, a generator; a bedroll shows its name. Hidden in build mode (the build hint is there)
    // and whenever the cursor is free (menus, inventory).
    internal static class UsePrompt
    {
        internal static ConfigEntry<bool> Enabled;
        internal static string Text { get; private set; }   // also read by QA
        // True when the door key should switch the light in view (decided here so the key does what the prompt says).
        internal static bool LightAhead { get; private set; }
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
            LightAhead = false; viewer = player;
            try
            {
                if (!buildMode && player != null && Cursor.lockState == CursorLockMode.Locked && player.HealthController?.IsAlive == true)
                {
                    var camera = RaidAim.CameraFor(player);
                    float hitDistance = float.MaxValue; Transform hitTransform = null;
                    if (camera != null && RaidAim.TryHit(RaidAim.CenterRay(camera), player, 3.5f, out var hit))
                    { Classify(hit, doors, doorKey, out key, out action); hitDistance = hit.distance; hitTransform = hit.collider.transform; }
                    // A light you look at wins unless the thing the crosshair hits stands clearly in front of it - also a
                    // plain wall or floor, so a torch behind a wall is not switched through it. The crosshair on the light's own
                    // piece (a campfire's ring sits in front of its flame) counts as looking at the light.
                    var lamp = LightSwitch.LookedAt(camera, out bool lit, out string kind);
                    if (lamp != null && (LightSwitch.Owns(lamp, hitTransform) || LightSwitch.Distance(lamp, camera) < hitDistance + .3f))
                    { key = Name(doorKey); action = LightSwitch.Action(lit, kind); LightAhead = true; }
                    if (key == null && camera != null && bedrolls != null) Bedroll(camera, bedrolls, hitDistance, out key, out action);
                }
            }
            catch (Exception) { key = null; LightAhead = false; }
            if (Enabled != null && !Enabled.Value) key = null;
            if (key == null) { Text = null; return; }
            if (Text == null) shownSince = Time.realtimeSinceStartup;
            keyLabel = key; actionLabel = action; Text = key.Length == 0 ? action : "[" + key + "] " + action;   // "" = a label with no key
        }

        private static void Classify(RaycastHit hit, EdgeConstruction doors, KeyCode doorKey, out string key, out string action)
        {
            key = null; action = null;
            var target = hit.collider.transform;
            if (target.name.StartsWith("Gate leaf", StringComparison.Ordinal) && target.parent != null)
            {
                // Mid-swing (half a second) the key does nothing and the leaves stand at an angle: no prompt until it settles.
                if (target.parent.GetComponent<EdgeConstruction.GateSwing>() != null) return;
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
                var hydration = viewer?.HealthController?.Hydration;
                bool quenched = hydration != null && hydration.Value.Current >= hydration.Value.Maximum - 1f;   // the same test the drink makes
                key = Name(doorKey); action = wait > 0f ? "Empty - fills in " + Mathf.CeilToInt(wait / 60f) + " min" : quenched ? "Drink  ·  not thirsty" : "Drink";
                return;
            }
            for (var node = target; node != null; node = node.parent)
            {
                if (node.name == "Survival deployable generator")
                {
                    // The world plugin runs generators on the workbench key: say what that key will do here.
                    var bound = OtherKey("InteractWithWorkbench", ref workbenchKey);
                    if (bound == null) return;
                    var source = PowerGrid.At(hit.point);
                    key = Name(bound.Value);
                    if (source == null) { action = "Generator"; return; }
                    string left = PowerGrid.Hours(source.Fuel);
                    // The same rule as the key: running -> switch off; stopped with fuel to pour and room -> pour; else switch on.
                    bool can = viewer != null && PowerGrid.CarriesFuel(viewer);
                    bool room = source.Max <= 0 || source.Max - source.Fuel >= source.Unit;
                    action = source.Running && source.Fuel > 0 ? "Switch off  ·  " + left + " left" + (can && room ? "  ·  stop it to refuel" : "")
                        : can && room ? "Pour fuel  ·  " + (source.Fuel > 0 ? left + " left" : "empty")
                        : source.Fuel <= 0 ? "Generator  ·  no fuel - bring a fuel tank"
                        : "Switch on  ·  " + left + " of fuel";
                    return;
                }
                if (node.name == "Survival wood workbench")
                {
                    var bound = OtherKey("InteractWithWorkbench", ref workbenchKey);
                    if (bound != null) { key = Name(bound.Value); action = "Work on a gun"; }
                    return;
                }
                if (node.name == "Tarkov Survival Storage Box")
                {
                    var bound = OtherKey("InteractWithStorage", ref storageKey);
                    if (bound != null) { key = Name(bound.Value); action = "Open storage box" + Contents(hit.collider); }
                    return;
                }
            }
        }

        // Dec 3: the box prompt says what is inside ("· 14 items" / "· empty"), asked of the world plugin's pick-up check
        // (which counts the box's contents) at most once a second per box.
        private static Player viewer;
        private static int contentsBox; private static float contentsUntil; private static string contentsText = "";
        private static readonly System.Text.RegularExpressions.Regex ItemsInside = new System.Text.RegularExpressions.Regex(@"\((\d+) items? inside\)");
        private static string Contents(Collider collider)
        {
            try
            {
                int id = collider.GetInstanceID();
                if (id == contentsBox && Time.realtimeSinceStartup < contentsUntil) return contentsText;
                contentsBox = id; contentsUntil = Time.realtimeSinceStartup + 1f; contentsText = "";
                var remover = EdgeConstruction.StorageRemover?.Invoke();
                if (remover == null || viewer == null) return contentsText;
                string problem = remover.StorageRemovalProblem(viewer, collider);
                if (problem == null) contentsText = "  ·  empty";
                else
                {
                    var match = ItemsInside.Match(problem);
                    if (match.Success) contentsText = "  ·  " + match.Groups[1].Value + (match.Groups[1].Value == "1" ? " item" : " items");
                }
            }
            catch (Exception) { contentsText = ""; }
            return contentsText;
        }

        // Bedrolls have no collider: looking down at one from beside it is enough. It shows its name (the one the death
        // chooser lists, renamed in the building menu); in the Soft edition fast travel leaves from here.
        internal static readonly System.Collections.Generic.Dictionary<GameObject, string> BedrollNames = new System.Collections.Generic.Dictionary<GameObject, string>();
        private static KeyCode? travelKey;
        private static void Bedroll(Camera camera, System.Collections.Generic.List<GameObject> bedrolls, float hitDistance, out string key, out string action)
        {
            key = null; action = null;
            var eye = camera.transform.position; var look = camera.transform.forward;
            foreach (var bedroll in bedrolls)
            {
                if (bedroll == null) continue;
                var to = bedroll.transform.position + Vector3.up * .1f - eye;
                if (to.sqrMagnitude > 3.2f * 3.2f || Vector3.Dot(to.normalized, look) < .92f) continue;
                // Not through a wall: the crosshair lands on the floor around the bed, so anything clearly nearer hides it.
                if (to.magnitude > hitDistance + .3f) continue;
                BedrollNames.TryGetValue(bedroll, out string name);
                var bound = SurvivalProfile.IsSoft ? OtherKey("FastTravel", ref travelKey) : null;
                string named = name != null ? "  ·  " + name : "";
                if (bound != null && TravelOn())
                {
                    // Dec 3: say what the key will do before it is pressed - the rest left after a trip, and sleep at night.
                    int rest = RestLeft(); bool night = SleepNow();
                    if (rest > 0 && !night) { key = ""; action = (name != null ? name + "  ·  " : "") + "fast travel in " + (rest >= 90 ? Mathf.CeilToInt(rest / 60f) + " min" : rest + " s"); }
                    else { key = Name(bound.Value); action = (rest > 0 ? "Sleep" : night ? "Fast travel or sleep" : "Fast travel") + named; }
                }
                else if (name != null) { key = ""; action = name; }
                return;
            }
        }

        // The fast travel plugin's rest after a trip: the time of the last trip in its file plus FastTravel/RestMinutes
        // (the same sum its own refusal makes). Read at most once a second.
        private static float restUntil; private static int restLeft;
        private static int RestLeft()
        {
            if (Time.realtimeSinceStartup < restUntil) return restLeft;
            restUntil = Time.realtimeSinceStartup + 1f; restLeft = 0;
            try
            {
                int? minutes = null;
                foreach (var plugin in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                    if (plugin?.Instance != null && plugin.Instance.Config.TryGetEntry<int>("FastTravel", "RestMinutes", out var entry)) { minutes = entry.Value; break; }
                string id = viewer?.ProfileId;
                if (minutes == null || minutes.Value <= 0 || string.IsNullOrEmpty(id)) return restLeft;
                string file = System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "fast-travel-" + id + ".txt");
                if (!System.IO.File.Exists(file)) return restLeft;
                long last = long.Parse(System.IO.File.ReadAllText(file).Trim());
                restLeft = (int)Math.Max(0, last + minutes.Value * 60L - DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            }
            catch (Exception) { restLeft = 0; }
            return restLeft;
        }

        // Night (21:00 - 05:00) with sleeping switched on: the fast travel window also offers sleep until morning.
        private static bool SleepNow()
        {
            try
            {
                bool on = false;
                foreach (var plugin in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                    if (plugin?.Instance != null && plugin.Instance.Config.TryGetEntry<bool>("Sleep", "Enabled", out var entry)) { on = entry.Value; break; }
                var world = Comfort.Common.Singleton<GameWorld>.Instance;
                if (!on || world?.GameDateTime == null) return false;
                var now = world.GameDateTime.Calculate();
                return now.Hour >= 21 || now.Hour < 5;
            }
            catch (Exception) { return false; }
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
            bool hasKey = !string.IsNullOrEmpty(keyLabel);   // a plain label (a bedroll's name) has no key cap
            float keyWidth = hasKey ? Mathf.Max(34 * scale, keyStyle.CalcSize(new GUIContent(keyLabel)).x + 14 * scale) : 0f;
            float gap = hasKey ? 10 * scale : 0f;
            float textWidth = textStyle.CalcSize(new GUIContent(actionLabel)).x;
            float width = keyWidth + gap + textWidth, height = 32 * scale;
            float x = Screen.width * .5f - width * .5f, y = Screen.height * .5f + 46 * scale;
            var previous = GUI.color;
            GUI.color = new Color(0, 0, 0, .45f * alpha);
            GUI.DrawTexture(new Rect(x - 10 * scale, y - 5 * scale, width + 20 * scale, height + 10 * scale), Texture2D.whiteTexture);
            // Key cap: a pale plate with dark lettering, the way the game draws its own key hints.
            if (hasKey)
            {
                GUI.color = new Color(.86f, .84f, .78f, .95f * alpha);
                GUI.DrawTexture(new Rect(x, y, keyWidth, height), Texture2D.whiteTexture);
                keyStyle.normal.textColor = new Color(.08f, .08f, .07f, 1f);
                GUI.color = new Color(1, 1, 1, alpha);
                GUI.Label(new Rect(x, y, keyWidth, height), keyLabel, keyStyle);
            }
            GUI.color = new Color(1, 1, 1, alpha);
            textStyle.normal.textColor = new Color(.93f, .9f, .82f, 1f);
            GUI.Label(new Rect(x + keyWidth + gap, y, textWidth + 4, height), actionLabel, textStyle);
            GUI.color = previous;
        }
    }
}
