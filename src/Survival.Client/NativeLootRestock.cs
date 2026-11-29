using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using SPT.Common.Http;
using UnityEngine;
using FlatItem = JsonType.FlatItem;

namespace TarkovSurvival.Client
{
    // Renewable world loot (Claude, 2026-11-23). In a long Survival stay a map is never reloaded, so searched
    // containers stayed empty forever. A native static container that has been empty for a while, and that the
    // player is away from and cannot see, gets a fresh roll from the server (/survival/loot/restock: SPT's own
    // static-container generator for this map plus the Survival loot economy). Items are rebuilt with Tarkov's own
    // ItemFactory straight into the container's grid. Player-built storage and unknown containers are never touched
    // (the server only knows the map's native static containers). Survival characters only.
    internal sealed class NativeLootRestock
    {
        private readonly ConfigEntry<bool> enabled;
        private readonly ConfigEntry<int> emptyMinutes, checkSeconds, perCheck;
        private readonly ConfigEntry<float> minDistance;
        private readonly ManualLogSource log;
        private readonly Dictionary<string, float> emptySince = new Dictionary<string, float>(StringComparer.Ordinal);
        private readonly HashSet<string> unknown = new HashSet<string>(StringComparer.Ordinal);
        // Only containers seen holding loot can refill: many native containers spawn empty by design, and refilling
        // those would leave far more loot than a fresh raid.
        private readonly HashSet<string> hadLoot = new HashSet<string>(StringComparer.Ordinal);
        // Loot behind key-locked doors (and containers that need a key) only renews when the map is re-entered
        // after a transit (user, 2026-11-23): never on the timer.
        private readonly HashSet<string> keyLoot = new HashSet<string>(StringComparer.Ordinal);
        internal int KeyLootCount => keyLoot.Count;
        private GameWorld world;
        private LootableContainer[] containers = new LootableContainer[0];
        private float nextCheck;
        private bool busy;
        internal int Restocked { get; private set; }
        internal string LastResult { get; private set; } = "";
        // Anti-farming (Claude, 2026-11-23): Tarkov re-rolls every container when a map is re-entered, so looting a
        // room, transiting out and straight back would farm it. Containers the player took anything from are
        // remembered per map (real time, so time spent elsewhere or with the game closed counts). On re-entry, any
        // that were looted less than EmptyMinutes ago are emptied again and refill on the normal timer instead.
        // Key-room loot is exempt: it renews on re-entry by design.
        private readonly Dictionary<string, int> baseline = new Dictionary<string, int>(StringComparer.Ordinal);
        // Loose loot on the ground (Claude, 2026-11-23): items present when the map loaded, by item id. When one is
        // gone and now sits in the player's gear, its spot is remembered ("loose@x,y,z"); a re-entry within
        // EmptyMinutes removes whatever the game re-rolled on that spot. Loose loot never refills in-session.
        private readonly Dictionary<string, LootItem> looseBaseline = new Dictionary<string, LootItem>(StringComparer.Ordinal);
        private readonly Dictionary<string, Vector3> loosePosition = new Dictionary<string, Vector3>(StringComparer.Ordinal);
        private readonly List<KeyValuePair<Vector3, Vector3>> keyRooms = new List<KeyValuePair<Vector3, Vector3>>();
        internal int ReentryLooseRemoved { get; private set; }
        private Dictionary<string, Dictionary<string, DateTime>> looted;
        private string lootedFile, lootedProfile;
        private float nextTrack;
        private bool reentryDone;
        internal int ReentryEmptied { get; private set; }
        private readonly List<string> trace = new List<string>();

        internal NativeLootRestock(ConfigFile config, ManualLogSource log)
        {
            this.log = log;
            enabled = config.Bind("LootRestock", "Enabled", true, "Searched containers slowly refill while you stay on a map.");
            emptyMinutes = config.Bind("LootRestock", "EmptyMinutes", 25, "Minutes a container must stay empty before it can refill (5-600).");
            minDistance = config.Bind("LootRestock", "MinimumDistance", 40f, "Refill only containers at least this far from you (20-500 m) and out of your line of sight.");
            checkSeconds = config.Bind("LootRestock", "CheckSeconds", 60, "How often containers are checked (15-600 s).");
            perCheck = config.Bind("LootRestock", "MaxPerCheck", 4, "Most containers refilled per check (1-8).");
        }

