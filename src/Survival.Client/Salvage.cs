using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BepInEx.Configuration;
using BepInEx.Logging;
using Comfort.Common;
using EFT;
using EFT.InventoryLogic;
using HarmonyLib;
using Newtonsoft.Json;
using UnityEngine;

namespace TarkovSurvival.Client
{
    // Salvage (Dec 3, economy overhaul slice A - values need Shmees). Car wrecks, trucks and junk piles on every map can
    // be worked with the melee weapon like trees: HitsPerHarvest swings give PartsPerHarvest random barter parts (bolts,
    // nuts, screws, metal parts, wires, tape ...) straight into your bags, then that wreck is picked clean for
    // RegrowMinutes. What counts as a wreck and what it gives is in BepInEx/config/TarkovSurvival/salvage.json (the
    // game's own scene object names and item ids - no new models). Parts arrive through the crafting pipeline, so they
    // are saved with the same checkpoint and a full bag loses nothing: the wreck keeps its last swing until there is room.
    internal sealed class Salvage
    {
        internal static Salvage Current;   // QA
        internal sealed class Loot { public string Template { get; set; } public float Weight { get; set; } = 1f; public string Note { get; set; } }
        internal sealed class Kind
        {
            public string Name { get; set; } public int Parts { get; set; } public float Area { get; set; } public int RegrowMinutes { get; set; } public List<string> Words { get; set; } = new List<string>(); public List<Loot> Loot { get; set; } = new List<Loot>();
        }
        internal sealed class Table { public List<string> Never { get; set; } = new List<string>(); public List<Kind> Kinds { get; set; } = new List<Kind>(); }

