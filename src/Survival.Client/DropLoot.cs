using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using BepInEx.Logging;
using Comfort.Common;
using Diz.Jobs;
using EFT;
using EFT.Interactive;
using EFT.InventoryLogic;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TarkovSurvival.Client
{
    // Supply drop loot (Dec 3, Shmees: "make supply drops fit the economy ... a cool way to actually get good guns and
    // armor"). Camps sell nothing above class-2 armour and simple guns (PM, PP-19, SKS, VPO-136, Saiga-9, M870, Glock),
    // so crates are where real kit comes from. Each crate rolls one tier (weights in the world settings: Standard /
    // Rare / Top) and then, per tier, a weapon (complete, with matching ammo boxes), maybe armour, maybe a helmet, and a
    // few medical/utility extras - all by chance, never guaranteed. Guns and armour arrive as the game's default
    // presets (plates in, parts on), ammo boxes full. The whole table lives in BepInEx/config/TarkovSurvival/
    // drop-loot.json, written once with these defaults and editable after (needs Shmees).
#pragma warning disable 0649
    internal static class DropLoot
    {
        internal sealed class Pick { public string Template; public string Note; public int Weight = 1; public List<string> Ammo; }
        internal sealed class Tier
        {
            public string Name;
            public double WeaponChance; public int AmmoBoxes = 2; public List<Pick> Weapons = new List<Pick>();
            public double ArmorChance; public List<Pick> Armor = new List<Pick>();
            public double HelmetChance; public List<Pick> Helmets = new List<Pick>();
            public int ExtraRolls; public List<Pick> Extras = new List<Pick>();
        }
        internal sealed class Table { public string Comment; public List<Tier> Tiers = new List<Tier>(); }

        private static Pick P(string template, string note, int weight = 1, params string[] ammo) =>
            new Pick { Template = template, Note = note, Weight = weight, Ammo = ammo.Length > 0 ? ammo.ToList() : null };

        // Ammo boxes (full packs, game IDs).
        private const string Box545PP = "57372d1b2459776862260581", Box5457N40 = "64898602f09d032aa9399d56";
        private const string Box762PS = "5649ed104bdc2d3d1c8b458b", Box762BP = "64acea16c4eda9354b0226b0";
        private const string Box9Pst = "657025a81419851aef03e724", Box9AP = "65702591c5d7d4cb4d07857c";
        private const string Box556M855 = "5447ac644bdc2d6c208b4567", Box556A1 = "657024e3c5d7d4cb4d07856a";
        private const string Box308M80 = "65702558cfc010a0f5006a25", Box308M61 = "6570254fcfc010a0f5006a22";
        private const string Box54PS = "6570257cc5d7d4cb4d078579", Box54BS = "648984b8d5b4df6140000a1a";

        internal static Table Defaults() => new Table
        {
            Comment = "Supply drop loot. Tier weights are in the world settings (SupplyDrop/StandardWeight, RareWeight, TopWeight). Chances are 0-1. Weight = how often a pick comes up within its list. Ammo = ammo boxes that may come with that gun (AmmoBoxes of them). Templates are game item IDs.",
            Tiers =
            {
                new Tier
                {
                    Name = "Standard", WeaponChance = .75, AmmoBoxes = 2,
                    Weapons = { P("57dc2fa62459775949412633", "AKS-74U", 3, Box545PP), P("5644bd2b4bdc2d3b4c8b4572", "AK-74N", 3, Box545PP),
                                P("59d6088586f774275f37482f", "AKM", 2, Box762PS), P("5926bb2186f7744b1c6c6e60", "MP5", 3, Box9Pst) },
                    ArmorChance = .5, Armor = { P("5c0e655586f774045612eeb2", "Trooper", 3), P("544a5caa4bdc2d1a388b4568", "AVS rig", 2), P("5c0e746986f7741453628fe5", "TV-110 rig", 2) },
                    HelmetChance = .35, Helmets = { P("5645bc214bdc2d363b8b4571", "Kiver-M", 2), P("5aa7e454e5b5b0214e506fa2", "ZSh-1-2M", 1) },
                    ExtraRolls = 3, Extras = { P("544fb45d4bdc2dee738b4568", "Salewa", 3), P("590c678286f77426c9660122", "IFAK", 3), P("60098af40accd37ef2175f27", "CAT", 3),
                                               P("544fb3364bdc2d34748b456a", "Splint", 2), P("5710c24ad2720bc3458b45a3", "F-1", 2), P("590c5f0d86f77413997acfab", "MRE", 2) }
                },
                new Tier
                {
                    Name = "Rare", WeaponChance = 1, AmmoBoxes = 3,
                    Weapons = { P("5ac4cd105acfc40016339859", "AK-74M", 3, Box545PP, Box5457N40), P("5447a9cd4bdc2dbd208b4567", "M4A1", 3, Box556M855, Box556A1),
                                P("5bb2475ed4351e00853264e3", "HK 416A5", 2, Box556M855, Box556A1), P("5ac66d725acfc43b321d4b60", "AK-104", 2, Box762PS, Box762BP),
                                P("606587252535c57a13424cfd", "Mk47", 1, Box762PS, Box762BP) },
                    ArmorChance = .7, Armor = { P("5f5f41476bdad616ad46d631", "Korund-VM", 2), P("5e4abb5086f77406975c9342", "Slick", 1), P("5c0e655586f774045612eeb2", "Trooper", 2) },
                    HelmetChance = .5, Helmets = { P("5a154d5cfcdbcb001a3b00da", "Fast MT", 2), P("5aa7e454e5b5b0214e506fa2", "ZSh-1-2M", 2) },
                    ExtraRolls = 3, Extras = { P("590c657e86f77412b013051d", "Grizzly", 2), P("544fb3f34bdc2d03748b456a", "Morphine", 2), P("5d02778e86f774203e7dedbe", "CMS", 2),
                                               P("590c678286f77426c9660122", "IFAK", 3), P("58d3db5386f77426186285a0", "M67", 2) }
                },
                new Tier
                {
                    Name = "Top", WeaponChance = 1, AmmoBoxes = 3,
                    Weapons = { P("5dcbd56fdbd3d91b3e5468d5", "MDR 7.62", 2, Box308M80, Box308M61), P("5a367e5dc4a282000e49738f", "RSASS", 2, Box308M80, Box308M61),
                                P("5c46fbd72e2216398b5a8c9c", "SVDS", 2, Box54PS, Box54BS), P("5c488a752e221602b412af63", "MDR 5.56", 2, Box556A1) },
                    ArmorChance = 1, Armor = { P("5fd4c474dd870108a754b241", "Hexgrid", 1), P("5e4abb5086f77406975c9342", "Slick", 2), P("5f5f41476bdad616ad46d631", "Korund-VM", 2) },
                    HelmetChance = .7, Helmets = { P("5aa7e276e5b5b000171d0647", "Altyn", 1), P("5a154d5cfcdbcb001a3b00da", "Fast MT", 2) },
                    ExtraRolls = 3, Extras = { P("5d02797c86f774203f38e30a", "Surv12", 1), P("5c0e530286f7747fa1419862", "Propital", 2), P("590c657e86f77412b013051d", "Grizzly", 2),
                                               P("5af0548586f7743a532b7e99", "Ibuprofen", 1), P("58d3db5386f77426186285a0", "M67", 2) }
                }
            }
        };

        private static string LootPath => Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "drop-loot.json");
        internal static Table Load(ManualLogSource log)
        {
            try
            {
                if (!File.Exists(LootPath))
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(LootPath));
                    File.WriteAllText(LootPath, JsonConvert.SerializeObject(Defaults(), Formatting.Indented, new JsonSerializerSettings { NullValueHandling = NullValueHandling.Ignore }));
                }
                var table = JsonConvert.DeserializeObject<Table>(File.ReadAllText(LootPath));
                if (table?.Tiers == null || table.Tiers.Count == 0) throw new InvalidDataException("no tiers");
                return table;
            }
            catch (Exception error) { log.LogWarning("Supply drop: drop-loot.json unreadable (" + error.GetBaseException().Message + "); using the built-in table."); return Defaults(); }
        }

        private static readonly System.Random random = new System.Random();
        private static Pick Weighted(List<Pick> list) => WeightedIndex(list?.Where(p => p != null && !string.IsNullOrEmpty(p.Template)).ToList(), p => Math.Max(0, p.Weight));
        private static T WeightedIndex<T>(List<T> list, Func<T, int> weight) where T : class
        {
            if (list == null || list.Count == 0) return null;
            int total = list.Sum(weight);
            if (total <= 0) return null;
            int roll = random.Next(total);
            foreach (var entry in list) { roll -= weight(entry); if (roll < 0) return entry; }
            return list[list.Count - 1];
        }

        // One crate's roll: the tier (by the configured weights, in table order) and the templates to build.
        internal static (string Tier, List<(string Template, string Note)> Items) Roll(Table table, int[] weights)
        {
            var tiers = table.Tiers.Select((tier, index) => (tier, weight: index < weights.Length ? Math.Max(0, weights[index]) : 0)).Where(t => t.weight > 0).ToList();
            var chosen = tiers.Count == 0 ? table.Tiers[0] : WeightedIndex(tiers.Select(t => Tuple.Create(t.tier, t.weight)).ToList(), t => t.Item2).Item1;
            var items = new List<(string, string)>();
            if (random.NextDouble() < chosen.WeaponChance && Weighted(chosen.Weapons) is Pick gun)
            {
                items.Add((gun.Template, gun.Note));
                if (gun.Ammo != null && gun.Ammo.Count > 0)
                    for (int box = 0; box < Math.Max(0, Math.Min(chosen.AmmoBoxes, 8)); box++) items.Add((gun.Ammo[random.Next(gun.Ammo.Count)], gun.Note + " ammo"));
            }
            if (random.NextDouble() < chosen.ArmorChance && Weighted(chosen.Armor) is Pick armour) items.Add((armour.Template, armour.Note));
            if (random.NextDouble() < chosen.HelmetChance && Weighted(chosen.Helmets) is Pick helmet) items.Add((helmet.Template, helmet.Note));
            for (int extra = 0; extra < Math.Max(0, Math.Min(chosen.ExtraRolls, 10)); extra++)
                if (Weighted(chosen.Extras) is Pick thing) items.Add((thing.Template, thing.Note));
            return (chosen.Name, items);
        }

        // Builds the items: guns, armour, helmets and ammo boxes as the game's presets (from our server route), the rest plain.
        internal static async Task<List<Item>> Build(IEnumerable<string> templates, ManualLogSource log)
        {
            var list = templates.ToList();
            var factory = Singleton<ItemFactory>.Instance;
            JObject presets = null;
            try
            {
                // The route answers at most 16 templates per request.
                var distinct = list.Distinct().ToList();
                for (int start = 0; start < distinct.Count; start += 16)
                {
                    var ask = distinct.Skip(start).Take(16).ToArray();
                    string reply = await SPT.Common.Http.RequestHandler.PostJsonAsync("/survival/trader/presets", JsonConvert.SerializeObject(new { Templates = ask }));
                    var root = JObject.Parse(reply);
                    if ((bool?)root["Available"] != true || !(root["Presets"] is JObject part)) continue;
                    if (presets == null) presets = new JObject();
                    foreach (var entry in part.Properties()) presets[entry.Name] = entry.Value;
                }
            }
            catch (Exception error) { log.LogWarning("Supply drop: presets unavailable (" + error.GetBaseException().Message + "); building plain items."); }
            var built = new List<Item>();
            foreach (var template in list)
            {
                try
                {
                    Item item = null;
                    if (presets?[template] is JArray preset) item = NativeTraderPurchaseCoordinator.FromPreset(factory, preset, template);
                    built.Add(item ?? factory.CreateItem(factory.NextId, template, null));
                }
                catch (Exception error) { log.LogWarning("Supply drop: could not build " + template + ": " + error.GetBaseException().Message); }
            }
            var resources = built.SelectMany(item => item.GetAllItems()).SelectMany(item => new[] { item.Prefab, item.UsePrefab })
                .Where(key => key != null && key != ResourceKey.EmptyResourceKey).Distinct().ToArray();
            await Singleton<ObjectsFactory>.Instance.LoadBundlesAndCreatePools(ObjectsFactory.PoolsCategory.Raid,
                ObjectsFactory.AssemblyType.Local, resources, JobYieldPriority.General, null, ObjectsFactory.DefaultCancellationToken);
            return built;
        }

        // Empties the crate and puts the rolled kit in, largest first. Returns how many top-level items fit.
        internal static int Fill(LootableContainer container, List<Item> items, out int dropped)
        {
            dropped = 0;
            var root = container?.ItemOwner?.RootItem as CompoundItem;
            if (root == null) { dropped = items.Count; return 0; }
            foreach (var grid in root.Grids) foreach (var child in grid.Items.ToList()) grid.RemoveWithoutRestrictions(child);
            int placed = 0;
            foreach (var item in items.OrderByDescending(i => { var size = i.CalculateCellSize(); return size.X * size.Y; }))
            {
                bool ok = false;
                foreach (var grid in root.Grids)
                {
                    var spot = grid.FindFreeSpace(item);
                    if (spot == null) continue;
                    if (grid.AddItemWithoutRestrictions(item, spot).Succeeded) { ok = true; break; }
                }
                if (ok) placed++; else dropped++;
            }
            return placed;
        }
    }
}