        internal float EmptyMinutes => Mathf.Clamp(emptyMinutes.Value, 5, 600);

        internal void Tick(GameWorld current, Player player)
        {
            try
            {
                if (!enabled.Value || busy || current == null || player == null || !player.IsYourPlayer || !player.HealthController.IsAlive || !SurvivalProfile.Matches(player.ProfileId))
                    return;
                if (!ReferenceEquals(current, world))
                {
                    world = current; emptySince.Clear(); unknown.Clear(); hadLoot.Clear(); keyLoot.Clear(); baseline.Clear(); looseBaseline.Clear(); loosePosition.Clear(); keyRooms.Clear(); pendingLoose.Clear(); loosePasses = 0;
                    containers = new LootableContainer[0]; reentryDone = false; lastLootObjects = -1; worldSince = Time.realtimeSinceStartup; ReentryEmptied = 0; ReentryLooseRemoved = 0;
                    nextCheck = Time.realtimeSinceStartup + 20f; nextScan = 0; nextTrack = Time.realtimeSinceStartup + 3f;
                }
                if (!reentryDone)
                {
                    // Scan as soon as the native containers (and their loot) exist, then re-apply recent looting.
                    if (Time.realtimeSinceStartup < nextTrack) return;
                    nextTrack = Time.realtimeSinceStartup + 2f;
                    // Native loot (container contents and loose items) finishes spawning some seconds after the world
                    // starts, at different times per map: wait until both counts hold steady over two checks 2 s apart
                    // (and there is real loot), or 120 s at most.
                    int beforeContainers = containers.Length, lootObjects = UnityEngine.Object.FindObjectsOfType<LootItem>().Length;
                    Scan(current);
                    bool steady = containers.Length > 0 && hadLoot.Count > 0 && containers.Length == beforeContainers && lootObjects == lastLootObjects && lootObjects >= 20;
                    lastLootObjects = lootObjects;
                    if (!steady && Time.realtimeSinceStartup - worldSince < 120f) return;
                    reentryDone = true;
                    ApplyReentry(current, player);
                    ApplyLoose(current, false);
                    SnapshotLoose();
                    loosePasses = 2; nextLoosePass = Time.realtimeSinceStartup + 20f;
                }
                // Loose loot can keep spawning in batches: two more passes catch late items (+20 s, +45 s).
                if (loosePasses > 0 && Time.realtimeSinceStartup >= nextLoosePass)
                {
                    loosePasses--; nextLoosePass = Time.realtimeSinceStartup + 25f;
                    ApplyLoose(current, loosePasses == 0); SnapshotLoose();
                }
                if (Time.realtimeSinceStartup >= nextTrack) { nextTrack = Time.realtimeSinceStartup + 3f; Track(current, player); }
                if (Time.realtimeSinceStartup < nextCheck) return;
                nextCheck = Time.realtimeSinceStartup + Mathf.Clamp(checkSeconds.Value, 15, 600);
                if (containers.Length == 0 || Time.realtimeSinceStartup > nextScan) Scan(current);
                var due = Due(player, Time.realtimeSinceStartup);
                if (due.Count > 0) Request(current, player, due);
            }
            catch (Exception error) { log.LogWarning("Loot restock check failed: " + error.Message); }
        }

        private float nextScan;
        // Native containers finish initialising after the world starts; (re)scan lazily and every 10 minutes.
        internal void Scan(GameWorld current)
        {
            containers = UnityEngine.Object.FindObjectsOfType<LootableContainer>().Where(c => c != null && c.ItemOwner?.RootItem != null && !string.IsNullOrEmpty(c.Id)).ToArray();
            foreach (var c in containers)
            {
                int count = c.ItemOwner.RootItem.GetAllItems().Count() - 1;
                if (count > 0) hadLoot.Add(c.Id);
                if (!baseline.ContainsKey(c.Id)) baseline[c.Id] = count;
            }
            MarkKeyLoot();
            nextScan = Time.realtimeSinceStartup + 600f; int logged = lastScanCount; lastScanCount = containers.Length;
            if (containers.Length > 0 && containers.Length != logged) log.LogInfo("Loot restock watching " + containers.Length + " containers on " + current.LocationId + " (" + keyLoot.Count + " key-room/locked containers renew only on map re-entry).");
        }

