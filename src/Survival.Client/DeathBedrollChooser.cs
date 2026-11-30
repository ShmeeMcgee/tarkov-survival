using System;
using System.Collections.Generic;
using Comfort.Common;
using EFT;
using TarkovSurvival;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Death screen: choose which owned bedroll to wake up at, or a random spot in Woods. The death (permanent loss
    // of carried gear, default target = last active bedroll) is already committed before this opens, so quitting or
    // crashing here can never undo a death; it just falls back to the default. Drawn in place of Redeploy's own death
    // panel content so its pending-death cursor context is reused.
    internal static class DeathBedrollChooser
    {
        internal const string RandomWoods = "random-woods";
        internal const float DecisionSeconds = 60f;

        private sealed class Row { public string Id, Name, Map; public bool IsDefault; }

        private static readonly List<Row> rows = new List<Row>();
        private static float deadline;
        private static string currentMap, lastPicked;
        private static float pickedAt;
        private static bool OnThisMap(Row row) => row?.Map != null && string.Equals(row.Map, currentMap, StringComparison.OrdinalIgnoreCase);
        private static string picked, message;
        private static Vector2 scroll;
        private static GUIStyle title, body, hint, button, selectedButton;

        internal static bool Active { get; private set; }
        internal static bool Busy { get; set; }   // a selection is being saved
        internal static int Count => rows.Count;

        internal static void Begin(string[] lines)
        {
            rows.Clear(); picked = null; message = null; Busy = false; scroll = Vector2.zero;
            foreach (var line in lines ?? Array.Empty<string>())
            {
                var parts = line.Split('\t');
                if (parts.Length == 4) rows.Add(new Row { Id = parts[0], Name = parts[1], Map = parts[2], IsDefault = parts[3] == "1" });
            }
            // 0.9.5: beds on the map you died on come first (waking there is quick); beds elsewhere mean Tarkov reloads
            // the map. The choice always stays the player's; only the order and the labels changed.
            currentMap = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance?.LocationId : null;
            rows.Sort((a, b) => OnThisMap(b).CompareTo(OnThisMap(a)));
            rows.Add(new Row { Id = RandomWoods, Name = "Random spot in Woods", Map = "Woods", IsDefault = rows.TrueForAll(row => !row.IsDefault) });
            lastPicked = null;
            deadline = Time.realtimeSinceStartup + DecisionSeconds;
            Active = true;
        }

        internal static string DefaultId => rows.Find(row => row.IsDefault)?.Id ?? RandomWoods;
        internal static bool TimedOut => Active && Time.realtimeSinceStartup >= deadline;

        // QA/automation and keyboard entry point; index is 0-based over the shown rows.
        internal static bool Pick(int index)
        {
            if (!Active || Busy || index < 0 || index >= rows.Count) return false;
            picked = lastPicked = rows[index].Id; pickedAt = Time.realtimeSinceStartup; SurvivalFeedback.Sound(EFT.UI.EUISoundType.DialogButtonClick); return true;
        }

        internal static bool TryTake(out string id)
        {
            id = picked; picked = null;
            return id != null;
        }

        internal static void Fail(string reason) { message = reason; Busy = false; deadline = Mathf.Max(deadline, Time.realtimeSinceStartup + 15f); }

        internal static void End() { Active = false; Busy = false; rows.Clear(); picked = null; message = null; }

        internal static string Describe() => string.Join(" | ", rows.ConvertAll(row => row.Name + "@" + row.Map + (row.IsDefault ? "*" : "")));

        // Harmony prefix on Redeploy.UI.RespawnPromptPanel.OnGUI: replace only Survival death content.
        internal static bool BeforePanelGui()
        {
            if (!Active) return true;
            using (SurvivalSkin.Use()) Draw();
            return false;
        }

        private static void Styles()
        {
            if (title != null) return;
            title = new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(.92f, .88f, .78f) } };
            body = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true, alignment = TextAnchor.MiddleCenter, normal = { textColor = new Color(.78f, .76f, .70f) } };
            hint = new GUIStyle(body) { fontSize = 12, normal = { textColor = new Color(.62f, .60f, .55f) } };
            button = new GUIStyle(GUI.skin.button) { fontSize = 15, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(14, 14, 6, 6) };
            selectedButton = new GUIStyle(button) { fontStyle = FontStyle.Bold, normal = { textColor = new Color(.95f, .86f, .55f) } };
        }

        private static void Draw()
        {
            Styles();
            Cursor.visible = true; Cursor.lockState = CursorLockMode.None;
            var e = Event.current;
            if (e != null && e.type == EventType.KeyDown && !Busy)
            {
                int key = e.keyCode >= KeyCode.Alpha1 && e.keyCode <= KeyCode.Alpha9 ? e.keyCode - KeyCode.Alpha1 :
                          e.keyCode >= KeyCode.Keypad1 && e.keyCode <= KeyCode.Keypad9 ? e.keyCode - KeyCode.Keypad1 : -1;
                if (key >= 0 && Pick(key)) e.Use();
            }
            var layout = RespawnMenuLayout.Fit(Mathf.Max(320f, Screen.width), Mathf.Max(320f, Screen.height), rows.Count);
            float width = layout.Width, rowHeight = 38f, height = layout.Height;
            var bounds = new Rect((Screen.width - width) / 2f, (Screen.height - height) / 2f, width, height);
            var old = GUI.color;
            GUI.color = new Color(0, 0, 0, .55f); GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
            GUI.color = new Color(.07f, .075f, .07f, .97f); GUI.DrawTexture(bounds, Texture2D.whiteTexture);
            GUI.color = new Color(.45f, .38f, .25f, 1f); GUI.DrawTexture(new Rect(bounds.x, bounds.y, width, 3f), Texture2D.whiteTexture);
            GUI.color = old;
            float y = bounds.y + 18f;
            GUI.Label(new Rect(bounds.x, y, width, 30f), "YOU DIED", title); y += 34f;
            GUI.Label(new Rect(bounds.x + 30f, y, width - 60f, 64f), "Protected items are kept; other carried gear is lost.\nYour bases, storage and bedrolls are safe.\nChoose where to wake up.", body);
            y = bounds.y + RespawnMenuLayout.HeaderHeight;
            float contentWidth = width - 70f;
            scroll = GUI.BeginScrollView(new Rect(bounds.x + 24f, y, width - 48f, layout.ListHeight), scroll,
                new Rect(0, 0, contentWidth, layout.ContentHeight));
            for (int index = 0; index < rows.Count; index++)
            {
                var row = rows[index];
                string where = currentMap == null ? MapName(row.Map) : OnThisMap(row) ? MapName(row.Map) + ", this map (quick)" : MapName(row.Map) + " (reloads the map)";
                string label = (index + 1) + ".  " + row.Name + "   —   " + where + (row.IsDefault ? "   (last bed)" : "");
                GUI.enabled = !Busy;
                if (GUI.Button(new Rect(0, index * RespawnMenuLayout.RowPitch, contentWidth, rowHeight), label, row.IsDefault ? selectedButton : button)) Pick(index);
                GUI.enabled = true;
            }
            GUI.EndScrollView();
            y += layout.ListHeight + 6f;
            int seconds = Mathf.Max(0, Mathf.CeilToInt(deadline - Time.realtimeSinceStartup));
            var destination = rows.Find(row => row.IsDefault);
            var chosen = lastPicked != null ? rows.Find(row => row.Id == lastPicked) : null;
            int waited = Mathf.Max(0, Mathf.FloorToInt(Time.realtimeSinceStartup - pickedAt));
            string footer = Busy ? (chosen != null && !OnThisMap(chosen) ? "Saving your choice… then Tarkov loads " + MapName(chosen.Map) + " (usually 30–90 s)  ·  " + waited + " s" : "Saving your choice… respawning here in a moment  ·  " + waited + " s")
                : message ?? ("Press 1–" + Mathf.Min(9, rows.Count) + " or click." +
                (layout.ContentHeight > layout.ListHeight ? " Scroll for more beds." : "") +
                "\nThis map: quick. Another map: Tarkov reloads it (30–90 s). Waking at " + (destination?.Name ?? "a random spot in Woods") + " in " + seconds + "s.");
            GUI.Label(new Rect(bounds.x + 20f, y, width - 40f, 54f), footer, hint);
        }

        private static string MapName(string map)
        {
            switch ((map ?? "").ToLowerInvariant())
            {
                case "woods": return "Woods";
                case "shoreline": return "Shoreline";
                case "lighthouse": return "Lighthouse";
                default: return map;
            }
        }
    }
}
