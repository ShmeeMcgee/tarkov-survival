using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Logging;
using Newtonsoft.Json;

namespace TarkovSurvival.Client
{
    // Barter offers (Dec 4, economy overhaul slice E - values need Shmees). Every camp trader swaps a few things from
    // his own line of work for salvage and other barter goods: no roubles change hands. A barter is a crafting recipe
    // offered at a trader (same pipeline: checkpoint, count check, rollback), listed in
    // BepInEx/config/TarkovSurvival/barters.json (written with the defaults when missing; edit or add your own).
    // Every default gives less handbook value than it takes, so no chain of buying, bartering and selling pays.
    // An offer with "Wood" takes that much carried wood (firewood barters, slice D: wood buys goods, never roubles).
    // By default only Jaeger and Skier take wood, and they pay in ammo, armour and weapons (Shmees, Dec 4).
    // An offer with "Standing" 1-3 is only made to a Regular / Trusted / Partner of that trader (Dec 4, slice G follow-up).
    internal static class TraderBarters
    {
        internal sealed class Offer
        {
            public string Trader { get; set; } public string Product { get; set; } public int Count { get; set; } = 1;
            public List<NativeCrafting.Part> Give { get; set; } = new List<NativeCrafting.Part>(); public string Note { get; set; }
            public int Standing { get; set; }   // 0 = anyone, 1 = Regular, 2 = Trusted, 3 = Partner (see TraderStanding)
            public int Wood { get; set; }       // carried wood (the building counter) this offer also takes; Give may then be empty
        }