        // Updates the empty timers and returns containers ready to refill (also used by QA with forceReady).
        internal List<LootableContainer> Due(Player player, float now, bool forceReady = false)
        {
            var camera = RaidAim.CameraFor(player);
            var eye = camera != null ? camera.transform.position : player.Position + Vector3.up * 1.6f;
            float wait = EmptyMinutes * 60f, far = Mathf.Clamp(minDistance.Value, 20f, 500f);
            var ready = new List<LootableContainer>();
            foreach (var container in containers)
            {
                if (container == null || unknown.Contains(container.Id) || keyLoot.Contains(container.Id)) continue;
                var root = container.ItemOwner?.RootItem;
                if (root == null) continue;
                if (root.GetAllItems().Skip(1).Any()) { emptySince.Remove(container.Id); hadLoot.Add(container.Id); continue; }
                if (!hadLoot.Contains(container.Id)) continue;
                if (!emptySince.TryGetValue(container.Id, out float since)) { emptySince[container.Id] = since = now; }
                if (!forceReady && now - since < wait) continue;
                var at = container.transform.position + Vector3.up * .4f;
                if (Vector3.Distance(at, player.Position) < far) continue;
                if (Visible(eye, at, container)) continue;
                ready.Add(container);
                if (ready.Count >= Mathf.Clamp(perCheck.Value, 1, 8)) break;
            }
            return ready;
        }

        // A keyed door's room side is the more enclosed one (shorter average horizontal clearance). Containers on
        // that side, within 12 m and on the same floor, count as key-room loot. Containers with their own key too.
        private void MarkKeyLoot()
        {
            keyRooms.Clear();
            foreach (var c in containers) if (!string.IsNullOrEmpty(c.KeyId)) keyLoot.Add(c.Id);
            int mask = LayersMaskController.PlayerCollisionsMask;
            foreach (var door in UnityEngine.Object.FindObjectsOfType<Door>())
            {
                if (door == null || string.IsNullOrEmpty(door.KeyId)) continue;
                var collider = door.GetComponentInChildren<Collider>();
                var center = collider != null ? collider.bounds.center : door.transform.position + Vector3.up;
                // Door leaf normal: the thinnest horizontal axis of its bounds, else the transform's right.
                var normal = door.transform.right;
                if (collider != null) { var size = collider.bounds.size; normal = size.x < size.z ? Vector3.right : Vector3.forward; }
                float a = Clearance(center + normal * 1.2f, mask), b = Clearance(center - normal * 1.2f, mask);
                var room = a <= b ? normal : -normal;
                keyRooms.Add(new KeyValuePair<Vector3, Vector3>(center, room));
                foreach (var c in containers)
                    if (InRoom(c.transform.position, center, room)) keyLoot.Add(c.Id);
            }
        }

        private static bool InRoom(Vector3 point, Vector3 center, Vector3 room)
        {
            var offset = point - center;
            if (Mathf.Abs(offset.y) > 2.6f || new Vector2(offset.x, offset.z).magnitude > 12f) return false;
            return Vector3.Dot(Vector3.ProjectOnPlane(offset, Vector3.up), room) > .3f;
        }

        private bool InKeyRoom(Vector3 point) => keyRooms.Any(zone => InRoom(point, zone.Key, zone.Value));

        private static bool LooseCandidate(LootItem loot) =>
            loot != null && !(loot is EFT.Interactive.Corpse) && loot.gameObject.activeInHierarchy && loot.Item != null && !loot.Item.QuestItem;

        private float worldSince, nextLoosePass;
        private int loosePasses;
        private int lastLootObjects = -1, lastScanCount = -1;
        private readonly List<Vector3> pendingLoose = new List<Vector3>();

