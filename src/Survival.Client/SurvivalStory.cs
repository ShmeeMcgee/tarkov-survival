using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Comfort.Common;
using EFT;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Survival story (Claude, Nov 24; see STORY.md): the intro shown once per Survival character on their first time in
    // the world - timed lines fading in over a dark overlay in the Survival skin, skippable with Space/Enter - and the
    // text kept for the Story section of How to Play. Per-character state lives in config/TarkovSurvival/story/<id>.txt.
    internal static class SurvivalStory
    {
        internal static readonly string[] IntroLines =
        {
            "NORVINSK SPECIAL ECONOMIC ZONE. CONTRACT WARS, DAY 41.",
            "Recovery op: one TerraGroup data cache, one site, one night.",
            "The site was empty. Someone was waiting.",
            "\"Exfil scrubbed. Zone closed. You are on your own, Kestrel.\"",
            "No team. No radio. No contract.",
            "The checkpoints shoot on sight. The traders don't do favours.",
            "Find a blade. Find wood. Build somewhere to sleep.",
            "Earn a name. Earn a way out.",
            "CALLSIGN KESTREL - STILL BREATHING."
        };
        private const float LineGap = 2.6f, Fade = .9f, Hold = 4f;

        internal static int Started, Finished, Skipped;   // QA counters
        internal static float Progress => running ? Mathf.Clamp01((Time.realtimeSinceStartup - started) / Duration) : 0f;
        private static float Duration => IntroLines.Length * LineGap + Hold;
        private static bool running; private static float started, worldSeen; private static string profile;
        private static GUIStyle lineStyle, titleStyle, hintStyle;

        private static string StatePath(string profileId) => Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "story", profileId + ".txt");

        internal static bool Running => running;

        // Per-character story state: one entry per line ("intro", beat ids, "escaped", "ended", "key=count").
        internal static HashSet<string> ReadState(string profileId)
        {
            try { return File.Exists(StatePath(profileId)) ? new HashSet<string>(File.ReadAllLines(StatePath(profileId)), StringComparer.Ordinal) : new HashSet<string>(); }
            catch { return new HashSet<string>(); }
        }

        internal static Dictionary<string, long> ReadCounts(string profileId)
        {
            var counts = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (var line in ReadState(profileId))
            {
                int split = line.IndexOf('=');
                if (split > 0 && long.TryParse(line.Substring(split + 1), out long value)) counts[line.Substring(0, split)] = value;
            }
            return counts;
        }

        internal static void Mark(string profileId, string entry) => Change(profileId, lines => { if (!lines.Contains(entry)) lines.Add(entry); });

        internal static void AddCount(string profileId, string key, long amount)
        {
            if (amount == 0 || profileId == null) return;
            Change(profileId, lines =>
            {
                int index = lines.FindIndex(line => line.StartsWith(key + "=", StringComparison.Ordinal));
                long value = index >= 0 && long.TryParse(lines[index].Substring(key.Length + 1), out long old) ? old : 0;
                if (index >= 0) lines[index] = key + "=" + (value + amount); else lines.Add(key + "=" + amount);
            });
        }

        private static void Change(string profileId, Action<List<string>> change)
        {
            try
            {
                var path = StatePath(profileId);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : new List<string>();
                change(lines);
                File.WriteAllLines(path + ".tmp", lines);
                if (File.Exists(path)) File.Replace(path + ".tmp", path, null); else File.Move(path + ".tmp", path);
            }
            catch { }
        }

        // The way-out checklist as last seen in the world, for the Story page (menu plugin) to show.
        private static string lastProgress;
        internal static void WriteProgress(string profileId, IEnumerable<string> lines)
        {
            var text = string.Join("\n", lines);
            if (text == lastProgress) return;
            try { File.WriteAllText(StatePath(profileId).Replace(".txt", "-progress.txt"), text); lastProgress = text; } catch { }
        }

        internal static string ReadProgress(string profileId)
        {
            try { var path = StatePath(profileId).Replace(".txt", "-progress.txt"); return File.Exists(path) ? File.ReadAllText(path) : null; }
            catch { return null; }
        }

        internal static bool IntroShown(string profileId)
        {
            try { return File.Exists(StatePath(profileId)) && File.ReadAllLines(StatePath(profileId)).Contains("intro"); }
            catch { return true; }   // never block play over a read problem
        }

        private static void MarkShown(string profileId) => Mark(profileId, "intro");

        internal static void Update()
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            var player = world?.MainPlayer;
            if (player == null || player.HealthController?.IsAlive != true ||
                player.Side == EPlayerSide.Savage || !SurvivalProfile.Matches(player.ProfileId))
            { worldSeen = 0; if (running) Stop(false); return; }
            if (running)
            {
                if (Input.GetKeyDown(KeyCode.Space) || Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) { Skipped++; Stop(true); return; }
                if (Time.realtimeSinceStartup - started >= Duration) { Finished++; Stop(true); }
                return;
            }
            if (worldSeen == 0) { worldSeen = Time.realtimeSinceStartup; return; }
            // A few seconds after arriving, once per character.
            if (Time.realtimeSinceStartup - worldSeen < 3f || IntroShown(player.ProfileId)) return;
            Begin(player.ProfileId);
        }

        internal static void Begin(string profileId)
        {
            profile = profileId; running = true; started = Time.realtimeSinceStartup; Started++;
            SurvivalFeedback.Sound(EFT.UI.EUISoundType.QuestStarted);
        }

        private static void Stop(bool remember)
        {
            running = false;
            if (remember && profile != null) MarkShown(profile);
        }

        internal static void Draw()
        {
            if (!running || Event.current == null || Event.current.type != EventType.Repaint) return;
            if (lineStyle == null)
            {
                lineStyle = new GUIStyle(SurvivalSkin.Header) { fontSize = 22, alignment = TextAnchor.MiddleCenter, wordWrap = true, fontStyle = FontStyle.Normal };
                titleStyle = new GUIStyle(lineStyle) { fontSize = 26, fontStyle = FontStyle.Bold };
                hintStyle = new GUIStyle(SurvivalSkin.Hint) { fontSize = 13, alignment = TextAnchor.LowerRight };
            }
            float t = Time.realtimeSinceStartup - started;
            float overlay = Mathf.Clamp01(t / .6f) * Mathf.Clamp01((Duration - t) / 1.2f);
            var tint = GUI.color;
            try
            {
                GUI.color = new Color(0, 0, 0, .92f * overlay);
                GUI.DrawTexture(new Rect(0, 0, Screen.width, Screen.height), Texture2D.whiteTexture);
                // Letterbox bars and a thin amber rule, matching the ending screen.
                float bar = Screen.height * .11f;
                GUI.color = new Color(0, 0, 0, overlay);
                GUI.DrawTexture(new Rect(0, 0, Screen.width, bar), Texture2D.whiteTexture);
                GUI.DrawTexture(new Rect(0, Screen.height - bar, Screen.width, bar), Texture2D.whiteTexture);
                GUI.color = new Color(.83f, .66f, .33f, .55f * overlay);
                GUI.DrawTexture(new Rect(Screen.width * .3f, bar + 2, Screen.width * .4f, 2), Texture2D.whiteTexture);
                titleStyle.normal.textColor = new Color(.83f, .66f, .33f); lineStyle.normal.textColor = new Color(.86f, .82f, .72f);
                float lineHeight = 40f, top = Screen.height * .5f - IntroLines.Length * lineHeight * .5f;
                for (int index = 0; index < IntroLines.Length; index++)
                {
                    float alpha = Mathf.Clamp01((t - index * LineGap) / Fade) * Mathf.Clamp01((Duration - t) / 1.2f);
                    if (alpha <= 0) continue;
                    var style = index == 0 || index == IntroLines.Length - 1 ? titleStyle : lineStyle;
                    var colour = style.normal.textColor; colour.a = alpha; GUI.color = new Color(1, 1, 1, alpha);
                    GUI.Label(new Rect(Screen.width * .1f, top + index * lineHeight, Screen.width * .8f, lineHeight), IntroLines[index], style);
                }
                GUI.color = new Color(1, 1, 1, .7f * overlay);
                GUI.Label(new Rect(0, 0, Screen.width - 24, Screen.height - 18), "SPACE / ENTER - skip", hintStyle);
            }
            finally { GUI.color = tint; }
        }

        // The STORY section of How to Play, laid out in parts: the intro as a quote, the way out with this character's
        // progress ticked off, the radio logs heard so far, and the run's status.
        internal static void DrawPage(GUIStyle header, GUIStyle text)
        {
            var quote = new GUIStyle(text) { fontStyle = FontStyle.Italic, wordWrap = true };
            quote.normal.textColor = new Color(.86f, .82f, .72f);
            var done = new GUIStyle(text) { wordWrap = true }; done.normal.textColor = new Color(.55f, .8f, .45f);
            var todo = new GUIStyle(text) { wordWrap = true }; todo.normal.textColor = new Color(.75f, .72f, .65f);
            var sub = new GUIStyle(header) { fontSize = Math.Max(12, header.fontSize - 2) };
            var id = SurvivalProfile.ActiveId;
            var state = id == null ? new HashSet<string>() : ReadState(id);
            if (state.Contains("ended")) GUILayout.Label("RUN COMPLETE - Kestrel made it out. The saves of this run are archived.", done);
            else if (state.Contains("escaped")) GUILayout.Label("ESCAPED - Kestrel made it out, and came back for the others.", done);
            GUILayout.Label(string.Join("\n", IntroLines), quote);
            GUILayout.Space(8);
            GUILayout.Label("THE WAY OUT", sub);
            GUILayout.Label("The traders can get you out - for a price. Finish all 150 tasks of the campaign \"Still Breathing\" (five acts, " +
                            "eight traders; each act opens when the last one's story is done), then go to the Lighthouse after dark " +
                            "(21:00-05:00) and hold position at the boat by the Path to Shoreline extract on the coast.", text);
            var progress = id == null ? null : ReadProgress(id);
            var lines = string.IsNullOrEmpty(progress)
                ? new[] { "[ ] Every task of the campaign: 0/150",
                          "[ ] A place to stand: a bedroll, two foundations, four walls and a door",
                          "[ ] A name: standing 0.20 or more with three traders",
                          "[ ] Something they want: carry a rare item (LEDX, graphics card, bitcoin, golden rooster, Tetriz or Roler)" }
                : progress.Split('\n').Where(line => line.StartsWith("[")).ToArray();
            foreach (var line in lines)
            {
                bool ticked = line.StartsWith("[x]");
                GUILayout.Label((ticked ? "DONE     " : "TO DO    ") + line.Substring(Math.Min(4, line.Length)), ticked ? done : todo);
            }
            if (string.IsNullOrEmpty(progress)) GUILayout.Label("(Your progress shows here after your next time in the world.)", todo);
            var heard = SurvivalMilestones.Beats.Where(beat => state.Contains(beat.Id)).ToList();
            GUILayout.Space(8);
            GUILayout.Label("RADIO LOGS (" + heard.Count + " of " + SurvivalMilestones.Beats.Length + ")", sub);
            if (heard.Count == 0) GUILayout.Label("Nothing on the radio yet. Build somewhere to sleep.", todo);
            foreach (var beat in heard) GUILayout.Label(beat.Title.ToUpperInvariant() + " - " + string.Join(" ", beat.Lines), quote);
        }

        // For the Story section of How to Play.
        internal static string StoryText
        {
            get
            {
                var text = string.Join("\n", IntroLines) +
                    "\n\nTHE WAY OUT. The traders can get you out - for a price:\n" +
                    "- a place to stand: a bedroll, two foundations, four walls and a door;\n" +
                    "- a name: standing 0.20 or more with three traders;\n" +
                    "- something they want: carry a rare item (LEDX, graphics card, bitcoin, golden rooster, Tetriz or Roler).\n" +
                    "Then go to the Lighthouse after dark (21:00-05:00) and hold position at the boat by the Path to Shoreline " +
                    "extract on the coast. A radio log plays as you reach each step.";
                var id = SurvivalProfile.ActiveId;
                if (id == null) return text;
                var state = ReadState(id);
                var progress = ReadProgress(id);
                if (!string.IsNullOrEmpty(progress)) text += "\n\nYOUR PROGRESS (last time in the world)\n" + progress;
                var heard = SurvivalMilestones.Beats.Where(beat => state.Contains(beat.Id)).ToList();
                if (heard.Count > 0)
                    text += "\n\nRADIO LOGS\n" + string.Join("\n", heard.Select(beat => beat.Title + ": " + string.Join(" ", beat.Lines)));
                if (state.Contains("ended")) text += "\n\nRUN COMPLETE - Kestrel made it out. The saves of this run are archived.";
                else if (state.Contains("escaped")) text += "\n\nESCAPED - Kestrel made it out, and came back for the others.";
                return text;
            }
        }
    }
}