        private const string Defaults = @"[
  { ""Trader"": ""Mechanic"", ""Product"": ""5d1c819a86f774771b0acd6c"", ""Count"": 1, ""Note"": ""Weapon parts for Bolts + Screw nuts"", ""Give"": [ { ""Template"": ""57347c5b245977448d35f6e1"", ""Count"": 1 }, { ""Template"": ""57347c77245977448d35f6e2"", ""Count"": 1 } ] },
  { ""Trader"": ""Mechanic"", ""Product"": ""5656d7c34bdc2d9d198b4587"", ""Count"": 40, ""Note"": ""7.62x39 PS x40 for 2 Metal spare parts + Pack of screws"", ""Give"": [ { ""Template"": ""61bf7b6302b3924be92fa8c3"", ""Count"": 2 }, { ""Template"": ""59e35ef086f7741777737012"", ""Count"": 1 } ] },
  { ""Trader"": ""Mechanic"", ""Product"": ""56dff3afd2720bba668b4567"", ""Count"": 60, ""Note"": ""5.45x39 PS x60 for Bundle of wires + 2 Capacitors"", ""Give"": [ { ""Template"": ""5c06779c86f77426e00dd782"", ""Count"": 1 }, { ""Template"": ""5c06782b86f77426df5407d2"", ""Count"": 2 } ] },
  { ""Trader"": ""Prapor"", ""Product"": ""5710c24ad2720bc3458b45a3"", ""Count"": 2, ""Note"": ""2 F-1 grenades for 2 Metal spare parts + Pack of nails"", ""Give"": [ { ""Template"": ""61bf7b6302b3924be92fa8c3"", ""Count"": 2 }, { ""Template"": ""590c31c586f774245e3141b2"", ""Count"": 1 } ] },
  { ""Trader"": ""Prapor"", ""Product"": ""5448be9a4bdc2dfd2f8b456a"", ""Count"": 1, ""Note"": ""RGD-5 for Duct tape + Pack of nails + Pack of screws"", ""Give"": [ { ""Template"": ""57347c1124597737fb1379e3"", ""Count"": 1 }, { ""Template"": ""590c31c586f774245e3141b2"", ""Count"": 1 }, { ""Template"": ""59e35ef086f7741777737012"", ""Count"": 1 } ] },
  { ""Trader"": ""Prapor"", ""Product"": ""5656d7c34bdc2d9d198b4587"", ""Count"": 180, ""Note"": ""7.62x39 PS x180 for a Car battery"", ""Give"": [ { ""Template"": ""5733279d245977289b77ec24"", ""Count"": 1 } ] },
  { ""Trader"": ""Therapist"", ""Product"": ""5755356824597772cb798962"", ""Count"": 1, ""Note"": ""AI-2 medkit for 2 Fleece fabric"", ""Give"": [ { ""Template"": ""5e2af47786f7746d404f3aaa"", ""Count"": 2 } ] },
  { ""Trader"": ""Therapist"", ""Product"": ""544fb37f4bdc2dee738b4567"", ""Count"": 1, ""Note"": ""Analgin painkillers for 2 Capacitors + Insulating tape"", ""Give"": [ { ""Template"": ""5c06782b86f77426df5407d2"", ""Count"": 2 }, { ""Template"": ""5734795124597738002c6176"", ""Count"": 1 } ] },
  { ""Trader"": ""Therapist"", ""Product"": ""544fb45d4bdc2dee738b4568"", ""Count"": 1, ""Note"": ""Salewa first aid kit for 2 Bundles of wires + Power supply unit"", ""Give"": [ { ""Template"": ""5c06779c86f77426e00dd782"", ""Count"": 2 }, { ""Template"": ""57347c2e24597744902c94a1"", ""Count"": 1 } ] },
  { ""Trader"": ""Skier"", ""Product"": ""56e335e4d2720b6c058b456d"", ""Count"": 1, ""Note"": ""Scav backpack for Broken LCD + Capacitors"", ""Give"": [ { ""Template"": ""5d1b309586f77425227d1676"", ""Count"": 1 }, { ""Template"": ""5c06782b86f77426df5407d2"", ""Count"": 1 } ] },
  { ""Trader"": ""Skier"", ""Product"": ""5737201124597760fc4431f1"", ""Count"": 150, ""Note"": ""9x18 PM Pst x150 for Power supply unit + CPU fan"", ""Give"": [ { ""Template"": ""57347c2e24597744902c94a1"", ""Count"": 1 }, { ""Template"": ""5734779624597737e04bf329"", ""Count"": 1 } ] },
  { ""Trader"": ""Jaeger"", ""Product"": ""590c5f0d86f77413997acfab"", ""Count"": 1, ""Note"": ""MRE ration pack for 2 Bolts"", ""Give"": [ { ""Template"": ""57347c5b245977448d35f6e1"", ""Count"": 2 } ] },
  { ""Trader"": ""Jaeger"", ""Product"": ""5448fee04bdc2dbc018b4567"", ""Count"": 2, ""Note"": ""2 Bottles of water for 2 Insulating tape + Pack of nails"", ""Give"": [ { ""Template"": ""5734795124597738002c6176"", ""Count"": 2 }, { ""Template"": ""590c31c586f774245e3141b2"", ""Count"": 1 } ] },
  { ""Trader"": ""Jaeger"", ""Product"": ""5d1b371186f774253763a656"", ""Count"": 1, ""Note"": ""Expeditionary fuel tank for a Car battery"", ""Give"": [ { ""Template"": ""5733279d245977289b77ec24"", ""Count"": 1 } ] },
  { ""Trader"": ""Ragman"", ""Product"": ""56e335e4d2720b6c058b456d"", ""Count"": 1, ""Note"": ""Scav backpack for 2 Bundles of wires + 2 Packs of nails"", ""Give"": [ { ""Template"": ""5c06779c86f77426e00dd782"", ""Count"": 2 }, { ""Template"": ""590c31c586f774245e3141b2"", ""Count"": 2 } ] },
  { ""Trader"": ""Ragman"", ""Product"": ""572b7f1624597762ae139822"", ""Count"": 1, ""Note"": ""Balaclava for Fleece fabric"", ""Give"": [ { ""Template"": ""5e2af47786f7746d404f3aaa"", ""Count"": 1 } ] },
  { ""Trader"": ""Peacekeeper"", ""Product"": ""5e8488fa988a8701445df1e4"", ""Count"": 2, ""Note"": ""2 CALOK-B for Power cord + 2 T-Shaped plugs"", ""Give"": [ { ""Template"": ""59e36c6f86f774176c10a2a7"", ""Count"": 1 }, { ""Template"": ""57347cd0245977445a2d6ff1"", ""Count"": 2 } ] },
  { ""Trader"": ""Peacekeeper"", ""Product"": ""5af0454c86f7746bf20992e8"", ""Count"": 1, ""Note"": ""Aluminum splint for Printed circuit board"", ""Give"": [ { ""Template"": ""590a3b0486f7743954552bdb"", ""Count"": 1 } ] },
  { ""Trader"": ""Fence"", ""Product"": ""5e831507ea0a7c419c2f9bd9"", ""Count"": 2, ""Note"": ""2 Esmarch tourniquets for Duct tape + Insulating tape + Pack of screws"", ""Give"": [ { ""Template"": ""57347c1124597737fb1379e3"", ""Count"": 1 }, { ""Template"": ""5734795124597738002c6176"", ""Count"": 1 }, { ""Template"": ""59e35ef086f7741777737012"", ""Count"": 1 } ] },
  { ""Trader"": ""Fence"", ""Product"": ""590c661e86f7741e566b646a"", ""Count"": 1, ""Note"": ""Car first aid kit for Corrugated hose + Light bulb"", ""Give"": [ { ""Template"": ""59e35cbb86f7741778269d83"", ""Count"": 1 }, { ""Template"": ""5d1b392c86f77425243e98fe"", ""Count"": 1 } ] },
  { ""Trader"": ""Mechanic"", ""Product"": ""590c2e1186f77425357b6124"", ""Count"": 1, ""Standing"": 1, ""Note"": ""Toolset for 2 Bolts + Weapon parts (Regular)"", ""Give"": [ { ""Template"": ""57347c5b245977448d35f6e1"", ""Count"": 2 }, { ""Template"": ""5d1c819a86f774771b0acd6c"", ""Count"": 1 } ] },
  { ""Trader"": ""Prapor"", ""Product"": ""58d3db5386f77426186285a0"", ""Count"": 1, ""Standing"": 1, ""Note"": ""M67 grenade for Metal spare parts + Pack of nails (Regular)"", ""Give"": [ { ""Template"": ""61bf7b6302b3924be92fa8c3"", ""Count"": 1 }, { ""Template"": ""590c31c586f774245e3141b2"", ""Count"": 1 } ] },
  { ""Trader"": ""Therapist"", ""Product"": ""590c678286f77426c9660122"", ""Count"": 1, ""Standing"": 1, ""Note"": ""IFAK for 3 Fleece fabric + Printed circuit board (Regular)"", ""Give"": [ { ""Template"": ""5e2af47786f7746d404f3aaa"", ""Count"": 3 }, { ""Template"": ""590a3b0486f7743954552bdb"", ""Count"": 1 } ] },
  { ""Trader"": ""Therapist"", ""Product"": ""590c657e86f77412b013051d"", ""Count"": 1, ""Standing"": 2, ""Note"": ""Grizzly medical kit for Broken LCD + 2 Bundles of wires (Trusted)"", ""Give"": [ { ""Template"": ""5d1b309586f77425227d1676"", ""Count"": 1 }, { ""Template"": ""5c06779c86f77426e00dd782"", ""Count"": 2 } ] },
  { ""Trader"": ""Skier"", ""Product"": ""544a5cde4bdc2d39388b456b"", ""Count"": 1, ""Standing"": 1, ""Note"": ""MBSS backpack for a Broken LCD (Regular)"", ""Give"": [ { ""Template"": ""5d1b309586f77425227d1676"", ""Count"": 1 } ] },
  { ""Trader"": ""Skier"", ""Product"": ""5ca20d5986f774331e7c9602"", ""Count"": 1, ""Standing"": 2, ""Note"": ""Berkut backpack for 2 Power supply units + Light bulb (Trusted)"", ""Give"": [ { ""Template"": ""57347c2e24597744902c94a1"", ""Count"": 2 }, { ""Template"": ""5d1b392c86f77425243e98fe"", ""Count"": 1 } ] },
  { ""Trader"": ""Jaeger"", ""Product"": ""590c5d4b86f774784e1b9c45"", ""Count"": 1, ""Standing"": 1, ""Note"": ""Iskra ration pack for 2 Bolts (Regular)"", ""Give"": [ { ""Template"": ""57347c5b245977448d35f6e1"", ""Count"": 2 } ] },
  { ""Trader"": ""Ragman"", ""Product"": ""59e763f286f7742ee57895da"", ""Count"": 1, ""Standing"": 2, ""Note"": ""Pilgrim backpack for Car battery + Broken LCD (Trusted)"", ""Give"": [ { ""Template"": ""5733279d245977289b77ec24"", ""Count"": 1 }, { ""Template"": ""5d1b309586f77425227d1676"", ""Count"": 1 } ] },
  { ""Trader"": ""Peacekeeper"", ""Product"": ""5751a89d24597722aa0e8db0"", ""Count"": 1, ""Standing"": 1, ""Note"": ""Golden Star balm for 2 Printed circuit boards + 2 Capacitors (Regular)"", ""Give"": [ { ""Template"": ""590a3b0486f7743954552bdb"", ""Count"": 2 }, { ""Template"": ""5c06782b86f77426df5407d2"", ""Count"": 2 } ] },
  { ""Trader"": ""Fence"", ""Product"": ""544fb5454bdc2df8738b456a"", ""Count"": 1, ""Standing"": 1, ""Note"": ""Leatherman Multitool for Light bulb + Bundle of wires (Regular)"", ""Give"": [ { ""Template"": ""5d1b392c86f77425243e98fe"", ""Count"": 1 }, { ""Template"": ""5c06779c86f77426e00dd782"", ""Count"": 1 } ] }
,
  { ""Trader"": ""Jaeger"", ""Product"": ""560d5e524bdc2d25448b4571"", ""Count"": 20, ""Wood"": 15, ""Note"": ""12/70 7mm buckshot x20 for 15 wood"", ""Give"": [ ] },
  { ""Trader"": ""Jaeger"", ""Product"": ""5887431f2459777e1612938f"", ""Count"": 20, ""Wood"": 60, ""Note"": ""7.62x54R LPS x20 for 60 wood"", ""Give"": [ ] },
  { ""Trader"": ""Jaeger"", ""Product"": ""5c06c6a80db834001b735491"", ""Count"": 1, ""Wood"": 80, ""Note"": ""SSh-68 steel helmet (class 3) for 80 wood"", ""Give"": [ ] },
  { ""Trader"": ""Jaeger"", ""Product"": ""5b44d22286f774172b0c9de8"", ""Count"": 1, ""Wood"": 180, ""Note"": ""Kirasa-N body armor (class 3) for 180 wood"", ""Give"": [ ] },
  { ""Trader"": ""Jaeger"", ""Product"": ""54491c4f4bdc2db1078b4568"", ""Count"": 1, ""Wood"": 150, ""Note"": ""MP-133 shotgun for 150 wood"", ""Give"": [ ] },
  { ""Trader"": ""Jaeger"", ""Product"": ""5bfd297f0db834001a669119"", ""Count"": 1, ""Wood"": 200, ""Note"": ""Mosin rifle for 200 wood"", ""Give"": [ ] },
  { ""Trader"": ""Skier"", ""Product"": ""5737201124597760fc4431f1"", ""Count"": 40, ""Wood"": 15, ""Note"": ""9x18 PM Pst x40 for 15 wood"", ""Give"": [ ] },
  { ""Trader"": ""Skier"", ""Product"": ""56d59d3ad2720bdb418b4577"", ""Count"": 50, ""Wood"": 30, ""Note"": ""9x19 Pst x50 for 30 wood"", ""Give"": [ ] },
  { ""Trader"": ""Skier"", ""Product"": ""6745895717824b1ec20570a6"", ""Count"": 1, ""Wood"": 80, ""Note"": ""6B47 Ratnik helmet, white Arctic cover (class 3) for 80 wood"", ""Give"": [ ] },
  { ""Trader"": ""Skier"", ""Product"": ""5448bd6b4bdc2dfc2f8b4569"", ""Count"": 1, ""Wood"": 60, ""Note"": ""Makarov PM pistol for 60 wood"", ""Give"": [ ] },
  { ""Trader"": ""Skier"", ""Product"": ""5ab8e4ed86f7742d8e50c7fa"", ""Count"": 1, ""Wood"": 180, ""Note"": ""MF-UNTAR body armor (class 3) for 180 wood"", ""Give"": [ ] },
  { ""Trader"": ""Skier"", ""Product"": ""57d14d2524597714373db789"", ""Count"": 1, ""Wood"": 200, ""Note"": ""PP-91 Kedr submachine gun for 200 wood"", ""Give"": [ ] }
]";