        // Remove whatever the game re-rolled on loose spots the player emptied recently (after loose loot spawned).
        private void ApplyLoose(GameWorld current, bool final)
        {
            if (pendingLoose.Count == 0) return;
            var grounded = UnityEngine.Object.FindObjectsOfType<LootItem>().Where(LooseCandidate).ToArray();
            int removed = 0;
            foreach (var spot in pendingLoose)
                foreach (var loot in grounded.Where(l => l != null && l.gameObject.activeInHierarchy && Vector3.Distance(l.transform.position, spot) <= .6f).ToList())
                {
                    try { current.DestroyLoot(loot.ItemId); removed++; }
                    catch (Exception error) { log.LogWarning("Loot anti-farming could not remove loose item: " + error.Message); }
                }
            ReentryLooseRemoved += removed;
            if (removed > 0 || final)
                log.LogInfo("Loot anti-farming on " + current.LocationId + ": removed " + ReentryLooseRemoved + " re-rolled loose item(s) from " + pendingLoose.Count + " recently picked-up spot(s).");
            if (final) pendingLoose.Clear();
        }
        private void SnapshotLoose()
        {
            int all = 0, keyRoom = 0;
            foreach (var loot in UnityEngine.Object.FindObjectsOfType<LootItem>())
            {
                all++;
                if (!LooseCandidate(loot) || looseBaseline.ContainsKey(loot.Item.Id)) continue;
                if (InKeyRoom(loot.transform.position)) { keyRoom++; continue; }
                looseBaseline[loot.Item.Id] = loot; loosePosition[loot.Item.Id] = loot.transform.position;
            }
            log.LogInfo("Loot anti-farming tracking " + looseBaseline.Count + " loose item(s) (" + all + " loot objects, " + keyRoom + " in key rooms).");
        }

        private static string LooseKey(Vector3 p) => "loose@" + p.x.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "," +
            p.y.ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + "," + p.z.ToString("F1", System.Globalization.CultureInfo.InvariantCulture);

        private static bool TryParseLoose(string key, out Vector3 p)
        {
            p = default;
            if (!key.StartsWith("loose@", StringComparison.Ordinal)) return false;
            var parts = key.Substring(6).Split(',');
            var c = System.Globalization.CultureInfo.InvariantCulture;
            if (parts.Length != 3 || !float.TryParse(parts[0], System.Globalization.NumberStyles.Float, c, out p.x) ||
                !float.TryParse(parts[1], System.Globalization.NumberStyles.Float, c, out p.y) || !float.TryParse(parts[2], System.Globalization.NumberStyles.Float, c, out p.z)) return false;
            return true;
        }

        private static float Clearance(Vector3 from, int mask)
        {
            float total = 0;
            for (int i = 0; i < 12; i++)
            {
                var dir = Quaternion.Euler(0, i * 30f, 0) * Vector3.forward;
                total += Physics.Raycast(from, dir, out var hit, 15f, mask, QueryTriggerInteraction.Ignore) ? hit.distance : 15f;
            }
            return total / 12f;
        }

        private static bool Visible(Vector3 eye, Vector3 target, LootableContainer container)
        {
            var hits = Physics.RaycastAll(eye, (target - eye).normalized, Vector3.Distance(eye, target) - .3f, ~0, QueryTriggerInteraction.Ignore);
            return !hits.Any(hit => hit.collider != null && !hit.collider.transform.IsChildOf(container.transform) && hit.collider.GetComponentInParent<Player>() == null);
        }

        internal async void Request(GameWorld current, Player player, List<LootableContainer> due)
        {
            busy = true;
            try
            {
                string body = new JObject { ["Map"] = current.LocationId, ["Containers"] = new JArray(due.Select(c => c.Id)) }.ToString(Formatting.None);
                string response = await RequestHandler.PostJsonAsync("/survival/loot/restock", body);
                if (!ReferenceEquals(current, Singleton<GameWorld>.Instance) || player == null || !player.HealthController.IsAlive) return;
                var reply = JObject.Parse(response);
                if (!(bool)reply["Available"]) { LastResult = "refused: " + (string)reply["Reason"]; log.LogWarning("Loot restock refused: " + reply["Reason"]); return; }
                var loot = (JObject)reply["Loot"];
                int filled = 0, items = 0, returned = 0; trace.Clear();
                foreach (var container in due)
                {
                    var list = loot?[container.Id] as JArray;
                    if (list == null) { unknown.Add(container.Id); continue; }
                    returned += list.Count;
                    int added = Fill(container, list);
                    if (added > 0) Unsearch(player, container.ItemOwner.RootItem);
                    emptySince.Remove(container.Id);
                    if (added > 0) { filled++; items += added; baseline[container.Id] = added; Forget(current.LocationId, container.Id); }
                }
                Restocked += filled;
                LastResult = "filled " + filled + "/" + due.Count + " containers, " + items + " items (server rolled " + returned + ") [" + string.Join("; ", trace) + "]";
                log.LogInfo("Loot restock on " + current.LocationId + ": " + LastResult + ".");
            }
            catch (Exception error) { LastResult = "failed: " + error.Message; log.LogWarning("Loot restock failed: " + error.Message); }
            finally { busy = false; }
        }