        private const string Defaults = @"{
  ""Never"": [""item"", ""weapon"", ""toy"", ""poster"", ""sign"", ""wheel"", ""tire"", ""tyre"", ""concrete"", ""rubble"", ""wood"", ""bag"", ""lock"", ""carcass"", ""table"", ""building"", ""room"", ""wall"", ""floor"", ""plastic"", ""beer"", ""fire"", ""hoop"", ""wooden"", ""mod"", ""scontainer"", ""blue"", ""gun"", ""rifle""],
  ""Kinds"": [
    {
      ""Name"": ""wreck"",
      ""Parts"": 2,
      ""Words"": [""car"", ""cars"", ""auto"", ""vaz"", ""volga"", ""niva"", ""lada"", ""uaz"", ""truck"", ""trucks"", ""bus"", ""van"", ""kamaz"", ""zil"", ""gaz"", ""ural"", ""tractor"", ""trailer"", ""vehicle"", ""wreck"", ""jeep"", ""sedan"", ""minibus"", ""forklift"", ""loader""],
      ""Loot"": [
        { ""Template"": ""57347c5b245977448d35f6e1"", ""Weight"": 16, ""Note"": ""Bolts"" },
        { ""Template"": ""57347c77245977448d35f6e2"", ""Weight"": 16, ""Note"": ""Screw nuts"" },
        { ""Template"": ""59e35ef086f7741777737012"", ""Weight"": 14, ""Note"": ""Pack of screws"" },
        { ""Template"": ""61bf7b6302b3924be92fa8c3"", ""Weight"": 12, ""Note"": ""Metal spare parts"" },
        { ""Template"": ""5c06779c86f77426e00dd782"", ""Weight"": 10, ""Note"": ""Bundle of wires"" },
        { ""Template"": ""5734795124597738002c6176"", ""Weight"": 8, ""Note"": ""Insulating tape"" },
        { ""Template"": ""59e35cbb86f7741778269d83"", ""Weight"": 5, ""Note"": ""Corrugated hose"" },
        { ""Template"": ""590a3c0a86f774385a33c450"", ""Weight"": 4, ""Note"": ""Spark plug"" },
        { ""Template"": ""5d1b392c86f77425243e98fe"", ""Weight"": 3, ""Note"": ""Light bulb"" },
        { ""Template"": ""5733279d245977289b77ec24"", ""Weight"": 1, ""Note"": ""Car battery"" }
      ]
    },
    {
      ""Name"": ""junk pile"",
      ""Parts"": 1,
      ""Area"": 10,
      ""Words"": [""junk"", ""trash"", ""garbage"", ""scrap"", ""dumpster"", ""rubbish"", ""musor"", ""metalscrap""],
      ""Loot"": [
        { ""Template"": ""59e35ef086f7741777737012"", ""Weight"": 14, ""Note"": ""Pack of screws"" },
        { ""Template"": ""590c31c586f774245e3141b2"", ""Weight"": 14, ""Note"": ""Pack of nails"" },
        { ""Template"": ""57347c1124597737fb1379e3"", ""Weight"": 12, ""Note"": ""Duct tape"" },
        { ""Template"": ""5734795124597738002c6176"", ""Weight"": 10, ""Note"": ""Insulating tape"" },
        { ""Template"": ""57347c5b245977448d35f6e1"", ""Weight"": 8, ""Note"": ""Bolts"" },
        { ""Template"": ""57347c77245977448d35f6e2"", ""Weight"": 8, ""Note"": ""Screw nuts"" },
        { ""Template"": ""5c06779c86f77426e00dd782"", ""Weight"": 6, ""Note"": ""Bundle of wires"" },
        { ""Template"": ""61bf7b6302b3924be92fa8c3"", ""Weight"": 5, ""Note"": ""Metal spare parts"" }
      ]
    },
    {
      ""Name"": ""electronics"",
      ""Parts"": 1,
      ""Area"": 5,
      ""Words"": [""pc"", ""tv"", ""electronic"", ""electrobox"", ""transformer"", ""server"", ""monitor"", ""computer"", ""printer""],
      ""Loot"": [
        { ""Template"": ""5c06779c86f77426e00dd782"", ""Weight"": 16, ""Note"": ""Bundle of wires"" },
        { ""Template"": ""5c06782b86f77426df5407d2"", ""Weight"": 16, ""Note"": ""Capacitors"" },
        { ""Template"": ""57347cd0245977445a2d6ff1"", ""Weight"": 12, ""Note"": ""T-Shaped plug"" },
        { ""Template"": ""5734779624597737e04bf329"", ""Weight"": 10, ""Note"": ""CPU fan"" },
        { ""Template"": ""57347c2e24597744902c94a1"", ""Weight"": 8, ""Note"": ""Power supply unit"" },
        { ""Template"": ""590a3b0486f7743954552bdb"", ""Weight"": 6, ""Note"": ""Printed circuit board"" },
        { ""Template"": ""59e36c6f86f774176c10a2a7"", ""Weight"": 5, ""Note"": ""Power cord"" },
        { ""Template"": ""5d1b309586f77425227d1676"", ""Weight"": 3, ""Note"": ""Broken LCD"" },
        { ""Template"": ""6389c70ca33d8c4cdf4932c6"", ""Weight"": 2, ""Note"": ""Electronic components"" }
      ]
    },
    {
      ""Name"": ""fuel barrel"",
      ""Parts"": 1,
      ""Area"": 12,
      ""RegrowMinutes"": 240,
      ""Words"": [""barrel"", ""barrels"", ""cistern"", ""tanker"", ""fueltank""],
      ""Loot"": [
        { ""Template"": ""59e35cbb86f7741778269d83"", ""Weight"": 30, ""Note"": ""Corrugated hose"" },
        { ""Template"": ""5d1b39a386f774252339976f"", ""Weight"": 14, ""Note"": ""Silicone tube"" },
        { ""Template"": ""59fafb5d86f774067a6f2084"", ""Weight"": 10, ""Note"": ""Propane tank (5L)"" },
        { ""Template"": ""5b43575a86f77424f443fe62"", ""Weight"": 4, ""Note"": ""Fuel conditioner"" },
        { ""Template"": ""5d1b371186f774253763a656"", ""Weight"": 4, ""Note"": ""Expeditionary fuel tank"" },
        { ""Template"": ""5d1b36a186f7742523398433"", ""Weight"": 2, ""Note"": ""Metal fuel tank"" }
      ]
    }
  ]
}";