        private static readonly Dictionary<NativeCrafting.Recipe, int> standing = new Dictionary<NativeCrafting.Recipe, int>();
        // The standing rank (0-3) this offer asks for.
        internal static int StandingFor(NativeCrafting.Recipe offer) => offer != null && standing.TryGetValue(offer, out int rank) ? rank : 0;
        private static readonly Dictionary<NativeCrafting.Recipe, int> wood = new Dictionary<NativeCrafting.Recipe, int>();
        // Carried wood this offer takes (0 = none). Wood is a counter, not an item, so the shop takes it itself.
        internal static int WoodFor(NativeCrafting.Recipe offer) => offer != null && wood.TryGetValue(offer, out int count) ? count : 0;
        private static List<(string Trader, NativeCrafting.Recipe Recipe)> cached; private static DateTime cachedStamp;
        internal static string LoadProblem;
        private static string FilePath => Path.Combine(BepInEx.Paths.ConfigPath, "TarkovSurvival", "barters.json");

        // This trader's offers as recipes (ingredients = what you give).
        internal static IReadOnlyList<NativeCrafting.Recipe> For(string traderName, ManualLogSource log)
        {
            try
            {
                if (!File.Exists(FilePath)) { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)); File.WriteAllText(FilePath, Defaults); }
                var stamp = File.GetLastWriteTimeUtc(FilePath);
                if (cached == null || stamp != cachedStamp)
                {
                    var offers = JsonConvert.DeserializeObject<List<Offer>>(File.ReadAllText(FilePath)) ?? new List<Offer>(); standing.Clear(); wood.Clear();
                    cached = offers.Where(o => o != null && !string.IsNullOrEmpty(o.Trader) && !string.IsNullOrEmpty(o.Product) && o.Count >= 1 && o.Count <= 500 &&
                            o.Wood >= 0 && o.Wood <= 500 && o.Give != null && (o.Give.Count > 0 || o.Wood > 0) && o.Give.All(g => g != null && !string.IsNullOrEmpty(g.Template) && g.Count >= 1 && g.Count <= 50))
                        .Select(o => (Offer: o, Recipe: new NativeCrafting.Recipe { Name = o.Note ?? "Barter", Product = o.Product, Count = o.Count, Ingredients = o.Give, Complete = true })).ToList()
                        .Select(pair => { standing[pair.Recipe] = Math.Max(0, Math.Min(3, pair.Offer.Standing)); wood[pair.Recipe] = pair.Offer.Wood; return (pair.Offer.Trader.Trim(), pair.Recipe); }).ToList();
                    cachedStamp = stamp; LoadProblem = null;
                }
            }
            catch (Exception error)
            {
                LoadProblem = "barters.json could not be read: " + error.GetBaseException().Message;
                log?.LogWarning("Barters: " + LoadProblem);
                if (cached == null) cached = new List<(string, NativeCrafting.Recipe)>();
            }
            // Wood offers first (they are what Jaeger and Skier are known for), then the item swaps, in file order.
            return cached.Where(entry => string.Equals(entry.Trader, traderName, StringComparison.OrdinalIgnoreCase)).Select(entry => entry.Recipe)
                .OrderBy(offer => WoodFor(offer) > 0 ? 0 : 1).ToList();
        }
    }
}