        // Remember containers the player took something from (fewer items than when first seen, while standing at it).
        private void Track(GameWorld current, Player player)
        {
            var map = Load(player.ProfileId, current.LocationId);
            bool changed = false;
            foreach (var c in containers)
            {
                if (c == null || keyLoot.Contains(c.Id) || map.ContainsKey(c.Id) || !baseline.TryGetValue(c.Id, out int first) || first <= 0) continue;
                var root = c.ItemOwner?.RootItem;
                if (root == null) continue;
                int now = root.GetAllItems().Count() - 1;
                if (now == first) continue;
                // Only the player's own looting counts (bots and other effects move items too): the player must be
                // right there. Anything else just moves the baseline.
                if (now < first && Vector3.Distance(player.Position, c.transform.position) <= 8f) { map[c.Id] = DateTime.UtcNow; changed = true; }
                else baseline[c.Id] = now;
            }
            if (looseBaseline.Count > 0)
            {
                HashSet<string> carried = null;
                foreach (var entry in looseBaseline.ToList())
                {
                    var loot = entry.Value;
                    if (loot != null && loot.gameObject != null && loot.gameObject.activeInHierarchy) continue;
                    looseBaseline.Remove(entry.Key);
                    if (carried == null) carried = new HashSet<string>(player.InventoryController.Inventory.Equipment.GetAllItems().Select(i => i.Id.ToString()), StringComparer.Ordinal);
                    if (!carried.Contains(entry.Key)) continue; // taken by someone else or despawned
                    map[LooseKey(loosePosition[entry.Key])] = DateTime.UtcNow; changed = true;
                }
            }
            if (changed) Save();
        }

        private void ApplyReentry(GameWorld current, Player player)
        {
            var map = Load(player.ProfileId, current.LocationId);
            if (map.Count == 0) return;
            var wait = TimeSpan.FromMinutes(EmptyMinutes);
            var byId = containers.Where(c => c != null).GroupBy(c => c.Id).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
            int emptied = 0, expired = 0, missing = 0, loose = 0;
            foreach (var entry in map.ToList())
            {
                var age = DateTime.UtcNow - entry.Value;
                if (age >= wait || age < TimeSpan.Zero || keyLoot.Contains(entry.Key)) { map.Remove(entry.Key); expired++; continue; }
                // Loose loot spawns ~30 s after the containers: those spots are cleared later (ApplyLoose).
                if (TryParseLoose(entry.Key, out var spot)) { pendingLoose.Add(spot); loose++; continue; }
                if (!byId.TryGetValue(entry.Key, out var container)) { missing++; continue; }
                var root = container.ItemOwner.RootItem as CompoundItem;
                if (root == null) continue;
                foreach (var grid in root.Grids) foreach (var child in grid.Items.ToList()) grid.RemoveWithoutRestrictions(child);
                baseline[entry.Key] = 0;
                hadLoot.Add(entry.Key); // refills on the normal timer, counted from when it was looted
                emptySince[entry.Key] = Time.realtimeSinceStartup - (float)age.TotalSeconds;
                emptied++;
            }
            ReentryEmptied = emptied;
            Save();
            log.LogInfo("Loot anti-farming on " + current.LocationId + ": " + emptied + " recently looted container(s) kept empty, " + loose + " picked-up loose spot(s) to clear, " + expired + " record(s) expired" + (missing > 0 ? ", " + missing + " not found" : "") + ".");
        }

        private void Forget(string mapId, string containerId)
        {
            if (looted != null && looted.TryGetValue(mapId, out var map) && map.Remove(containerId)) Save();
        }

        private Dictionary<string, DateTime> Load(string profileId, string mapId)
        {
            if (looted == null || lootedProfile != profileId)
            {
                lootedProfile = profileId;
                lootedFile = Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "looted-" + profileId + ".json");
                looted = new Dictionary<string, Dictionary<string, DateTime>>(StringComparer.Ordinal);
                try
                {
                    if (File.Exists(lootedFile))
                        looted = JsonConvert.DeserializeObject<Dictionary<string, Dictionary<string, DateTime>>>(File.ReadAllText(lootedFile)) ?? looted;
                }
                catch (Exception error) { log.LogWarning("Loot anti-farming record unreadable, starting fresh: " + error.Message); }
            }
            if (!looted.TryGetValue(mapId, out var map)) looted[mapId] = map = new Dictionary<string, DateTime>(StringComparer.Ordinal);
            return map;
        }

