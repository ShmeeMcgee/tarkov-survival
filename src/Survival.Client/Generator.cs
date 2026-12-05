using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BepInEx.Configuration;
using BepInEx.Logging;
using EFT;
using EFT.Communications;
using EFT.InventoryLogic;
using EFT.UI;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Generator and power (Dec 3, feature idea 4 - values need Shmees). The generator is a building-plugin deployable
    // (frame plus the game's own electric motor, fuel tank and car battery models); this half runs it. Look at it and
    // press the workbench key: a running generator switches off; a stopped one, if you carry a Metal fuel tank or
    // Expeditionary fuel tank, takes fuel (only what fits - the can keeps the rest) and starts, otherwise it just starts. A running generator burns fuel only while you are on
    // its map (nothing runs or is used while you are away), and powers everything within PowerRange metres: electric
    // lamps light up and the workbench's powered recipes (recipes-powered.json) can be made. The fuel and on/off state of
    // every generator are saved in generators.txt; generators-power.txt is the live list the building plugin reads for
    // its lamps and the key prompt. Fuel is credited only after the drained can is saved, so a crash can lose a pour but
    // never duplicate fuel.
    internal sealed class Generator
    {
        internal static Generator Current;   // QA
        internal static readonly string[] FuelTemplates = { "5d1b36a186f7742523398433", "5d1b371186f774253763a656" };   // Metal, Expeditionary fuel tank
        private readonly ConfigEntry<bool> enabled;
        private readonly ConfigEntry<float> hoursPerTank, maxHours, range;
        private readonly ConfigFile config;
        private readonly NativeCheckpointProbe checkpoint;
        private readonly ManualLogSource log;
        private ConfigEntry<KeyCode> key;

        internal sealed class Unit { internal string Id; internal Vector3 At; internal double Fuel; internal bool On; }
        private readonly Dictionary<string, (double Fuel, bool On)> saved = new Dictionary<string, (double, bool)>(StringComparer.Ordinal);
        private readonly List<Unit> units = new List<Unit>();
        private GameWorld world; private Player actor;
        private float nextReload, nextSave, nextPublish; private bool dirty, busy; private string published;
        internal IReadOnlyList<Unit> Units => units;   // QA
        internal string LastMessage;                   // QA
        internal int Pours, Toggles;                   // QA

        private static string SavedPath => Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "generators.txt");
        internal static string PowerPath => Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "generators-power.txt");

        internal Generator(ConfigFile config, NativeCheckpointProbe checkpoint, ManualLogSource log)
        {
            this.config = config; this.checkpoint = checkpoint; this.log = log;
            enabled = config.Bind("Generator", "Enabled", true,
                "Generators you build run on fuel cans (Metal fuel tank, Expeditionary fuel tank) and power electric lamps and the workbench's powered recipes nearby. Fuel only burns while you are on that map.");
            hoursPerTank = config.Bind("Generator", "HoursPerFullTank", 3f, "Hours of running time from a full Metal fuel tank (100 units); an Expeditionary tank (60 units) gives 60% of it. Real hours spent on the map (0.25-24).");
            maxHours = config.Bind("Generator", "MaxFuelHours", 6f, "Most fuel one generator holds, in running hours (0.5-48).");
            range = config.Bind("Generator", "PowerRange", 25f, "How far a running generator's power reaches, in metres (5-100).");
            Load();
            Current = this;
        }

        private float SecondsPerUnit => Mathf.Clamp(hoursPerTank.Value, .25f, 24f) * 3600f / 100f;
        private double MaxSeconds => Mathf.Clamp(maxHours.Value, .5f, 48f) * 3600d;
        internal float Range => Mathf.Clamp(range.Value, 5f, 100f);

        // True when a running generator on this map reaches the point (crafting asks this for powered recipes).
        internal static bool PoweredAt(Vector3 at) =>
            Current != null && Current.enabled.Value && Current.units.Any(u => u.On && u.Fuel > 0 && (u.At - at).sqrMagnitude <= Current.Range * Current.Range);

        internal void Tick(GameWorld current, Player player)
        {
            try
            {
                bool live = enabled.Value && current != null && player != null && player.IsYourPlayer && player.HealthController?.IsAlive == true &&
                    SurvivalProfile.Matches(player.ProfileId) && !string.IsNullOrEmpty(current.LocationId) && Rules.AllowsBuilding(current.LocationId);
                if (!live || current != world || player != actor)
                {
                    if (units.Count > 0) { Keep(); Save(); }
                    units.Clear(); world = live ? current : null; actor = live ? player : null; nextReload = 0;
                    Publish();
                    if (!live) return;
                }
                if (Time.realtimeSinceStartup >= nextReload) Reload();
                // Burn: a running generator uses one second of fuel per second you are on its map.
                float dt = Time.deltaTime;
                foreach (var unit in units)
                {
                    if (!unit.On) continue;
                    unit.Fuel = Math.Max(0d, unit.Fuel - dt); dirty = true;
                    if (unit.Fuel <= 0d)
                    {
                        unit.On = false; Keep(); Save();
                        Say("Your generator has run out of fuel. Bring a Metal or Expeditionary fuel tank.", true);
                    }
                }
                if (dirty && Time.realtimeSinceStartup >= nextSave) { Keep(); Save(); }
                if (Time.realtimeSinceStartup >= nextPublish) Publish();
                if (key == null) config.TryGetEntry("Controls", "InteractWithWorkbench", out key);
                if (!busy && key != null && Cursor.lockState == CursorLockMode.Locked && Input.GetKeyDown(key.Value)) Use();
            }
            catch (Exception error) { log.LogWarning("Generator: " + error.GetBaseException().Message); nextReload = Time.realtimeSinceStartup + 5f; }
        }

        // The generators built on this map (from the base markers), with their saved fuel.
        private void Reload()
        {
            nextReload = Time.realtimeSinceStartup + 4f;
            var store = new BaseMarkerStore(Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "base-markers"), actor.ProfileId);
            var built = store.LoadDeployables(world.LocationId).Where(b => b.Kind == "generator").ToList();
            Keep();
            var kept = units.ToDictionary(u => u.Id, StringComparer.Ordinal);
            units.Clear();
            foreach (var b in built)
            {
                if (!kept.TryGetValue(b.Id, out var unit))
                {
                    saved.TryGetValue(b.Id, out var state);
                    unit = new Unit { Id = b.Id, Fuel = state.Fuel, On = state.On && state.Fuel > 0 };
                }
                unit.At = new Vector3(b.Position.X, b.Position.Y, b.Position.Z);
                units.Add(unit);
            }
            // A generator picked up with Demolish loses its fuel.
            foreach (var gone in kept.Keys.Where(id => !units.Any(u => u.Id == id)).ToList()) { saved.Remove(gone); dirty = true; }
        }

        private void Use()
        {
            var camera = RaidAim.CameraFor(actor);
            if (camera == null || !RaidAim.TryHit(RaidAim.CenterRay(camera), actor, 3f, out var hit)) return;
            Transform root = null;
            for (var node = hit.collider.transform; node != null; node = node.parent) if (node.name == "Survival deployable generator") { root = node; break; }
            if (root == null) return;
            var unit = units.OrderBy(u => (u.At - hit.point).sqrMagnitude).FirstOrDefault();
            if (unit == null || (unit.At - hit.point).sqrMagnitude > 4f) return;
            // Running: the key switches it off (you refuel a stopped generator). Stopped: carrying fuel and with room for at
            // least one unit, it pours and starts; otherwise it starts on what is in it.
            var can = unit.On && unit.Fuel > 0d ? null : Cans(actor).FirstOrDefault();
            if (can != null && MaxSeconds - unit.Fuel >= SecondsPerUnit) { _ = Pour(unit, can); return; }
            if (unit.Fuel <= 0d) { Say("The generator has no fuel. Bring a Metal or Expeditionary fuel tank (it keeps what does not fit).", false); return; }
            unit.On = !unit.On; Toggles++; Keep(); Save(); Publish();
            SurvivalFeedback.Sound(unit.On ? EUISoundType.MenuCheckBox : EUISoundType.MenuDropdown);
            Say(unit.On ? "Generator running. Fuel: " + Hours(unit.Fuel) + "." : "Generator off. Fuel left: " + Hours(unit.Fuel) + ".", false);
        }

        // Fuel cans you carry with something in them: known, in a bag, rig or pocket, not part of the gun in your hands.
        internal static IEnumerable<Item> Cans(Player actor)
        {
            var controller = actor.InventoryController;
            foreach (var item in controller.Inventory.Equipment.GetAllItems())
            {
                if (item == null || !FuelTemplates.Contains(item.TemplateId.ToString())) continue;
                if (!(item.CurrentAddress?.Container is Grid) || !ReferenceEquals(item.Owner, controller)) continue;
                if (controller.SearchController.GetObserverItemState(item, item.CurrentAddress) != EObserverItemState.Known) continue;
                var fuel = (item as BarterItem)?.ResourceHolderComponent;
                if (fuel != null && fuel.Value >= 1f) yield return item;
            }
        }

        internal async Task<bool> Pour(Unit unit, Item can)
        {
            if (busy) return false;
            busy = true; var owner = actor; var place = world;
            var fuel = (can as BarterItem)?.ResourceHolderComponent;
            float before = fuel?.Value ?? 0f;
            try
            {
                if (fuel == null || !checkpoint.TryCaptureImportantChange(world, owner)) { Say("Save unavailable. Try again in a moment.", false); return false; }
                double room = MaxSeconds - unit.Fuel;
                float take = Mathf.Min(before, Mathf.Floor((float)(room / SecondsPerUnit)));
                if (take < 1f) { Say("The generator is full (" + Hours(unit.Fuel) + ").", false); return false; }
                fuel.Value = before - take;
                Say("Pouring fuel...", false);
                // Credit the fuel only once the drained can is saved: a crash before that brings the can back full instead.
                float until = Time.realtimeSinceStartup + 20f; bool savedCan = false;
                while (!(savedCan = checkpoint.TryCaptureImportantChange(place, owner)) && Time.realtimeSinceStartup < until) await Task.Delay(500);
                if (!savedCan || world != place || actor != owner || !units.Contains(unit))
                {
                    fuel.Value = before;
                    Say("The fuel could not be saved - nothing was used.", false);
                    return false;
                }
                unit.Fuel = Math.Min(MaxSeconds, unit.Fuel + take * SecondsPerUnit); unit.On = true; Pours++;
                Keep(); Save(); Publish();
                SurvivalFeedback.Sound(EUISoundType.MenuStock);
                Say("Poured " + Mathf.RoundToInt(take) + " fuel (" + Mathf.RoundToInt(fuel.Value) + " left in the can). Generator running: " + Hours(unit.Fuel) + ".", false);
                return true;
            }
            catch (Exception error)
            {
                try { if (fuel != null) fuel.Value = before; } catch (Exception) { }
                log.LogWarning("Generator pour failed: " + error.GetBaseException().Message);
                Say("The fuel could not be poured. Nothing was used.", false);
                return false;
            }
            finally { busy = false; }
        }

        internal static string Hours(double seconds)
        {
            int minutes = (int)Math.Ceiling(seconds / 60d);
            return minutes >= 60 ? minutes / 60 + " h " + (minutes % 60).ToString("00") + " min" : minutes + " min";
        }

        private void Say(string text, bool warning)
        {
            LastMessage = text; log.LogInfo("Generator: " + text);
            try
            {
                if (warning) NotificationManager.DisplayWarningNotification(text, ENotificationDurationType.Long);
                else NotificationManager.DisplayMessageNotification(text, ENotificationDurationType.Default, ENotificationIconType.Default, null);
            }
            catch (Exception) { }
        }

        private void Keep() { foreach (var u in units) saved[u.Id] = (u.Fuel, u.On); }

        private void Load()
        {
            try
            {
                if (!File.Exists(SavedPath)) return;
                foreach (var line in File.ReadAllLines(SavedPath))
                {
                    var f = line.Split('|');
                    if (f.Length >= 3 && double.TryParse(f[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double fuel))
                        saved[f[0]] = (Math.Max(0d, fuel), f[2] == "1");
                }
            }
            catch (Exception error) { log.LogWarning("Generator: generators.txt could not be read: " + error.Message); }
        }

        private void Save()
        {
            nextSave = Time.realtimeSinceStartup + 30f; dirty = false;
            Write(SavedPath, saved.Select(p => p.Key + "|" + p.Value.Fuel.ToString("F0", CultureInfo.InvariantCulture) + "|" + (p.Value.On ? "1" : "0")));
        }

        // The live list for the building plugin: map|x|y|z|range|running|fuel seconds|max seconds|seconds per fuel unit - only while you are on the map.
        private void Publish()
        {
            nextPublish = Time.realtimeSinceStartup + 2f;
            string map = world?.LocationId ?? "";
            var lines = units.Select(u => string.Join("|", map, F(u.At.x), F(u.At.y), F(u.At.z), F(Range), u.On && u.Fuel > 0 ? "1" : "0", u.Fuel.ToString("F0", CultureInfo.InvariantCulture), MaxSeconds.ToString("F0", CultureInfo.InvariantCulture), F(SecondsPerUnit))).ToList();
            // Fuel seconds change every tick: only rewrite when something a lamp or prompt shows has changed (minutes).
            string key = string.Join("\n", units.Select(u => map + u.Id + (u.On && u.Fuel > 0) + (int)(u.Fuel / 60d)));
            if (key == published) return;
            published = key;
            Write(PowerPath, lines);
        }

        private static string F(float v) => v.ToString("F2", CultureInfo.InvariantCulture);

        private void Write(string path, IEnumerable<string> lines)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temp = path + ".tmp";
                File.WriteAllLines(temp, lines);
                if (File.Exists(path)) File.Delete(path);
                File.Move(temp, path);
            }
            catch (Exception error) { log.LogWarning("Generator: " + Path.GetFileName(path) + " could not be written: " + error.Message); }
        }
    }
}