        private readonly ConfigEntry<bool> enabled, tips;
        private readonly ConfigEntry<int> hits, parts, regrow;
        private readonly NativeCheckpointProbe checkpoint;
        private readonly ManualLogSource log;
        private readonly Dictionary<string, long> readyAt = new Dictionary<string, long>(StringComparer.Ordinal);   // profile|map|id -> unix seconds
        private readonly Dictionary<string, int> struck = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly System.Random random = new System.Random();
        private Table table; private DateTime tableStamp; private bool busy;
        internal string LastMessage, LastTarget; internal int Harvests, Strikes;   // QA

        private static string TablePath => Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "salvage.json");
        private static string SavedPath => Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "salvage.txt");

        internal Salvage(ConfigFile config, NativeCheckpointProbe checkpoint, ManualLogSource log, Harmony harmony)
        {
            this.checkpoint = checkpoint; this.log = log;
            enabled = config.Bind("Salvage", "Enabled", true,
                "Hit car wrecks, trucks and junk piles with your melee weapon to salvage barter parts (bolts, nuts, screws, metal parts, wires, tape). What counts and what it gives is in BepInEx/config/TarkovSurvival/salvage.json.");
            tips = config.Bind("Salvage", "Tips", true, "The first time you walk up to each kind of salvage in a session, a short tip says how to salvage it.");
            hits = config.Bind("Salvage", "HitsPerHarvest", 6, "Melee hits to salvage one wreck or junk pile (1-30).");
            parts = config.Bind("Salvage", "PartsPerHarvest", 2, "How many parts one salvage gives when salvage.json does not say (its Parts value per kind; 1-6).");
            regrow = config.Bind("Salvage", "RegrowMinutes", 90, "Real minutes before a picked-clean spot can be salvaged again, when salvage.json does not say (its RegrowMinutes per kind; 1-1440).");
            try
            {
                var target = AccessTools.DeclaredMethod(typeof(Player.BaseKnifeController), nameof(Player.BaseKnifeController.ProcessOverlap),
                    new[] { typeof(Player.KnifeRaycastHit) });
                if (target == null) throw new MissingMethodException("BaseKnifeController.ProcessOverlap");
                harmony.Patch(target, postfix: new HarmonyMethod(typeof(Salvage), nameof(AfterKnifeContact)));
            }
            catch (Exception error) { log.LogWarning("Salvage: the melee hook could not be attached; salvaging is off. " + error.Message); }
            Load();
            Current = this;
        }

        private static void AfterKnifeContact(Player.BaseKnifeController __instance, Player.KnifeRaycastHit __0)
        {
            try
            {
                var player = __instance._player;
                if (Current == null || player == null || !player.IsYourPlayer || !(__instance._item is Knife) || __0.collider == null ||
                    !ReferenceEquals(player.HandsController, __instance)) return;
                var point = __0.point;
                if (point.sqrMagnitude < .1f) point = __0.collider.transform.position;
                Current.Strike(player, __0.collider, point);
            }
            catch (Exception error) { Current?.log.LogWarning("Salvage: " + error.GetBaseException().Message); }
        }

        // A one-time tip per kind and game session: walk up to something salvageable and you are told how.
        private readonly HashSet<string> tipped = new HashSet<string>(StringComparer.Ordinal);
        private float nextLook;
        internal int Tips;   // QA
        internal void Tick(GameWorld world, Player player)
        {
            if (!enabled.Value || !tips.Value || Time.realtimeSinceStartup < nextLook) return;
            nextLook = Time.realtimeSinceStartup + .6f;
            try
            {
                if (world == null || player == null || !player.IsYourPlayer || player.HealthController?.IsAlive != true || !SurvivalProfile.Matches(player.ProfileId)) return;
                var camera = RaidAim.CameraFor(player);
                if (camera == null || !RaidAim.TryHit(RaidAim.CenterRay(camera), player, 3f, out var hit)) return;
                var target = Find(hit.collider, hit.point);
                if (target == null || !tipped.Add(target.Value.Kind.Name)) return;
                string key = player.ProfileId + "|" + world.LocationId + "|" + target.Value.Id;
                if (readyAt.TryGetValue(key, out long ready) && ready > DateTimeOffset.UtcNow.ToUnixTimeSeconds()) { tipped.Remove(target.Value.Kind.Name); return; }
                Tips++;
                Say("Salvage: hit this " + target.Value.Kind.Name + " with your melee weapon (" + Mathf.Clamp(hits.Value, 1, 30) + " hits) for parts.");
            }
            catch (Exception error) { log.LogWarning("Salvage tip: " + error.GetBaseException().Message); nextLook = Time.realtimeSinceStartup + 10f; }
        }

        private Table Rules()
        {
            try
            {
                if (!File.Exists(TablePath)) { Directory.CreateDirectory(Path.GetDirectoryName(TablePath)); File.WriteAllText(TablePath, Defaults); }
                var stamp = File.GetLastWriteTimeUtc(TablePath);
                if (table != null && stamp == tableStamp) return table;
                var read = JsonConvert.DeserializeObject<Table>(File.ReadAllText(TablePath));
                if (read?.Kinds == null || read.Kinds.Count == 0) throw new InvalidDataException("no kinds");
                table = read; tableStamp = stamp;
            }
            catch (Exception error)
            {
                if (table == null) { log.LogWarning("Salvage: salvage.json could not be read (" + error.Message + "); the built-in list is used."); table = JsonConvert.DeserializeObject<Table>(Defaults); }
            }
            return table;
        }

        private static IEnumerable<string> Tokens(string name)
        {
            var token = new System.Text.StringBuilder();
            foreach (char c in name)
            {
                if (char.IsLetter(c)) { token.Append(char.ToLowerInvariant(c)); continue; }
                if (token.Length > 0) { yield return token.ToString(); token.Clear(); }
            }
            if (token.Length > 0) yield return token.ToString();
        }

        // The wreck or junk pile this collider belongs to: the highest named ancestor (within 8 levels and 12 m) whose
        // name has one of the kind's words as a whole word. Movable objects and anything you built never count.
        internal (Kind Kind, string Id, string Name)? Find(Collider collider, Vector3 contact)
        {
            if (collider == null || collider.attachedRigidbody != null || collider.GetType().Name == "TerrainCollider") return null;
            var rules = Rules();
            Kind found = null; Transform at = null; int depth = 0;
            for (var node = collider.transform; node != null && depth < 8; node = node.parent, depth++)
            {
                var tokens = Tokens(node.name).ToList();
                // Anything you built (and the trader camps) is never salvage, whatever its parts are called.
                if (node.name.StartsWith("Survival", StringComparison.Ordinal) || node.name.StartsWith("Tarkov Survival", StringComparison.Ordinal) ||
                    node.name.StartsWith("Wooden ", StringComparison.Ordinal) || node.name.IndexOf("camp", StringComparison.OrdinalIgnoreCase) >= 0) return null;
                if (tokens.Any(t => rules.Never.Contains(t))) continue;   // a part that is not salvage itself (a loose tyre, a wheel of a truck)
                if ((node.position - contact).sqrMagnitude > 144f) continue;
                var kind = rules.Kinds.FirstOrDefault(k => k.Words.Any(w => tokens.Contains(w)));
                if (kind != null) { found = kind; at = node; }
            }
            if (found == null || found.Loot == null || found.Loot.Count == 0) return null;
            var p = at.position;
            // Area (metres) groups neighbours into one spot: a heap of garbage bags is one junk pile, a desk of PCs one find.
            float grid = found.Area > .5f ? found.Area : .5f;
            string id = string.Format(CultureInfo.InvariantCulture, "{0}:{1}:{2}:{3}", found.Name, Mathf.RoundToInt(p.x / grid), Mathf.RoundToInt(p.y / Mathf.Max(grid, 3f)), Mathf.RoundToInt(p.z / grid));
            return (found, id, at.name);
        }

        private void Strike(Player player, Collider collider, Vector3 contact)
        {
            if (!enabled.Value || busy || !Singleton<GameWorld>.Instantiated) return;
            var world = Singleton<GameWorld>.Instance;
            if (world?.MainPlayer != player || player.HealthController?.IsAlive != true || player.Side == EPlayerSide.Savage ||
                !SurvivalProfile.Matches(player.ProfileId) || string.IsNullOrEmpty(world.LocationId)) return;
            var target = Find(collider, contact);
            if (target == null) return;
            Strikes++; LastTarget = target.Value.Name;
            string key = player.ProfileId + "|" + world.LocationId + "|" + target.Value.Id;
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            SurvivalFeedback.WorldSound((Strikes & 1) == 0 ? "hammer_hit_wall1" : "hammer_hit_wall2", contact, .7f);
            if (readyAt.TryGetValue(key, out long ready) && ready > now)
            {
                Say("Picked clean - nothing left to salvage here for now. Try another one.");
                return;
            }
            int need = Mathf.Clamp(hits.Value, 1, 30);
            struck.TryGetValue(key, out int done); done++;
            if (done < need) { struck[key] = done; Say("Salvaging " + done + "/" + need); return; }
            struck[key] = need - 1;   // kept one swing short until the parts are really in the bags
            Say("Salvaging " + need + "/" + need + " - prying the parts loose...");
            _ = Give(world, player, key, target.Value.Kind);
        }

        private async Task Give(GameWorld world, Player player, string key, Kind kind)
        {
            busy = true;
            try
            {
                int count = Mathf.Clamp(kind.Parts > 0 ? kind.Parts : parts.Value, 1, 6);
                var got = new List<string>();
                for (int i = 0; i < count; i++)
                {
                    var pick = Roll(kind);
                    if (pick == null) break;
                    var recipe = new NativeCrafting.Recipe { Name = "Salvage", Product = pick.Template, Count = 1 };
                    var result = await NativeCrafting.Craft(world, player, checkpoint, recipe, () => true, log);
                    if (!result.ok)
                    {
                        if (got.Count == 0)
                        {
                            Say(result.message.StartsWith("Not enough free space", StringComparison.Ordinal)
                                ? "Not enough free space in your bags for what you salvaged. Make room and hit it once more."
                                : "Could not salvage just now: " + result.message + " Hit it once more.");
                            return;
                        }
                        break;   // some parts arrived: the wreck is used up, the rest is lost to a full bag
                    }
                    got.Add(NativeCrafting.ItemName(pick.Template));
                }
                if (got.Count == 0) return;
                struck.Remove(key);
                readyAt[key] = DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Mathf.Clamp(kind.RegrowMinutes > 0 ? kind.RegrowMinutes : regrow.Value, 1, 10080) * 60L;
                Save(); Harvests++;
                Say("Gathered " + string.Join(" and ", got) + " from the " + kind.Name + ".");
                log.LogInfo("Salvaged " + string.Join(", ", got) + " on " + world.LocationId + " (" + key.Substring(key.LastIndexOf('|') + 1) + ").");
            }
            catch (Exception error) { log.LogWarning("Salvage: " + error.GetBaseException().Message); }
            finally { busy = false; }
        }

        private Loot Roll(Kind kind)
        {
            var usable = kind.Loot.Where(l => l != null && !string.IsNullOrEmpty(l.Template) && l.Weight > 0f).ToList();
            float total = usable.Sum(l => l.Weight);
            if (total <= 0f) return null;
            double roll = random.NextDouble() * total;
            foreach (var loot in usable) { roll -= loot.Weight; if (roll <= 0d) return loot; }
            return usable[usable.Count - 1];
        }

        private void Say(string text)
        {
            LastMessage = text;
            SurvivalFeedback.Report(text);
        }

        private void Load()
        {
            try
            {
                if (!File.Exists(SavedPath)) return;
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                foreach (var line in File.ReadAllLines(SavedPath))
                {
                    int cut = line.LastIndexOf('=');
                    if (cut > 0 && long.TryParse(line.Substring(cut + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out long ready) && ready > now)
                        readyAt[line.Substring(0, cut)] = ready;
                }
            }
            catch (Exception error) { log.LogWarning("Salvage: salvage.txt could not be read: " + error.Message); }
        }

        private void Save()
        {
            try
            {
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                foreach (var old in readyAt.Where(p => p.Value <= now).Select(p => p.Key).ToList()) readyAt.Remove(old);
                string temp = SavedPath + ".tmp";
                File.WriteAllLines(temp, readyAt.Select(p => p.Key + "=" + p.Value.ToString(CultureInfo.InvariantCulture)));
                if (File.Exists(SavedPath)) File.Replace(temp, SavedPath, null); else File.Move(temp, SavedPath);
            }
            catch (Exception error) { log.LogWarning("Salvage: salvage.txt could not be saved: " + error.Message); }
        }
    }
}