        private void Save()
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(lootedFile));
                string temp = lootedFile + ".tmp";
                File.WriteAllText(temp, JsonConvert.SerializeObject(looted, Formatting.Indented));
                if (File.Exists(lootedFile)) File.Replace(temp, lootedFile, null); else File.Move(temp, lootedFile);
            }
            catch (Exception error) { log.LogWarning("Loot anti-farming record not saved: " + error.Message); }
        }

        // Search state: a container the player never searched keeps its refill hidden until the native search
        // reveals it (same as untouched loot). A container the player already searched does not re-search, so its
        // new items are marked known through the player's own search controller and show when reopened.
        private void Unsearch(Player player, Item root)
        {
            try
            {
                if (!(player.InventoryController?.SearchController is IPlayerSearchController controller) || !(root is SearchableItem searchable)) return;
                if (!controller.IsSearched(searchable)) return;
                foreach (var item in root.GetAllItems().Skip(1).ToList()) controller.SetItemAsKnown(item, true);
            }
            catch (Exception error) { log.LogWarning("Loot restock could not reveal refilled items: " + error.Message); }
        }

        // Rebuild the server roll natively under the existing (empty) container root; positions are the generator's own.
        private int Fill(LootableContainer container, JArray list)
        {
            var root = container.ItemOwner.RootItem;
            if (list.Count == 0 || root.GetAllItems().Skip(1).Any()) { trace.Add(container.Id + ": rolled " + list.Count + ", occupied " + (root.GetAllItems().Count() - 1)); return 0; }
            // The generator returns the container root (fresh id, no parent) plus its contents; older rolls may omit it.
            string serverRoot = null;
            var rootToken = list.OfType<JObject>().FirstOrDefault(token => token["parentId"] == null || token["parentId"].Type == JTokenType.Null);
            if (rootToken != null) { serverRoot = (string)rootToken["_id"]; rootToken.Remove(); }
            else foreach (var token in list.OfType<JObject>())
            {
                string parent = (string)token["parentId"];
                if (parent != null && !list.OfType<JObject>().Any(other => (string)other["_id"] == parent)) { serverRoot = parent; break; }
            }
            if (serverRoot == null) { trace.Add(container.Id + ": no root among " + list.Count + " e.g. " + list.First?.ToString(Formatting.None)); log.LogWarning("Loot restock: no top-level items in roll for " + container.Id + "."); return 0; }
            // Build every top-level item (with its children) detached, then place it in a free spot of the
            // container's own grids with Tarkov's grid API.
            var tops = new List<string>();
            foreach (var token in list.OfType<JObject>())
                if ((string)token["parentId"] == serverRoot) { tops.Add((string)token["_id"]); token.Remove("parentId"); token.Remove("slotId"); token.Remove("location"); }
            var flat = JsonConvert.DeserializeObject<FlatItem[]>(list.ToString(Formatting.None), EftJsonConverters.SerializerSettings);
            var restored = Singleton<ItemFactory>.Instance.FlatItemsToTree(flat, true);
            if (restored.DeserializationErrors?.Count > 0)
                log.LogWarning("Loot restock: Tarkov rejected " + restored.DeserializationErrors.Count + " item(s) in " + container.Id + ".");
            var grids = (root as CompoundItem)?.Grids ?? new Grid[0];
            int placed = 0, skipped = 0;
            foreach (string id in tops)
            {
                if (!restored.Items.TryGetValue(id, out var item) || item == null) { skipped++; continue; }
                bool ok = false;
                foreach (var grid in grids)
                {
                    var spot = grid.FindFreeSpace(item);
                    if (spot == null) continue;
                    if (grid.AddItemWithoutRestrictions(item, spot).Succeeded) { ok = true; break; }
                }
                if (ok) placed++; else skipped++;
            }
            trace.Add(container.Id + ": rolled " + list.Count + ", tops " + tops.Count + ", built " + restored.Items.Count + ", placed " + placed + ", grids " + grids.Length);
            if (skipped > 0) log.LogInfo("Loot restock: " + skipped + " rolled item(s) did not fit " + container.Id + ".");
            return root.GetAllItems().Count() - 1;
        }
    }
}
