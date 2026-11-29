using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Comfort.Common;
using EFT;
using EFT.Quests;
using EFT.HealthSystem;
using EFT.InventoryLogic;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // The Survival ending (Claude, Nov 24 2026; STORY.md). Runs beside the intro in the construction plugin:
    // - keeps per-character story numbers (time in the zone, trees felled, deaths) in config/TarkovSurvival/story/<id>.txt;
    // - every few seconds reads what the character has done (base save, native quests, trader standing, carried items)
    //   and plays each story beat once as a short radio log;
    // - once the way out is open (Core SurvivalMilestones), the boat waits at a native Lighthouse extract after dark:
    //   hold position there and the ending plays, with the run's numbers and the CONTINUE / END THE RUN choice.
    // END THE RUN copies the character's Survival saves into config/TarkovSurvival/archive (never deletes or moves
    // anything) and marks the story finished; nothing changes until it is confirmed.
    internal static class SurvivalEnding
    {
        internal static readonly MilestoneRules Rules = new MilestoneRules();
        internal static readonly string[] EscapeExtracts = { "Shorl_free", "Coastal_South_Road" };
        private static readonly string[] BuildMaps = { "Woods", "Shoreline", "Lighthouse" };

        // QA / diagnostics
        internal static MilestoneSnapshot Last;
        internal static int BeatsShown, EndingsStarted, Continued, Ended;
        internal static string LastArchive, EscapePoint, Phase = "idle";
        internal static float HoldProgress;

        private enum Stage { None, Lines, Stats, ConfirmEnd, Done }
        private static Stage stage;
        private static float stageStarted, nextScan, nextFlush, holdStarted = -1, noticeUntil;
        private static string profile, notice;
        private static double pendingSeconds;
        private static bool wasAlive;
        private static readonly Queue<StoryBeat> beatQueue = new Queue<StoryBeat>();
        private static StoryBeat beatShowing; private static float beatStarted, arrivedAt, lastBeatEnded = -999f;
        private static Vector3? escapeAt; private static string escapeMap; private static float nextEscapeLookup;
        // True once escapeAt is a checked standing spot (not just the extract's centre); until then the search repeats.
        private static bool escapeVerified;
        private static List<string> stats = new List<string>();
        private static GUIStyle lineStyle, titleStyle, hintStyle, panelStyle;

        internal static bool Active => stage != Stage.None && stage != Stage.Done;

        internal static void Felled(string profileId) => SurvivalStory.AddCount(profileId, "felled", 1);

        internal static void Update()
        {
            var world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
            var player = world?.MainPlayer;
            if (player == null || player.Side == EPlayerSide.Savage || !SurvivalProfile.Matches(player.ProfileId))
            { escapeAt = null; escapeMap = null; escapeVerified = false; wasAlive = false; arrivedAt = 0; return; }
            profile = player.ProfileId;
            bool alive = player.HealthController?.IsAlive == true;
            if (wasAlive && !alive) { SurvivalStory.AddCount(profile, "deaths", 1); if (Active) Finish(player, false); }
            wasAlive = alive;
            if (!alive) return;

            pendingSeconds += Time.unscaledDeltaTime;
            if (Time.realtimeSinceStartup >= nextFlush) { nextFlush = Time.realtimeSinceStartup + 60f; SurvivalStory.AddCount(profile, "seconds", (long)pendingSeconds); pendingSeconds -= (long)pendingSeconds; }

            if (Active) { UpdateEnding(player); return; }
            if (SurvivalStory.Running) return;   // the intro plays first

            if (Time.realtimeSinceStartup >= nextScan)
            {
                nextScan = Time.realtimeSinceStartup + 5f;
                Last = Snapshot(player);
                SurvivalStory.WriteProgress(profile, SurvivalMilestones.Checklist(Last, Rules));
                var state = SurvivalStory.ReadState(profile);
                foreach (var id in SurvivalMilestones.UnlockedBeats(Last, Rules))
                    if (!state.Contains(id) && beatQueue.All(beat => beat.Id != id) && beatShowing?.Id != id)
                        beatQueue.Enqueue(SurvivalMilestones.Beats.First(beat => beat.Id == id));
            }
            if (arrivedAt == 0) arrivedAt = Time.realtimeSinceStartup;
            // Paced: nothing in the first 20 s in the world, then at least 45 s between radio logs (a character with a lot
            // done already hears them one by one, not back to back).
            if (beatShowing == null && beatQueue.Count > 0 && Time.realtimeSinceStartup - arrivedAt >= 20f &&
                Time.realtimeSinceStartup - lastBeatEnded >= 45f)
            {
                beatShowing = beatQueue.Dequeue(); beatStarted = Time.realtimeSinceStartup; BeatsShown++;
                SurvivalStory.Mark(profile, beatShowing.Id);
                SurvivalFeedback.Sound(EFT.UI.EUISoundType.QuestSubTrackComplete);
            }
            if (beatShowing != null && Time.realtimeSinceStartup - beatStarted > 9f) { beatShowing = null; lastBeatEnded = Time.realtimeSinceStartup; }

            CheckEscape(world, player);
        }

        internal static MilestoneSnapshot Snapshot(Player player)
        {
            var snapshot = new MilestoneSnapshot();
            try
            {
                var store = new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"), player.ProfileId);
                snapshot.Bedrolls = store.LoadBedrolls().Count;
                foreach (var map in BuildMaps)
                {
                    snapshot.Foundations += store.LoadFoundations(map).Count + store.LoadTriangles(map).Count;
                    var edges = store.LoadEdgePieces(map);
                    snapshot.Walls += edges.Count(edge => edge.IsWall || edge.IsWindow);
                    snapshot.Walls += store.LoadTriangleWalls(map).Count;
                    snapshot.Doors += edges.Count(edge => !edge.IsWall && !edge.IsWindow && !string.IsNullOrEmpty(edge.DoorId));
                }
            }
            catch { }
            var profileData = player.Profile;
            snapshot.TasksFinished = profileData?.QuestsData?.Count(quest => quest != null && quest.Status == EQuestStatus.Success) ?? 0;
            var campaign = CampaignQuestIds();
            snapshot.CampaignTasksTotal = campaign.Count;
            snapshot.CampaignTasksFinished = profileData?.QuestsData?.Count(quest => quest != null && quest.Status == EQuestStatus.Success &&
                campaign.Contains(quest.Id.ToString())) ?? 0;
            snapshot.TraderStandings = profileData?.TradersInfo?.Values.Where(info => info != null).Select(info => info.Standing).ToArray() ?? Array.Empty<double>();
            try
            {
                snapshot.RareItemsCarried = player.Inventory.Equipment.GetAllItems()
                    .Count(item => MilestoneRules.RareTemplates.Contains(item.TemplateId.ToString()));
            }
            catch { }
            return snapshot;
        }

        private static void CheckEscape(GameWorld world, Player player)
        {
            if (!string.Equals(world.LocationId, "Lighthouse", StringComparison.OrdinalIgnoreCase)) { holdStarted = -1; Phase = "idle"; return; }
            if (SurvivalStory.ReadState(profile).Contains("escaped")) { Phase = "escaped"; return; }
            // The extracts are set up a little after arrival: keep looking (every few seconds) until the boat's extract exists.
            // The standing-spot search repeats until it succeeds: right after arrival the ground and navigation
            // around the boat may not be loaded yet, and the first answer must not stick.
            if (escapeMap != world.LocationId || ((escapeAt == null || !escapeVerified) && Time.realtimeSinceStartup >= nextEscapeLookup))
            { if (escapeMap != world.LocationId) escapeVerified = false; escapeMap = world.LocationId; escapeAt = FindEscape(world); nextEscapeLookup = Time.realtimeSinceStartup + (escapeAt != null && !escapeVerified ? 10f : 3f); }
            if (escapeAt == null || Last == null) return;
            // Horizontal distance with a height limit: the boat point is on the ground, the player may be a step up or down.
            var offset = player.Position - escapeAt.Value;
            float distance = Mathf.Abs(offset.y) > 4f ? float.MaxValue : new Vector2(offset.x, offset.z).magnitude;
            if (distance > Rules.EscapeRadius) { holdStarted = -1; HoldProgress = 0; Phase = "away"; return; }
            if (!SurvivalMilestones.EscapeOpen(Last, Rules))
            {
                Phase = "closed";
                Notice("The boat won't take you yet.\n" + string.Join("\n", SurvivalMilestones.Checklist(Last, Rules).Take(3)));
                return;
            }
            int hour = world.GameDateTime?.Calculate().Hour ?? 12;
            if (!SurvivalMilestones.IsNight(hour, Rules)) { Phase = "day"; Notice("The boat only runs after dark (" + Rules.NightStartHour + ":00-0" + Rules.NightEndHour + ":00)."); holdStarted = -1; return; }
            if (holdStarted < 0) { holdStarted = Time.realtimeSinceStartup; SurvivalFeedback.Sound(EFT.UI.EUISoundType.QuestStarted); }
            Phase = "holding";
            HoldProgress = Mathf.Clamp01((Time.realtimeSinceStartup - holdStarted) / Rules.EscapeHoldSeconds);
            Notice("Hold position at the boat... " + Mathf.CeilToInt(Rules.EscapeHoldSeconds * (1 - HoldProgress)));
            if (HoldProgress >= 1f) BeginEnding(player);
        }

        private static Vector3? FindEscape(GameWorld world)
        {
            var controller = world.ExfiltrationController;
            var points = (controller?.ExfiltrationPoints ?? Array.Empty<EFT.Interactive.ExfiltrationPoint>())
                .Concat(controller?.ScavExfiltrationPoints ?? Array.Empty<EFT.Interactive.ScavExfiltrationPoint>()).ToArray();
            if (points.Length == 0) points = UnityEngine.Object.FindObjectsOfType<EFT.Interactive.ExfiltrationPoint>();
            foreach (var name in EscapeExtracts)
            {
                var point = points.FirstOrDefault(candidate => candidate?.Settings?.Name == name);
                if (point == null) continue;
                var collider = point.GetComponent<Collider>() ?? point.GetComponentInChildren<Collider>();
                EscapePoint = name;
                var center = collider == null ? point.transform.position : collider.bounds.center;
                // The boat waits on solid, walkable ground near the extract - a spot a save can be restored at (the
                // extract's own centre can be over water or rocks).
                var spot = StandingSpot(world.LocationId, center);
                escapeVerified = spot != null;
                if (spot == null && Physics.Raycast(center + Vector3.up * 12f, Vector3.down, out var below, 80f, LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore))
                    center = below.point;   // not checked, but on the ground rather than up in the trigger box
                return spot ?? center;
            }
            return null;
        }

        internal static Vector3? EscapePosition => escapeAt;
        // The campaign's task ids, read once from the server mod's export (same folder the objective bridge reads).
        private static HashSet<string> campaignIds;
        internal static HashSet<string> CampaignQuestIds()
        {
            if (campaignIds != null) return campaignIds;
            var ids = new HashSet<string>(StringComparer.Ordinal);
            try
            {
                string path = System.IO.Path.Combine(BepInEx.Paths.GameRootPath, "SPT_Runtime", "user", "mods", "TarkovSurvival", "quests-native", "survival-quests.json");
                foreach (var property in Newtonsoft.Json.Linq.JObject.Parse(System.IO.File.ReadAllText(path)).Properties()) ids.Add(property.Name);
            }
            catch { }
            return campaignIds = ids;
        }

        internal static string LastSpotCheck;   // QA

        // The first spot within 10 m of the extract (rings of 8, then 16 directions) with a walkable floor and standing room,
        // checked the same way a restored save is.
        private static Vector3? StandingSpot(string map, Vector3 center)
        {
            // Prefer ground on the navigation mesh; otherwise the same standing checks a restored save passes first
            // (a living player can stand off the mesh - the Lighthouse shore by the boat has none).
            return StandingSpot(map, center, true) ?? StandingSpot(map, center, false);
        }

        private static Vector3? StandingSpot(string map, Vector3 center, bool navigation)
        {
            var terrain = new RaidArrivalTerrain(map, requireNavigation: navigation);
            int tried = 0; string why = "-";
            foreach (float radius in new[] { 0f, 1.5f, 3f, 4.5f, 6f, 8f, 10f })
            {
                int directions = radius == 0 ? 1 : radius < 6f ? 8 : 16;
                for (int step = 0; step < directions; step++)
                {
                    float angle = step * (360f / directions) * Mathf.Deg2Rad;
                    float x = center.x + Mathf.Sin(angle) * radius, z = center.z + Mathf.Cos(angle) * radius;
                    tried++;
                    // The extract's trigger box can be tall (its centre ~20 m above the shore on Lighthouse): search far enough down.
                    if (!Physics.Raycast(new Vector3(x, center.y + 12f, z), Vector3.down, out var ground, 80f, LayersMaskController.PlayerCollisionsMask, QueryTriggerInteraction.Ignore))
                    { why = "no ground"; continue; }
                    if (!terrain.TryGetFeetHeight(x, ground.point.y, z, out float feet)) { why = "feet: " + terrain.LastRejection; continue; }
                    if (!terrain.CanStandAt(new WorldPosition { Map = map, X = x, Y = feet, Z = z })) { why = "stand: " + terrain.LastRejection; continue; }
                    LastSpotCheck = "spot " + tried + " at " + radius + " m" + (navigation ? "" : " (off the navigation mesh)");
                    return new Vector3(x, feet, z);
                }
            }
            LastSpotCheck = "no standing spot in " + tried + " tries (last: " + why + ")";
            return null;
        }

        // After the ending the player is set down at the boat if where they stand could not be restored from a save.
        private static void SetDownAtBoat(Player player)
        {
            if (escapeAt == null || player == null) return;
            try
            {
                var map = Singleton<GameWorld>.Instance.LocationId;
                var terrain = new RaidArrivalTerrain(map, player.gameObject.transform);
                var at = player.Position;
                if (terrain.TryGetFeetHeight(at.x, at.y, at.z, out float feet) &&
                    terrain.CanStandAt(new WorldPosition { Map = map, X = at.x, Y = feet, Z = at.z }))
                { LastSpotCheck += "; already on restorable ground"; return; }
                // Never set the player down on a spot that was not checked (the extract's own centre can be water or rock).
                if (!escapeVerified)
                {
                    var world = Singleton<GameWorld>.Instance;
                    var found = FindEscape(world);
                    if (escapeVerified) escapeAt = found;
                }
                if (!escapeVerified) { LastSpotCheck += "; no checked spot - left in place"; return; }
                player.Teleport(escapeAt.Value + Vector3.up * .05f, false);
                LastSpotCheck += "; set down at the boat";
            }
            catch { }
        }

        internal static void BeginEnding(Player player)
        {
            stage = Stage.Lines; stageStarted = Time.realtimeSinceStartup; EndingsStarted++; holdStarted = -1; Phase = "ending";
            try { (player.HealthController as ActiveHealthController)?.SetDamageCoeff(0f); } catch { }
            SurvivalFeedback.Sound(EFT.UI.EUISoundType.QuestCompleted);
            var counts = SurvivalStory.ReadCounts(player.ProfileId);
            var snapshot = Last ?? Snapshot(player);
            int structures = 0;
            try
            {
                var store = new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"), player.ProfileId);
                foreach (var map in BuildMaps)
                    structures += store.LoadFoundations(map).Count + store.LoadTriangles(map).Count + store.LoadEdgePieces(map).Count +
                                  store.LoadFloors(map).Count + store.LoadStairs(map).Count + store.LoadPitchedRoofs(map).Count +
                                  store.LoadDeployables(map).Count + store.LoadStorage(map).Count + store.LoadWorkbenches(map).Count +
                                  store.LoadTriangleWalls(map).Count + store.LoadTriangleRoofs(map).Count;
                structures += store.LoadBedrolls().Count;
            }
            catch { }
            stats = new List<string>
            {
                "Time in the zone: " + SurvivalMilestones.ZoneTime(counts.TryGetValue("seconds", out var s) ? s + pendingSeconds : pendingSeconds) + " (in-game)",
                "Structures built: " + structures,
                "Trees felled: " + (counts.TryGetValue("felled", out var f) ? f : 0),
                "Traders who know your name: " + SurvivalMilestones.TradersAt(snapshot, Rules.NameStanding),
                "Tasks finished: " + snapshot.TasksFinished,
                "Deaths: " + (counts.TryGetValue("deaths", out var d) ? d : 0),
            };
        }

        private static void UpdateEnding(Player player)
        {
            float lineTime = SurvivalMilestones.EndingLines.Length * 3.2f + 2f;
            if (stage == Stage.Lines && Time.realtimeSinceStartup - stageStarted > lineTime) { stage = Stage.Stats; stageStarted = Time.realtimeSinceStartup; }
            if (stage == Stage.Stats)
            {
                if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) Finish(player, false);
                else if (Input.GetKeyDown(KeyCode.End)) { stage = Stage.ConfirmEnd; stageStarted = Time.realtimeSinceStartup; }
            }
            else if (stage == Stage.ConfirmEnd)
            {
                if (Input.GetKeyDown(KeyCode.Y)) Finish(player, true);
                else if (Input.GetKeyDown(KeyCode.Backspace) || Input.GetKeyDown(KeyCode.Escape)) { stage = Stage.Stats; stageStarted = Time.realtimeSinceStartup; }
            }
        }

        // QA: choose as a player would (keyboard is not reachable in the hidden client).
        internal static void Choose(bool end, bool confirm)
        {
            var player = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance.MainPlayer : null;
            if (player == null || !Active) return;
            if (stage == Stage.Lines) { stage = Stage.Stats; stageStarted = Time.realtimeSinceStartup; }
            if (!end) { Finish(player, false); return; }
            stage = Stage.ConfirmEnd;
            if (confirm) Finish(player, true);
        }

        internal static string StageName => stage.ToString();

        private static void Finish(Player player, bool endRun)
        {
            stage = Stage.Done; Phase = endRun ? "ended" : "continued";
            SetDownAtBoat(player);
            try { (player.HealthController as ActiveHealthController)?.SetDamageCoeff(1f); } catch { }
            SurvivalStory.Mark(player.ProfileId, "escaped");
            if (!endRun)
            {
                Continued++;
                SurvivalFeedback.Report("ESCAPED. Kestrel came back for the others. Everything you own is still here.");
                return;
            }
            try
            {
                LastArchive = Archive(player.ProfileId);
                SurvivalStory.Mark(player.ProfileId, "ended");
                Ended++;
                SurvivalFeedback.Report("Run complete. Your saves are archived in " + LastArchive +
                    ". This character stays playable; start a new Survival character for a fresh run.");
            }
            catch (Exception error)
            {
                SurvivalFeedback.Report("The run could not be archived, so nothing was changed. (" + error.Message + ")");
            }
        }

        // Copies (never moves or deletes) every Survival file of this character, with SHA-256 hashes.
        internal static string Archive(string profileId)
        {
            string root = Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival");
            string target = Path.Combine(root, "archive", profileId + "-" + DateTime.Now.ToString("yyyyMMddTHHmmss"));
            Directory.CreateDirectory(target);
            var hashes = new List<string>();
            foreach (var folder in new[] { "player-checkpoints", "base-markers", "story" })
            {
                var source = Path.Combine(root, folder);
                if (!Directory.Exists(source)) continue;
                foreach (var file in Directory.GetFiles(source, profileId + "*"))
                {
                    if (file.EndsWith(".lock", StringComparison.OrdinalIgnoreCase) || file.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) continue;
                    var copy = Path.Combine(target, folder + "-" + Path.GetFileName(file));
                    File.Copy(file, copy, false);
                    using (var sha = SHA256.Create()) using (var stream = File.OpenRead(copy))
                        hashes.Add(BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "") + " " + Path.GetFileName(copy));
                }
            }
            if (hashes.Count == 0) throw new IOException("No Survival saves were found for this character.");
            File.WriteAllLines(Path.Combine(target, "hashes.txt"), hashes);
            return target;
        }

        private static void Notice(string text) { notice = text; noticeUntil = Time.realtimeSinceStartup + 1.5f; }

        internal static void Draw()
        {
            if (Event.current == null || Event.current.type != EventType.Repaint) return;
            if (lineStyle == null)
            {
                lineStyle = new GUIStyle(SurvivalSkin.Header) { fontSize = 22, alignment = TextAnchor.MiddleCenter, wordWrap = true, fontStyle = FontStyle.Normal };
                titleStyle = new GUIStyle(lineStyle) { fontSize = 28, fontStyle = FontStyle.Bold };
                hintStyle = new GUIStyle(SurvivalSkin.Hint) { fontSize = 15, alignment = TextAnchor.MiddleCenter, wordWrap = true };
                panelStyle = new GUIStyle(SurvivalSkin.Notice) { fontSize = 15, alignment = TextAnchor.MiddleCenter, wordWrap = true };
            }
            var tint = GUI.color;
            try
            {
                if (Active) { DrawEnding(); return; }
                if (beatShowing != null)
                {
                    float t = Time.realtimeSinceStartup - beatStarted, alpha = Mathf.Clamp01(t / .8f) * Mathf.Clamp01((9f - t) / 1f);
                    GUI.color = new Color(1, 1, 1, alpha);
                    var rect = new Rect(Screen.width * .5f - 300, Screen.height * .12f, 600, 92);
                    GUI.Box(rect, GUIContent.none, SurvivalSkin.Notice);
                    GUI.Label(new Rect(rect.x, rect.y + 6, rect.width, 22), "RADIO LOG - " + beatShowing.Title.ToUpperInvariant(), SurvivalSkin.Header);
                    GUI.Label(new Rect(rect.x + 12, rect.y + 30, rect.width - 24, 56), string.Join("\n", beatShowing.Lines), panelStyle);
                }
                else if (notice != null && Time.realtimeSinceStartup < noticeUntil)
                    GUI.Label(new Rect(Screen.width * .5f - 300, Screen.height * .62f, 600, 90), notice, panelStyle);
            }
            finally { GUI.color = tint; }
        }

        private static readonly Color Amber = new Color(.83f, .66f, .33f), Bone = new Color(.86f, .82f, .72f), Dim = new Color(.62f, .6f, .55f);

        private static void Fill(Rect rect, Color colour) { GUI.color = colour; GUI.DrawTexture(rect, Texture2D.whiteTexture); }

        private static void DrawEnding()
        {
            float t = Time.realtimeSinceStartup - stageStarted, w = Screen.width, h = Screen.height;
            float fade = stage == Stage.Lines ? Mathf.Clamp01(t / 1.2f) : 1f;
            // Black screen with cinematic letterbox bars and a thin amber rule under the top bar.
            Fill(new Rect(0, 0, w, h), new Color(0, 0, 0, .94f * fade));
            float bar = h * .11f;
            Fill(new Rect(0, 0, w, bar), new Color(0, 0, 0, fade));
            Fill(new Rect(0, h - bar, w, bar), new Color(0, 0, 0, fade));
            Fill(new Rect(w * .3f, bar + 2, w * .4f, 2), new Color(Amber.r, Amber.g, Amber.b, .55f * fade));
            if (stage == Stage.Lines)
            {
                var lines = SurvivalMilestones.EndingLines; float lineHeight = 52f, top = h * .5f - lines.Length * lineHeight * .5f;
                for (int index = 0; index < lines.Length; index++)
                {
                    float alpha = Mathf.Clamp01((t - 1f - index * 3.2f) / 1f); if (alpha <= 0) continue;
                    var style = index == lines.Length - 1 ? titleStyle : lineStyle;
                    style.normal.textColor = index == lines.Length - 1 ? Amber : Bone;
                    GUI.color = new Color(1, 1, 1, alpha);
                    GUI.Label(new Rect(w * .1f, top + index * lineHeight, w * .8f, lineHeight), lines[index], style);
                }
                return;
            }
            float appear = Mathf.Clamp01(t / .8f);
            GUI.color = new Color(1, 1, 1, appear);
            titleStyle.normal.textColor = Amber; lineStyle.normal.textColor = Bone;
            float y = bar + h * .07f;
            GUI.Label(new Rect(0, y, w, 40), "CALLSIGN KESTREL - OUT OF THE ZONE", titleStyle); y += 48;
            GUI.Label(new Rect(0, y, w, 24), "Norvinsk special economic zone - after action", hintStyle); y += 44;
            // Two aligned columns: label on the left of the centre line, value on the right.
            var label = new GUIStyle(lineStyle) { alignment = TextAnchor.MiddleRight, fontSize = 20 }; label.normal.textColor = Dim;
            var value = new GUIStyle(lineStyle) { alignment = TextAnchor.MiddleLeft, fontSize = 20 }; value.normal.textColor = Bone;
            foreach (var line in stats)
            {
                int split = line.IndexOf(':');
                string name = split > 0 ? line.Substring(0, split) : line, amount = split > 0 ? line.Substring(split + 1).Trim() : "";
                GUI.Label(new Rect(0, y, w * .5f - 16, 32), name.ToUpperInvariant(), label);
                GUI.Label(new Rect(w * .5f + 16, y, w * .5f - 16, 32), amount, value);
                y += 36;
            }
            Fill(new Rect(w * .5f - 1, bar + h * .07f + 92, 1, stats.Count * 36), new Color(Amber.r, Amber.g, Amber.b, .35f * appear));
            y += 28;
            GUI.color = new Color(1, 1, 1, appear);
            if (stage == Stage.Stats)
            {
                DrawChoice(new Rect(w * .5f - 430, y, 410, 92), "ENTER", "CONTINUE", "Back into the same world. Everything kept, marked ESCAPED.");
                DrawChoice(new Rect(w * .5f + 20, y, 410, 92), "END", "END THE RUN", "The story is complete. Your saves are copied to an archive; nothing is deleted.");
            }
            else
            {
                DrawChoice(new Rect(w * .5f - 300, y, 600, 92), "Y", "END THE RUN?", "Your saves are copied to an archive and this story is marked complete.");
                GUI.Label(new Rect(0, y + 100, w, 26), "BACKSPACE - go back", hintStyle);
            }
        }

        private static void DrawChoice(Rect rect, string key, string title, string text)
        {
            var tint = GUI.color;
            Fill(rect, new Color(.08f, .08f, .06f, .9f * tint.a));
            Fill(new Rect(rect.x, rect.y, rect.width, 3), new Color(Amber.r, Amber.g, Amber.b, .8f * tint.a));
            GUI.color = tint;
            var keyStyle = new GUIStyle(titleStyle) { fontSize = 16, alignment = TextAnchor.MiddleCenter }; keyStyle.normal.textColor = Color.black;
            Fill(new Rect(rect.x + 14, rect.y + 16, 70, 28), new Color(Amber.r, Amber.g, Amber.b, tint.a)); GUI.color = tint;
            GUI.Label(new Rect(rect.x + 14, rect.y + 16, 70, 28), key, keyStyle);
            var head = new GUIStyle(titleStyle) { fontSize = 20, alignment = TextAnchor.MiddleLeft }; head.normal.textColor = Bone;
            GUI.Label(new Rect(rect.x + 96, rect.y + 14, rect.width - 108, 32), title, head);
            var body = new GUIStyle(hintStyle) { alignment = TextAnchor.UpperLeft, fontSize = 14 };
            GUI.Label(new Rect(rect.x + 14, rect.y + 52, rect.width - 28, 38), text, body);
        }
    }
}
